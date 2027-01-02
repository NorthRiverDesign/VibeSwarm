using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;
using VibeSwarm.Shared;

namespace VibeSwarm.Web.Services;

public partial class JobProcessingService : BackgroundService
{
    /// <summary>
    /// The checkout can't be put in a safe state for the job, so it fails before the agent starts.
    /// </summary>
    private sealed class GitPreparationException : InvalidOperationException
    {
        public GitPreparationException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// The project's remote can't be reached, so the job waits instead of running on stale code.
    /// </summary>
    private sealed class GitRemoteUnavailableException : InvalidOperationException
    {
        public GitRemoteUnavailableException(string message)
            : base(message)
        {
        }
    }

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<JobProcessingService> _logger;
    private readonly IJobUpdateService? _jobUpdateService;
    private readonly IJobCoordinatorService? _jobCoordinator;
    private readonly IProviderHealthTracker? _healthTracker;
    private readonly IVersionControlService _versionControlService;
    private readonly IInteractionResponseService? _interactionResponseService;
    private readonly IProjectEnvironmentCredentialService _projectEnvironmentCredentialService;
    private readonly JobWorkSnapshotService? _workSnapshots;
    private readonly ReleaseBranchGit? _releaseGit;
    private readonly SwarmWorktrees? _swarmWorktrees;
    private readonly TimeSpan _pollingInterval = TimeSpan.FromSeconds(3); // Poll less frequently, SignalR handles real-time updates
    // Jobs running at once across projects (AppSettings.MaxConcurrentJobs), read on every
    // dispatch; this keeps the last value read for when the database can't be reached.
    private int _maxConcurrentJobs = JobConcurrency.DefaultTotalJobs;
    private readonly Dictionary<Guid, JobExecutionContext> _runningJobs = new();
    // Read by job pages without _jobsLock, which is held while jobs are being started.
    private readonly ConcurrentDictionary<Guid, JobLiveOutputTail> _liveOutputs = new();
    // Each running job's project, read by the dashboard's metrics without _jobsLock.
    private readonly ConcurrentDictionary<Guid, Guid> _runningJobProjects = new();
    // Open while a job's agent is working, so job pages can steer it.
    private readonly ConcurrentDictionary<Guid, JobMessageInbox> _messageInboxes = new();
    private readonly SemaphoreSlim _jobsLock = new(1, 1);
    // Coalescing wake-up channel: bounded to 1 and drops newest writes so repeated triggers
    // collapse into a single pending signal. The polling tick serves as a safety fallback for
    // orphan recovery and for jobs whose NotBeforeUtc has passed without an explicit trigger.
    private readonly Channel<byte> _wakeSignal = Channel.CreateBounded<byte>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false
        });
    private static readonly string _workerInstanceId = $"{Environment.MachineName}-{Environment.ProcessId}-{Guid.NewGuid():N}";

    /// <summary>
    /// Gets the unique identifier for this worker instance
    /// </summary>
    public static string GetWorkerInstanceId() => _workerInstanceId;

    /// <summary>
    /// Replaces the job's own time limit; for tests.
    /// </summary>
    internal TimeSpan? TimeLimitOverride { get; init; }

    /// <summary>
    /// Replaces the real provider CLIs and SDKs; for tests.
    /// </summary>
    internal Func<Provider, IProvider>? ProviderFactoryOverride { get; init; }

    public JobProcessingService(
        IServiceScopeFactory scopeFactory,
        ILogger<JobProcessingService> logger,
        IVersionControlService versionControlService,
        IJobUpdateService? jobUpdateService = null,
        IJobCoordinatorService? jobCoordinator = null,
        IProviderHealthTracker? healthTracker = null,
        IInteractionResponseService? interactionResponseService = null,
        IProjectEnvironmentCredentialService? projectEnvironmentCredentialService = null,
        JobWorkSnapshotService? workSnapshots = null,
        ReleaseBranchGit? releaseGit = null,
        SwarmWorktrees? swarmWorktrees = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _versionControlService = versionControlService;
        _jobUpdateService = jobUpdateService;
        _jobCoordinator = jobCoordinator;
        _healthTracker = healthTracker;
        _interactionResponseService = interactionResponseService;
        _projectEnvironmentCredentialService = projectEnvironmentCredentialService ?? throw new ArgumentNullException(nameof(projectEnvironmentCredentialService));
        _workSnapshots = workSnapshots;
        _releaseGit = releaseGit;
        _swarmWorktrees = swarmWorktrees;
    }

    /// <summary>
    /// Context for tracking job execution including cancellation and process info
    /// </summary>
    private class JobExecutionContext
    {
        public Task Task { get; set; } = null!;
        public CancellationTokenSource? CancellationTokenSource { get; set; }
        public int? ProcessId { get; set; }
        public Guid ProviderId { get; set; }
        public Guid ProjectId { get; set; }
        public Guid? SwarmId { get; set; }

        /// <summary>
        /// The project checkout, when this run works in a swarm worktree of its own instead.
        /// </summary>
        public string? SwarmCheckout { get; set; }

        /// <summary>
        /// The provider instance used for this job execution.
        /// Stored for disposal of SDK providers that implement IAsyncDisposable.
        /// </summary>
        public IProvider? ProviderInstance { get; set; }

        /// <summary>
        /// The full CLI command used to execute this job
        /// </summary>
        public string? CommandUsed { get; set; }

        /// <summary>
        /// Most recent provider session ID observed during execution.
        /// </summary>
        public string? SessionId { get; set; }

        /// <summary>
        /// Prompt snapshot currently being executed.
        /// Persisted to durable recovery checkpoints.
        /// </summary>
        public string? ActivePrompt { get; set; }

        /// <summary>
        /// Most recent activity summary observed from the provider.
        /// </summary>
        public string? LatestActivity { get; set; }

        /// <summary>
        /// Last time durable recovery state was flushed to the database.
        /// </summary>
        public DateTime LastCheckpointPersistedAt { get; set; }

        /// <summary>
        /// Accumulates console output during execution for storage in the database
        /// </summary>
        public CappedConsoleOutput ConsoleOutputBuffer { get; } = new(MaxOutputSize);

        /// <summary>
        /// Lock object for thread-safe access to ConsoleOutputBuffer
        /// </summary>
        public object OutputLock { get; } = new object();

        /// <summary>
        /// The run's newest output lines, numbered, for job pages to load and catch up from.
        /// </summary>
        public JobLiveOutputTail LiveOutput { get; } = new JobLiveOutputTail();

        /// <summary>
        /// Git commit hash at the start of job execution
        /// </summary>
        public string? GitCommitBefore { get; set; }

        /// <summary>
        /// How a follow-up re-applied its job's earlier work, or null when it had none to restore.
        /// </summary>
        public JobWorkRestoreResult? PriorWorkRestore { get; set; }

        /// <summary>The same for each repository, by id, when the job works in several.</summary>
        public Dictionary<Guid, JobWorkRestoreResult> RepositoryRestores { get; } = [];

        /// <summary>
        /// What the chain's steps finished by earlier runs used. The job's totals count it; this
        /// run's own counters and usage records don't, or it would be recorded twice.
        /// </summary>
        public (int Input, int Output, decimal Cost) CarriedOverUsage { get; set; }
        public BranchMergeStart? BranchMerge { get; set; }

        /// <summary>
        /// Linked worktrees that existed before the agent started, so the ones it adds can be found.
        /// </summary>
        public IReadOnlyList<string> WorktreesBefore { get; set; } = [];

        /// <summary>The same for each repository, by id, when the job works in several.</summary>
        public Dictionary<Guid, IReadOnlyList<string>> RepositoryWorktreesBefore { get; } = [];

        /// <summary>
        /// The run's time limit; cancels the run when reached.
        /// </summary>
        public JobTimeLimit? TimeLimit { get; set; }

        /// <summary>
        /// Something about how the work was delivered that the job should show, such as work kept
        /// on a branch instead of in the checkout.
        /// </summary>
        public string? DeliveryNotice { get; set; }

        /// <summary>
        /// Watches the CLI's own output for notices about itself (retired features, refused
        /// options); recorded against the provider when the run ends.
        /// </summary>
        public HarnessNoticeScanner? HarnessNotices { get; set; }

        /// <summary>
        /// Tracks recent output lines for interaction detection context
        /// </summary>
        public Queue<string> RecentOutputLines { get; } = new Queue<string>(20);

        /// <summary>
        /// Whether the job is currently paused waiting for user interaction
        /// </summary>
        public bool IsPausedForInteraction { get; set; }

        /// <summary>
        /// Task completion source for waiting on user interaction response
        /// </summary>
        public TaskCompletionSource<string>? InteractionResponseTcs { get; set; }

        /// <summary>
        /// Task waiting for the accepted interaction response from the UI.
        /// </summary>
        public Task<string?>? PendingInteractionResponseTask { get; set; }

        /// <summary>
        /// The current interaction request being processed
        /// </summary>
        public InteractionDetector.InteractionRequest? CurrentInteractionRequest { get; set; }

        /// <summary>
        /// Questions inference has answered in this job, capped at
        /// <see cref="AgentQuestionAnswerer.MaxAnswersPerJob"/>.
        /// </summary>
        public int InferenceAnswerCount { get; set; }

        /// <summary>
        /// Cancellation token source for the currently running provider execution.
        /// </summary>
        public CancellationTokenSource? ActiveExecutionCancellationTokenSource { get; set; }

        /// <summary>
        /// Messages the user sends while the agent works.
        /// </summary>
        public JobMessageInbox UserMessages { get; } = new();

        /// <summary>
        /// Maximum console output size (5 MB)
        /// </summary>
        private const int MaxOutputSize = 5 * 1024 * 1024;

        /// <summary>
        /// Maximum recent lines to keep for context
        /// </summary>
        private const int MaxRecentLines = 20;

        /// <param name="broadcast">Sends the numbered line to live pages, in the order lines were appended.</param>
        public void AppendOutput(string line, bool isError, Func<JobOutputLine, Task>? broadcast = null)
        {
            lock (OutputLock)
            {
                LiveOutput.Append(line, isError, broadcast);

                ConsoleOutputBuffer.AppendLine(isError ? $"[ERR] {line}" : line);

                // Track recent lines for interaction detection
                if (RecentOutputLines.Count >= MaxRecentLines)
                {
                    RecentOutputLines.Dequeue();
                }
                RecentOutputLines.Enqueue(line);
            }
        }

        public string GetConsoleOutput()
        {
            lock (OutputLock)
            {
                return ConsoleOutputBuffer.ToString();
            }
        }

        public IEnumerable<string> GetRecentOutputLines()
        {
            lock (OutputLock)
            {
                return RecentOutputLines.ToArray();
            }
        }
    }

    /// <summary>
    /// Runs the handler on the reporting thread, so reports are handled in the order they were made.
    /// </summary>
    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Job Processing Service started (Worker: {WorkerId}, Max concurrent jobs: {MaxJobs})",
            _workerInstanceId, _maxConcurrentJobs);

        // Before anything here can start a run: no run of this instance needs a secrets file yet.
        await RemoveLeftoverBrowserSecretsAsync(stoppingToken);

        // Recover any orphaned jobs from previous runs on startup
        await RecoverOrphanedJobsAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingJobsAsync(stoppingToken);
                await CleanupCompletedJobsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing jobs");
            }

            // Wait for either the polling interval or a wake signal from the Channel.
            try
            {
                using var timeoutCts = new CancellationTokenSource(_pollingInterval);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeoutCts.Token);
                try
                {
                    await _wakeSignal.Reader.ReadAsync(linkedCts.Token);
                }
                catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
                {
                    // Polling tick — safety fallback for orphan recovery / rate-limited jobs becoming eligible.
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        // Cancel all running jobs on shutdown
        _logger.LogInformation("Cancelling {Count} running jobs for shutdown...", _runningJobs.Count);
        await _jobsLock.WaitAsync();
        try
        {
            foreach (var context in _runningJobs.Values)
            {
                context.CancellationTokenSource?.Cancel();
            }
        }
        finally
        {
            _jobsLock.Release();
        }

        // Wait for all running jobs to complete on shutdown
        _logger.LogInformation("Waiting for {Count} running jobs to complete...", _runningJobs.Count);
        var tasks = _runningJobs.Values.Select(c => c.Task).ToArray();
        if (tasks.Length > 0)
        {
            await Task.WhenAll(tasks);
        }

        _logger.LogInformation("Job Processing Service stopped");
    }

    /// <summary>
    /// Recovers jobs that were left in Started/Processing state by this worker in a previous run.
    /// </summary>
    /// <summary>
    /// How long a running job can go without a heartbeat before its worker counts as gone.
    /// </summary>
    internal static readonly TimeSpan OrphanedHeartbeatAge = TimeSpan.FromMinutes(2);

    private async Task RecoverOrphanedJobsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>();

            // Fix jobs that completed (CompletedAt set) but crashed before persisting terminal status
            var completedWrongStatus = await dbContext.Jobs
                .Where(j => j.Status == JobStatus.Pending || j.Status == JobStatus.Started || j.Status == JobStatus.Planning || j.Status == JobStatus.Processing)
                .Where(j => j.CompletedAt.HasValue)
                .ToListAsync(cancellationToken);

            foreach (var job in completedWrongStatus)
            {
                _logger.LogWarning("Fixing job {JobId} with completed timestamp but non-terminal status {Status}",
                    job.Id, job.Status);
                job.Status = JobStatus.Completed;
                job.WorkerInstanceId = null;
                job.ProcessId = null;
                job.CurrentActivity = null;
            }

            if (completedWrongStatus.Any())
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Fixed {Count} jobs with completed timestamp but non-terminal status", completedWrongStatus.Count);
            }

            // Jobs a previous run of the service was working on when it died (a crash or power
            // loss). Heartbeats come every 30 seconds while a job runs, so two minutes without one
            // means its worker is gone. They are paused for the user to resume, not restarted.
            var cutoffTime = DateTime.UtcNow - OrphanedHeartbeatAge;
            var orphanedJobs = await dbContext.Jobs
                .Include(j => j.Project)
                .Where(j => (j.Status == JobStatus.Pending || j.Status == JobStatus.Started || j.Status == JobStatus.Planning || j.Status == JobStatus.Processing))
                .Where(j => !j.CompletedAt.HasValue)
                .Where(j => j.WorkerInstanceId != _workerInstanceId)
                .Where(j => !j.LastHeartbeatAt.HasValue || j.LastHeartbeatAt.Value < cutoffTime)
                .ToListAsync(cancellationToken);

            foreach (var job in orphanedJobs)
            {
                _logger.LogWarning("Found job {JobId} interrupted on worker {WorkerId}; pausing it to be resumed",
                    job.Id, job.WorkerInstanceId ?? "unknown");
                await PauseInterruptedJobAsync(job, GetRunDirectory(job), dbContext, InterruptedUnexpectedly, null, null, cancellationToken);
            }

            if (orphanedJobs.Any())
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Paused {Count} interrupted jobs", orphanedJobs.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recovering orphaned jobs");
        }
    }

    /// <summary>
    /// The current run's kept output lines after <paramref name="afterSequence"/>, or null when the
    /// job isn't running in this process.
    /// </summary>
    public JobLiveOutput? GetLiveOutput(Guid jobId, long afterSequence)
        => _liveOutputs.TryGetValue(jobId, out var liveOutput) ? liveOutput.GetSince(afterSequence) : null;

    /// <summary>The jobs running in this process now, each with its project.</summary>
    public IReadOnlyDictionary<Guid, Guid> GetRunningJobProjects() => new Dictionary<Guid, Guid>(_runningJobProjects);

    /// <summary>
    /// Hands a message to the job's working agent: its current turn stops and the session carries
    /// on with the message. False when the job isn't running here or its agent has finished.
    /// </summary>
    public bool TrySendUserMessage(Guid jobId, string message)
        => _messageInboxes.TryGetValue(jobId, out var inbox) && inbox.TryPost(message);

    private void CloseUserMessages(Guid jobId, JobExecutionContext executionContext)
    {
        executionContext.UserMessages.Close();
        _messageInboxes.TryRemove(new KeyValuePair<Guid, JobMessageInbox>(jobId, executionContext.UserMessages));
    }

    /// <summary>
    /// Triggers immediate job processing. Safe to call from any thread.
    /// Repeated calls between ticks coalesce into a single pending wake (bounded channel, DropWrite).
    /// </summary>
    public void TriggerProcessing()
    {
        _wakeSignal.Writer.TryWrite(0);
    }

    /// <summary>Set once while paused so a stopped queue does not fill the log.</summary>
    private bool _queuePauseLogged;

    /// <summary>
    /// Reads the queue's stop switch, and refreshes <see cref="_maxConcurrentJobs"/> so a change
    /// in Settings applies on the next dispatch.
    /// </summary>
    private async Task<bool> ReadQueueSettingsAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        try
        {
            var dbContext = services.GetRequiredService<VibeSwarmDbContext>();
            var settings = await dbContext.AppSettings
                .AsNoTracking()
                .OrderBy(appSettings => appSettings.Id)
                .Select(appSettings => new { appSettings.JobQueuePaused, appSettings.MaxConcurrentJobs })
                .FirstOrDefaultAsync(cancellationToken);

            _maxConcurrentJobs = JobConcurrency.Normalize(settings?.MaxConcurrentJobs ?? JobConcurrency.DefaultTotalJobs);
            return settings?.JobQueuePaused ?? false;
        }
        catch
        {
            // A queue that cannot read its own stop switch keeps working rather than
            // stalling on a transient database hiccup.
            return false;
        }
    }

    private async Task ProcessPendingJobsAsync(CancellationToken stoppingToken)
    {
        await _jobsLock.WaitAsync(stoppingToken);
        try
        {
            using var scope = _scopeFactory.CreateScope();

            // The stop switch and the job limit. Checked on every dispatch rather than cached,
            // so pausing from a phone takes effect on the next poll instead of the next restart.
            var queuePaused = await ReadQueueSettingsAsync(scope.ServiceProvider, stoppingToken);

            // Check how many slots are available
            var availableSlots = _maxConcurrentJobs - _runningJobs.Count;
            if (availableSlots <= 0)
            {
                return; // All slots are filled
            }

            if (queuePaused)
            {
                if (!_queuePauseLogged)
                {
                    _queuePauseLogged = true;
                    _logger.LogWarning("Job queue is paused — no further jobs will be started");
                }

                return;
            }

            _queuePauseLogged = false;

            var jobService = scope.ServiceProvider.GetRequiredService<IJobService>();
            var pendingJobs = (await jobService.GetPendingJobsAsync(stoppingToken)).ToList();

            if (!pendingJobs.Any())
            {
                return;
            }

            _logger.LogInformation("Found {PendingCount} pending jobs, {AvailableSlots} slots available, {RunningCount} jobs running",
                pendingJobs.Count, availableSlots, _runningJobs.Count);

            var runningJobs = _runningJobs.Values
                .Where(running => !running.Task.IsCompleted)
                .Select(running => (running.ProjectId, running.SwarmId, running.ProviderId));
            var checkouts = await ProjectCheckouts.LoadAsync(scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>(), stoppingToken);
            var jobsToStart = SelectJobsToStart(pendingJobs, runningJobs, availableSlots, checkouts);
            foreach (var job in jobsToStart)
            {
                if (stoppingToken.IsCancellationRequested)
                    break;

                var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                // The provider is set now, not when the task claims the job, so the next dispatch
                // already counts this job against its provider's limit.
                var context = new JobExecutionContext
                {
                    CancellationTokenSource = jobCts,
                    ProjectId = job.ProjectId,
                    SwarmId = job.SwarmId,
                    ProviderId = job.ProviderId
                };
                _liveOutputs[job.Id] = context.LiveOutput;
                _runningJobProjects[job.Id] = job.ProjectId;

                // Start job processing in background
                context.Task = Task.Run(async () =>
                {
                    using var jobScope = _scopeFactory.CreateScope();
                    var scopedJobService = jobScope.ServiceProvider.GetRequiredService<IJobService>();
                    var scopedProviderService = jobScope.ServiceProvider.GetRequiredService<IProviderService>();
                    var scopedDbContext = jobScope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>();
                    var scopedSkillStorage = jobScope.ServiceProvider.GetRequiredService<ISkillStorageService>();

                    await ProcessJobAsync(job, scopedJobService, scopedProviderService, scopedDbContext, scopedSkillStorage, context, jobCts.Token);
                }, stoppingToken);

                _runningJobs[job.Id] = context;
                _logger.LogInformation("Started processing job {JobId} ({RunningCount}/{MaxConcurrent} slots used)",
                    job.Id, _runningJobs.Count, _maxConcurrentJobs);
            }
        }
        finally
        {
            _jobsLock.Release();
        }
    }

    /// <summary>
    /// Picks which pending jobs to launch, at most one per project or shared checkout (members of
    /// one swarm excepted) and no more per provider than its job limit, counting the job tasks this worker still has
    /// running. The database lags the task at both ends: a dispatched job only shows as running
    /// once its task claims it, and a cancel can mark it finished while the task is still in the
    /// checkout. The live tasks are the authority.
    /// </summary>
    internal static List<Job> SelectJobsToStart(
        IEnumerable<Job> pendingJobs,
        IEnumerable<(Guid ProjectId, Guid? SwarmId, Guid ProviderId)> runningJobs,
        int availableSlots,
        ProjectCheckouts? checkouts = null)
    {
        var candidates = pendingJobs.ToList();
        var running = runningJobs.ToList();
        var projectSlots = new ProjectJobSlots(running.Select(job => (job.ProjectId, job.SwarmId)), checkouts);
        var providerSlots = new ProviderJobSlots(running.Select(job => job.ProviderId), ProviderJobSlots.LimitsOf(candidates));
        var jobsToStart = new List<Job>();
        foreach (var job in candidates)
        {
            if (jobsToStart.Count >= availableSlots)
            {
                break;
            }

            if (projectSlots.CanStart(job.ProjectId, job.SwarmId) && providerSlots.CanStart(job.ProviderId))
            {
                projectSlots.Take(job.ProjectId, job.SwarmId);
                providerSlots.Take(job.ProviderId);
                jobsToStart.Add(job);
            }
        }

        return jobsToStart;
    }

    private async Task CleanupCompletedJobsAsync()
    {
        await _jobsLock.WaitAsync();
        try
        {
            var completedJobs = _runningJobs.Where(kvp => kvp.Value.Task.IsCompleted).ToList();
            foreach (var kvp in completedJobs)
            {
                _runningJobs.Remove(kvp.Key);
                _liveOutputs.TryRemove(new KeyValuePair<Guid, JobLiveOutputTail>(kvp.Key, kvp.Value.LiveOutput));
                _runningJobProjects.TryRemove(kvp.Key, out _);
                kvp.Value.CancellationTokenSource?.Dispose();
                _logger.LogDebug("Removed completed job {JobId} from running jobs tracking", kvp.Key);

                if (kvp.Value.Task.IsFaulted && kvp.Value.Task.Exception != null)
                {
                    _logger.LogError(kvp.Value.Task.Exception, "Job {JobId} faulted during execution", kvp.Key);
                }

                // Release job from provider tracking
                if (_jobCoordinator != null)
                {
                    await _jobCoordinator.ReleaseJobFromProviderAsync(kvp.Key, kvp.Value.ProviderId,
                        kvp.Value.Task.IsCompletedSuccessfully, CancellationToken.None);
                }
            }
        }
        finally
        {
            _jobsLock.Release();
        }
    }

    /// <summary>
    /// Claims ownership of a job by this worker instance
    /// </summary>
	private async Task<bool> ClaimJobAsync(Guid jobId, VibeSwarmDbContext dbContext, CancellationToken cancellationToken)
    {
        var claimTime = DateTime.UtcNow;
        var updatedRows = await dbContext.Jobs
            .Where(j => j.Id == jobId)
            .Where(j => (j.Status == JobStatus.New || j.Status == JobStatus.Pending) && !j.CancellationRequested)
            .Where(j => j.WorkerInstanceId == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(j => j.Status, JobStatus.Pending)
                .SetProperty(j => j.WorkerInstanceId, _workerInstanceId)
                .SetProperty(j => j.StartedAt, j => j.StartedAt ?? claimTime)
                .SetProperty(j => j.LastActivityAt, claimTime)
                .SetProperty(j => j.LastHeartbeatAt, claimTime)
                .SetProperty(j => j.NotBeforeUtc, (DateTime?)null),
                cancellationToken);

        if (updatedRows == 1)
        {
            return true;
        }

        var existingJob = await dbContext.Jobs
            .AsNoTracking()
            .Where(j => j.Id == jobId)
            .Select(j => new { j.Status, j.WorkerInstanceId, j.CancellationRequested })
            .FirstOrDefaultAsync(cancellationToken);

        if (existingJob == null)
        {
            _logger.LogWarning("Failed to claim job {JobId}: job no longer exists.", jobId);
            return false;
        }

        _logger.LogWarning(
            "Failed to claim job {JobId}: status {Status}, worker {WorkerId}, cancellation requested {CancellationRequested}.",
            jobId,
            existingJob.Status,
            existingJob.WorkerInstanceId ?? "(none)",
            existingJob.CancellationRequested);

        return false;
    }
}

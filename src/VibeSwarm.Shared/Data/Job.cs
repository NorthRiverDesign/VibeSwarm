using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using VibeSwarm.Shared.Providers;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// Tracks whether VibeSwarm preserved local git changes before a destructive operation.
/// </summary>
public enum GitCheckpointStatus
{
    None = 0,
    Protecting = 1,
    Preserved = 2,
    Cleared = 3
}

public class Job
{
    private Guid _id;

    public Guid Id
    {
        get => _id;
        set
        {
            _id = value;
            SyncStatisticsKeys();
        }
    }

    /// <summary>
    /// Short display title for the job. For manual jobs, this is derived from the goal prompt.
    /// For jobs created from ideas, this is the original idea text.
    /// </summary>
    [StringLength(200)]
    public string? Title { get; set; }

    /// <summary>
    /// Short display text for previews and compact lists.
    /// Uses the original idea text when available, otherwise falls back to the goal prompt.
    /// </summary>
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? GoalPrompt : Title;

    [Required]
    [StringLength(Validation.ValidationLimits.JobGoalPromptMaxLength, MinimumLength = 1)]
    public string GoalPrompt { get; set; } = string.Empty;

    /// <summary>
    /// JSON array of absolute attachment paths supplied with this job execution.
    /// </summary>
    public string? AttachedFilesJson { get; set; }

    public JobStatus Status { get; set; } = JobStatus.New;
    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }
    public Guid ProviderId { get; set; }
    public Provider? Provider { get; set; }
    public bool IsScheduled { get; set; }
    public Guid? JobScheduleId { get; set; }
    public JobSchedule? JobSchedule { get; set; }
    public Guid? JobTemplateId { get; set; }
    public JobTemplate? JobTemplate { get; set; }
    public DateTime? ScheduledForUtc { get; set; }

    /// <summary>
    /// The AI model that was used to execute this job (e.g., "claude-sonnet-4-20250514")
    /// </summary>
    [StringLength(200)]
    public string? ModelUsed { get; set; }

    [StringLength(VibeSwarm.Shared.Validation.ValidationLimits.ReasoningEffortMaxLength)]
    public string? ReasoningEffort { get; set; }

    /// <summary>
    /// The profile the job was asked to run on. Its provider, model and reasoning are copied into
    /// the fields above when the job is created or retried; the id is kept so a retry can read the
    /// profile again. Points by id alone, so it may outlive the profile.
    /// </summary>
    public Guid? ProfileId { get; set; }

    /// <summary>
    /// The name <see cref="ProfileId"/> had when the job last took its values. It stays what was
    /// asked for: the provider and model beside it show what ran, which can differ after a
    /// switch to another provider.
    /// </summary>
    [StringLength(VibeSwarm.Shared.Validation.ValidationLimits.ProfileNameMaxLength)]
    public string? ProfileName { get; set; }

    /// <summary>
    /// The profile picked to review this job's work when the agent finishes, whether or not the
    /// job is worked by a team. It takes the place of the project's reviewer; null leaves review
    /// to the project's team. Points by id alone, like <see cref="ProfileId"/>, so it may outlive
    /// the profile, in which case the review is skipped.
    /// </summary>
    public Guid? ReviewProfileId { get; set; }

    /// <summary>
    /// The Lead's plan for the job, written before it builds when the job is worked by a team.
    /// Persisted so execution and retries can reuse the reviewed plan without regenerating it.
    /// </summary>
    public string? PlanningOutput { get; set; }

    /// <summary>
    /// Whether the job is worked by the project's team (planned by the Lead, checked by the
    /// reviewer) or by its builder alone. Decided once, when the job is created.
    /// </summary>
    public bool TeamRun { get; set; }

    /// <summary>
    /// Set on a new job to have its builder work it alone although the project works as a team.
    /// Read once, when the job is created; not stored.
    /// </summary>
    [NotMapped]
    public bool RunSolo { get; set; }

    /// <summary>
    /// How many times the Lead has checked the finished steps against the brief and found more
    /// to do. Bounded by <see cref="JobChain.MaxChecks"/>, so a job can't be extended for ever.
    /// </summary>
    public int LeadChecks { get; set; }

    /// <summary>
    /// Why the job was built without a plan although it is a team job: the Lead was missing,
    /// near its usage limit or gave nothing usable. Set, it also means "don't plan again".
    /// </summary>
    [StringLength(500)]
    public string? PlanSkippedReason { get; set; }

    /// <summary>
    /// The steps the Lead planned the job into, in order. Empty for a job its builder works alone,
    /// and for a team job whose plan was skipped: both are built in one go from the goal.
    /// </summary>
    [JsonIgnore]
    public ICollection<JobStep> Steps { get; set; } = new List<JobStep>();

    public Guid? PlanningProviderId { get; set; }
    public Provider? PlanningProvider { get; set; }

    [StringLength(200)]
    public string? PlanningModelUsed { get; set; }

    [StringLength(VibeSwarm.Shared.Validation.ValidationLimits.ReasoningEffortMaxLength)]
    public string? PlanningReasoningEffortUsed { get; set; }
    public DateTime? PlanningGeneratedAt { get; set; }

    [NotMapped]
    public int? PlanningInputTokens
    {
        get => PlanningStatistics?.InputTokens;
        set
        {
            if (value is null && PlanningStatistics is null)
            {
                return;
            }

            EnsurePlanningStatistics().InputTokens = value;
        }
    }

    [NotMapped]
    public int? PlanningOutputTokens
    {
        get => PlanningStatistics?.OutputTokens;
        set
        {
            if (value is null && PlanningStatistics is null)
            {
                return;
            }

            EnsurePlanningStatistics().OutputTokens = value;
        }
    }

    [NotMapped]
    public decimal? PlanningCostUsd
    {
        get => PlanningStatistics?.CostUsd;
        set
        {
            if (value is null && PlanningStatistics is null)
            {
                return;
            }

            EnsurePlanningStatistics().CostUsd = value;
        }
    }

    /// <summary>
    /// Ordered provider-model execution plan captured when the job is scheduled or reset.
    /// Stored as JSON so retries can resume deterministic fallback.
    /// </summary>
    public string? ExecutionPlan { get; set; }

    /// <summary>
    /// Index of the currently active provider-model candidate within ExecutionPlan.
    /// </summary>
    public int ActiveExecutionIndex { get; set; }

    [StringLength(200)]
    public string? LastSwitchReason { get; set; }
    public DateTime? LastSwitchAt { get; set; }

    /// <summary>
    /// The git branch this job should operate within.
    /// If specified, the worker will switch to this branch before starting the job.
    /// </summary>
    [StringLength(250)]
    public string? Branch { get; set; }

    public GitChangeDeliveryMode GitChangeDeliveryMode { get; set; } = GitChangeDeliveryMode.CommitToBranch;

    /// <summary>
    /// Replaces the project's auto-commit mode for this job. Auto-pilot sets it so each change
    /// is committed, and the next iteration builds on it, whatever the project's setting.
    /// </summary>
    public AutoCommitMode? CommitModeOverride { get; set; }

    /// <summary>
    /// Optional target branch used when creating a pull request or merging changes.
    /// </summary>
    [StringLength(250)]
    public string? TargetBranch { get; set; }

    /// <summary>
    /// Branch merged into the checkout before the agent starts, leaving any conflicts for it to
    /// resolve. Set on the job a deploy queues when the release branch conflicts.
    /// </summary>
    [StringLength(250)]
    public string? MergeFromBranch { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// Total execution time in seconds. Stored explicitly to preserve duration
    /// even if StartedAt/CompletedAt are modified or unavailable.
    /// </summary>
    [NotMapped]
    public double? ExecutionDurationSeconds
    {
        get => Statistics?.ExecutionDurationSeconds;
        set
        {
            if (value is null && Statistics is null)
            {
                return;
            }

            EnsureStatistics().ExecutionDurationSeconds = value;
        }
    }

    /// <summary>
    /// Gets the execution duration as a TimeSpan.
    /// Returns the explicit duration if stored, otherwise calculates from timestamps.
    /// </summary>
    public TimeSpan? ExecutionDuration
    {
        get
        {
            if (ExecutionDurationSeconds.HasValue)
                return TimeSpan.FromSeconds(ExecutionDurationSeconds.Value);
            if (StartedAt.HasValue && CompletedAt.HasValue)
                return CompletedAt.Value - StartedAt.Value;
            if (StartedAt.HasValue && (Status == JobStatus.Started || Status == JobStatus.Planning || Status == JobStatus.Processing))
                return DateTime.UtcNow - StartedAt.Value;
            return null;
        }
    }

    public string? Output { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Session ID from the provider (e.g., Claude session UUID)
    /// </summary>
    public string? SessionId { get; set; }

    /// <summary>
    /// Active status that should be resumed after crash recovery.
    /// Populated when an in-flight job is re-queued after a worker crash or power loss.
    /// </summary>
    public JobStatus? ResumeFromStatus { get; set; }

    /// <summary>
    /// Last checkpoint time for durable recovery state.
    /// </summary>
    public DateTime? RecoveryCheckpointAt { get; set; }

    /// <summary>
    /// Prompt snapshot used to resume or reconstruct interrupted execution.
    /// </summary>
    public string? RecoveryPrompt { get; set; }

    /// <summary>
    /// Number of times VibeSwarm attempted to resume the stored provider session.
    /// </summary>
    public int ResumeAttemptCount { get; set; }

    /// <summary>
    /// Most recent time VibeSwarm attempted provider session resume for this job.
    /// </summary>
    public DateTime? LastResumeAttemptAt { get; set; }

    /// <summary>
    /// Why the last provider session resume attempt failed.
    /// </summary>
    [StringLength(1000)]
    public string? LastResumeFailureReason { get; set; }

    /// <summary>
    /// Skip provider session resume and start a fresh session using durable recovery context.
    /// Set after an interrupted job proves the stored session is no longer resumable.
    /// </summary>
    public bool ForceFreshSession { get; set; }

    public bool CancellationRequested { get; set; }

    [NotMapped]
    public decimal? TotalCostUsd
    {
        get => Statistics?.TotalCostUsd;
        set
        {
            if (value is null && Statistics is null)
            {
                return;
            }

            EnsureStatistics().TotalCostUsd = value;
        }
    }

    [NotMapped]
    public int? InputTokens
    {
        get => Statistics?.InputTokens;
        set
        {
            if (value is null && Statistics is null)
            {
                return;
            }

            EnsureStatistics().InputTokens = value;
        }
    }

    [NotMapped]
    public int? OutputTokens
    {
        get => Statistics?.OutputTokens;
        set
        {
            if (value is null && Statistics is null)
            {
                return;
            }

            EnsureStatistics().OutputTokens = value;
        }
    }

    /// <summary>
    /// True when InputTokens/OutputTokens are estimates derived from text length
    /// rather than exact counts reported by the provider.
    /// </summary>
    [NotMapped]
    public bool IsTokenEstimate
    {
        get => Statistics?.IsTokenEstimate ?? false;
        set
        {
            if (!value && Statistics is null)
            {
                return;
            }

            EnsureStatistics().IsTokenEstimate = value;
        }
    }

    [NotMapped]
    public int? ExecutionInputTokens
    {
        get => ExecutionStatistics?.InputTokens;
        set
        {
            if (value is null && ExecutionStatistics is null)
            {
                return;
            }

            EnsureExecutionStatistics().InputTokens = value;
        }
    }

    [NotMapped]
    public int? ExecutionOutputTokens
    {
        get => ExecutionStatistics?.OutputTokens;
        set
        {
            if (value is null && ExecutionStatistics is null)
            {
                return;
            }

            EnsureExecutionStatistics().OutputTokens = value;
        }
    }

    [NotMapped]
    public decimal? ExecutionCostUsd
    {
        get => ExecutionStatistics?.CostUsd;
        set
        {
            if (value is null && ExecutionStatistics is null)
            {
                return;
            }

            EnsureExecutionStatistics().CostUsd = value;
        }
    }

    /// <summary>
    /// Current activity description (e.g., "Running tool: Read", "Thinking...")
    /// </summary>
    public string? CurrentActivity { get; set; }

    public DateTime? LastActivityAt { get; set; }

    /// <summary>
    /// The worker instance ID that is currently processing this job.
    /// Used for detecting orphaned jobs when a worker crashes.
    /// </summary>
    public string? WorkerInstanceId { get; set; }

    /// <summary>
    /// Last heartbeat from the worker processing this job.
    /// Used to detect stalled jobs.
    /// </summary>
    public DateTime? LastHeartbeatAt { get; set; }

    public int RetryCount { get; set; }

    /// <summary>
    /// Maximum number of retry attempts allowed (0 = no limit)
    /// </summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>
    /// Process ID of the CLI process (for force cancellation)
    /// </summary>
    public int? ProcessId { get; set; }

    /// <summary>
    /// The exact CLI command used to execute this job (for debugging and transparency)
    /// </summary>
    [StringLength(4000)]
    public string? CommandUsed { get; set; }

    [StringLength(4000)]
    public string? PlanningCommandUsed { get; set; }

    [StringLength(4000)]
    public string? ExecutionCommandUsed { get; set; }

    /// <summary>
    /// Priority level for job scheduling (higher = more urgent)
    /// </summary>
    public int Priority { get; set; } = 0;

    public int? MaxExecutionMinutes { get; set; }

    /// <summary>
    /// Maximum cost in USD before stopping the job
    /// </summary>
    public decimal? MaxCostUsd { get; set; }

    /// <summary>
    /// Maximum tokens (input + output) before stopping the job
    /// </summary>
    public int? MaxTokens { get; set; }

    /// <summary>
    /// Time without activity before job is considered stalled (in seconds)
    /// </summary>
    public int? StallTimeoutSeconds { get; set; }

    /// <summary>
    /// Regex pattern that indicates success when found in output
    /// </summary>
    public string? SuccessPattern { get; set; }

    /// <summary>
    /// Regex pattern that indicates failure when found in output or error
    /// </summary>
    public string? FailurePattern { get; set; }

    public string? Tags { get; set; }
    public Guid? ParentJobId { get; set; }

    /// <summary>
    /// Dependent jobs that should run after this job completes successfully
    /// </summary>
    public Guid? DependsOnJobId { get; set; }

    /// <summary>
    /// Git diff showing changes made during job execution.
    /// Captured after job completes by comparing working directory state.
    /// </summary>
    public string? GitDiff { get; set; }

    public string? GitCommitBefore { get; set; }

    /// <summary>
    /// AI-generated summary of the work accomplished during this job.
    /// Used to pre-populate commit messages for one-click push.
    /// </summary>
    public string? SessionSummary { get; set; }

    /// <summary>
    /// Git commit hash after the user commits the job's results.
    /// When set, indicates the results have been committed to git.
    /// </summary>
    public string? GitCommitHash { get; set; }

    /// <summary>
    /// Commit holding the job's accumulated work when its latest run ended (uncommitted and
    /// unpushed changes included), kept under <c>refs/vibeswarm/jobs/</c>. A follow-up copies it
    /// into its <see cref="JobChangeSet"/> and re-applies it before the agent starts, so work
    /// that never reached the remote is not lost to the pre-run reset.
    /// </summary>
    [StringLength(100)]
    public string? WorkSnapshotCommit { get; set; }

    /// <summary>
    /// State machine for preserved local git changes captured before destructive branch operations.
    /// </summary>
    public GitCheckpointStatus GitCheckpointStatus { get; set; } = GitCheckpointStatus.None;

    /// <summary>
    /// Recovery branch that stores preserved local changes for this job, if one was created.
    /// </summary>
    [StringLength(250)]
    public string? GitCheckpointBranch { get; set; }

    /// <summary>
    /// Original branch that was active before the recovery checkpoint was created.
    /// </summary>
    [StringLength(250)]
    public string? GitCheckpointBaseBranch { get; set; }

    [StringLength(100)]
    public string? GitCheckpointCommitHash { get; set; }

    [StringLength(500)]
    public string? GitCheckpointReason { get; set; }
    public DateTime? GitCheckpointCapturedAt { get; set; }
    public int? PullRequestNumber { get; set; }
    public string? PullRequestUrl { get; set; }
    public DateTime? PullRequestCreatedAt { get; set; }
    public DateTime? MergedAt { get; set; }

    /// <summary>
    /// Number of files changed during job execution.
    /// null = unchecked, 0 = verified no changes, >0 = changes detected.
    /// </summary>
    public int? ChangedFilesCount { get; set; }

    /// <summary>
    /// Whether the project's build verification passed after job completion.
    /// null = not checked (verification not enabled), true = passed, false = failed.
    /// When false, auto-commit and push are skipped to prevent broken code from being committed.
    /// </summary>
    public bool? BuildVerified { get; set; }

    /// <summary>
    /// Output from the build/test verification commands, captured for debugging.
    /// Only populated when BuildVerificationEnabled is true on the project.
    /// </summary>
    public string? BuildOutput { get; set; }

    /// <summary>What the project's reviewer made of this job's work.</summary>
    public JobReviewStatus ReviewStatus { get; set; }

    /// <summary>How many times review findings (or a failed build) were sent back to the agent.</summary>
    public int ReviewRounds { get; set; }

    /// <summary>The reviewer's last findings, or why the review was skipped.</summary>
    public string? ReviewNotes { get; set; }

    /// <summary>The provider that reviewed the job, for display.</summary>
    public string? ReviewProviderName { get; set; }

    public decimal? ReviewCostUsd { get; set; }

    /// <summary>
    /// The working tree (tracked and untracked files) when the review's build check last passed.
    /// Delivery skips building again while the tree still matches.
    /// </summary>
    public string? BuildCheckedTreeHash { get; set; }

    /// <summary>
    /// Accumulated console output from the CLI process during execution.
    /// This is the full output log, separate from Output which contains the result summary.
    /// </summary>
    public string? ConsoleOutput { get; set; }

    /// <summary>
    /// The prompt/question from the CLI agent that requires user input.
    /// Set when Status is Paused.
    /// </summary>
    public string? PendingInteractionPrompt { get; set; }

    /// <summary>
    /// The type of interaction being requested (e.g., "confirmation", "input", "choice")
    /// </summary>
    [StringLength(50)]
    public string? InteractionType { get; set; }

    /// <summary>
    /// Available choices for the interaction (JSON array of options), if applicable
    /// </summary>
    public string? InteractionChoices { get; set; }

    public DateTime? InteractionRequestedAt { get; set; }

    /// <summary>
    /// The auto-pilot iteration loop that created this job, if any.
    /// Null for manually created jobs.
    /// </summary>
    public Guid? IterationLoopId { get; set; }

    /// <summary>
    /// Groups all jobs in the same team swarm batch. All swarm members share the same SwarmId.
    /// Null for regular (non-swarm) jobs.
    /// </summary>
    public Guid? SwarmId { get; set; }

    /// <summary>
    /// This job's place, from 1, among copies of one job started side by side. Set on each copy
    /// when a job is created with more than one instance; null otherwise.
    /// </summary>
    public int? InstanceNumber { get; set; }

    /// <summary>
    /// How many copies of this job to start side by side, each in its own worktree. Read once
    /// when the job is created and never stored.
    /// </summary>
    [NotMapped]
    public int RequestedInstances { get; set; } = 1;

    [JsonIgnore]
    public JobStatistics? Statistics { get; set; }

    [JsonIgnore]
    public JobPlanningStatistics? PlanningStatistics { get; set; }

    [JsonIgnore]
    public JobExecutionStatistics? ExecutionStatistics { get; set; }

    /// <summary>
    /// Earliest time this job may be dequeued. Set when a rate-limited provider has no
    /// alternative and the job must back off until the rate limit resets.
    /// </summary>
    public DateTime? NotBeforeUtc { get; set; }

    /// <summary>
    /// Whether Playwright MCP was provided to this job for browser interaction.
    /// Set at execution start based on whether enabled web environments exist.
    /// </summary>
    public bool PlaywrightEnabled { get; set; }

    /// <summary>
    /// JSON snapshot of the environments exposed to this job at execution time.
    /// Stores names, URLs, types, and stages (no credentials) for audit and display.
    /// </summary>
    public string? EnvironmentsJson { get; set; }

    /// <summary>
    /// Number of environments exposed to this job at execution time.
    /// Stored explicitly so list queries can display the count without deserializing JSON.
    /// </summary>
    public int EnvironmentCount { get; set; }

    /// <summary>
    /// The saved credentials this job may use, by id. Null gives the job its project's
    /// credentials; a list, even an empty one, gives it exactly those.
    /// </summary>
    public List<Guid>? CredentialIds { get; set; }

    /// <summary>
    /// The repositories this job works in, by id (<see cref="Project.GetRepositories"/>). Null gives
    /// it all of the project's. An empty list means it works in the project's own folder alone and
    /// starts there, which is how every job of a project with one repository runs; it is set as
    /// such a job starts, so a follow-up starts where the job did even if the project grew since.
    /// </summary>
    public List<Guid>? RepositoryIds { get; set; }

    /// <summary>
    /// What became of the work in each repository, for a job that started in the project's own
    /// VibeSwarm folder. Null for a job that works in a single repository.
    /// </summary>
    public List<JobRepository>? Repositories { get; set; }

    /// <summary>Whether the job starts in the project's VibeSwarm folder, outside the repositories it works in.</summary>
    [NotMapped, JsonIgnore]
    public bool StartsOutsideRepositories => Repositories is { Count: > 0 };

    /// <summary>
    /// The names of the credentials the latest run was given, for the record. Never their values.
    /// </summary>
    [StringLength(1000)]
    public string? CredentialNames { get; set; }

    /// <summary>
    /// The run's credentials, decrypted while it starts. Never saved or sent to the browser.
    /// </summary>
    [NotMapped]
    [JsonIgnore]
    public IReadOnlyList<Credential> RunCredentials { get; set; } = [];

    /// <summary>
    /// Gets the deserialized environment snapshots from EnvironmentsJson.
    /// Returns an empty list if no environments were captured.
    /// </summary>
    [NotMapped]
    public List<JobEnvironmentSnapshot> EnvironmentSnapshots
    {
        get
        {
            if (string.IsNullOrWhiteSpace(EnvironmentsJson))
            {
                return new List<JobEnvironmentSnapshot>();
            }

            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<JobEnvironmentSnapshot>>(EnvironmentsJson) ?? new List<JobEnvironmentSnapshot>();
            }
            catch
            {
                return new List<JobEnvironmentSnapshot>();
            }
        }
    }

    public ICollection<JobMessage> Messages { get; set; } = new List<JobMessage>();

    [NotMapped]
    public int TotalMessageCount { get; set; }

    [NotMapped]
    public bool HasHiddenMessages => TotalMessageCount > Messages.Count;
    public ICollection<JobProviderAttempt> ProviderAttempts { get; set; } = new List<JobProviderAttempt>();

    /// <summary>
    /// Snapshots of prior change sets captured before each follow-up reset.
    /// Ordered by FollowUpIndex ascending (0 = initial run).
    /// </summary>
    public ICollection<JobChangeSet> ChangeSets { get; set; } = new List<JobChangeSet>();

    /// <summary>
    /// Creates completion criteria from this job's settings.
    /// Uses job-level settings if available, falling back to provider settings, then defaults.
    /// </summary>
    public Services.JobCompletionCriteria GetCompletionCriteria()
    {
        // Priority: Job-level setting > Provider-level setting > Default. Jobs build whole
        // features and often run for hours, so the default only stops a run that has lost its way.
        TimeSpan maxExecutionTime;
        if (MaxExecutionMinutes.HasValue)
        {
            maxExecutionTime = TimeSpan.FromMinutes(MaxExecutionMinutes.Value);
        }
        else if (Provider?.MaxExecutionMinutes.HasValue == true)
        {
            maxExecutionTime = TimeSpan.FromMinutes(Provider.MaxExecutionMinutes.Value);
        }
        else
        {
            maxExecutionTime = Services.JobCompletionCriteria.DefaultMaxExecutionTime;
        }

        return new Services.JobCompletionCriteria
        {
            MaxExecutionTime = maxExecutionTime,
            MaxCostUsd = MaxCostUsd,
            MaxTokens = MaxTokens,
            StallTimeout = StallTimeoutSeconds.HasValue
                ? TimeSpan.FromSeconds(StallTimeoutSeconds.Value)
                : Provider?.StallTimeoutSeconds is > 0
                    ? TimeSpan.FromSeconds(Provider.StallTimeoutSeconds.Value)
                    : Services.JobCompletionCriteria.DefaultStallTimeoutValue,
            SuccessPattern = SuccessPattern,
            FailurePattern = FailurePattern
        };
    }

    private JobStatistics EnsureStatistics()
    {
        Statistics ??= new JobStatistics();
        Statistics.Job = this;
        Statistics.JobId = Id;
        return Statistics;
    }

    private JobPlanningStatistics EnsurePlanningStatistics()
    {
        PlanningStatistics ??= new JobPlanningStatistics();
        PlanningStatistics.Job = this;
        PlanningStatistics.JobId = Id;
        return PlanningStatistics;
    }

    private JobExecutionStatistics EnsureExecutionStatistics()
    {
        ExecutionStatistics ??= new JobExecutionStatistics();
        ExecutionStatistics.Job = this;
        ExecutionStatistics.JobId = Id;
        return ExecutionStatistics;
    }

    private void SyncStatisticsKeys()
    {
        if (Statistics is not null)
        {
            Statistics.JobId = Id;
            Statistics.Job = this;
        }

        if (PlanningStatistics is not null)
        {
            PlanningStatistics.JobId = Id;
            PlanningStatistics.Job = this;
        }

        if (ExecutionStatistics is not null)
        {
            ExecutionStatistics.JobId = Id;
            ExecutionStatistics.Job = this;
        }
    }
}

public enum JobReviewStatus
{
    /// <summary>Not reviewed: the job has no reviewer of its own and isn't a team job with review on.</summary>
    None = 0,

    /// <summary>The reviewer found nothing that must change, possibly after fixes.</summary>
    Approved = 1,

    /// <summary>Findings went back to the agent until the rounds ran out; the last ones weren't re-checked.</summary>
    Unresolved = 2,

    /// <summary>The reviewer couldn't run; the work was delivered without it.</summary>
    Skipped = 3
}

/// <summary>The limits on a team job's chain of steps.</summary>
public static class JobChain
{
    /// <summary>How many times the Lead may send a finished job back with more steps.</summary>
    public const int MaxChecks = 2;

    /// <summary>How many steps one check may add.</summary>
    public const int MaxStepsPerCheck = 3;

    /// <summary>How many steps a job may have waiting at once, however they were added.</summary>
    public const int MaxWaitingSteps = 12;

    /// <summary>Whether the job is still being worked, so its steps can change.</summary>
    public static bool IsOpen(JobStatus status) => status is JobStatus.New or JobStatus.Pending or JobStatus.Started
        or JobStatus.Planning or JobStatus.Processing or JobStatus.Paused or JobStatus.Stalled;
}

public static class JobReview
{
    /// <summary>How many times findings go back to the agent before the work is delivered anyway.</summary>
    public const int MaxRounds = 2;

    /// <summary>Clears the review of an earlier run, for a job that is about to run again.</summary>
    public static void Reset(Job job)
    {
        job.ReviewStatus = JobReviewStatus.None;
        job.ReviewRounds = 0;
        job.ReviewNotes = null;
        job.ReviewProviderName = null;
        job.ReviewCostUsd = null;
        job.BuildCheckedTreeHash = null;
    }
}

public enum JobStatus
{
    New,
    Pending,
    Started,
    Processing,
    Completed,
    Failed,
    Cancelled,
    /// <summary>
    /// Job stopped responding but may be recoverable
    /// </summary>
    Stalled,
    /// <summary>
    /// Job is paused waiting for user input/interaction
    /// </summary>
    Paused,
    /// <summary>
    /// Job is generating an implementation plan before execution.
    /// </summary>
    Planning
}

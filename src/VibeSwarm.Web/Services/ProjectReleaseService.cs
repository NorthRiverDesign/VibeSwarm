using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Shared.VersionControl;

namespace VibeSwarm.Web.Services;

public sealed class ProjectReleaseService : IProjectReleaseService
{
	private const int ListedChanges = 30;

	private const int LatestChanges = 5;

	/// <summary>Ahead of queued ideas: more work landing on development first could conflict too.</summary>
	internal const int ConflictJobPriority = 1;

	private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> DeployLocks = new();

	/// <summary>A job that hasn't finished, including one waiting for an answer.</summary>
	internal static readonly JobStatus[] ActiveStatuses =
		[JobStatus.New, JobStatus.Pending, JobStatus.Started, JobStatus.Planning, JobStatus.Processing, JobStatus.Paused, JobStatus.Stalled];

	private readonly VibeSwarmDbContext _dbContext;
	private readonly IVersionControlService _versionControl;
	private readonly ReleaseBranchGit _releaseGit;
	private readonly IJobService _jobService;
	private readonly ILogger<ProjectReleaseService> _logger;
	private readonly DeploymentRunner? _runner;

	public ProjectReleaseService(
		VibeSwarmDbContext dbContext,
		IVersionControlService versionControl,
		ReleaseBranchGit releaseGit,
		IJobService jobService,
		ILogger<ProjectReleaseService> logger,
		DeploymentRunner? runner = null)
	{
		_dbContext = dbContext;
		_versionControl = versionControl;
		_releaseGit = releaseGit;
		_jobService = jobService;
		_logger = logger;
		_runner = runner;
	}

	public async Task<ProjectReleaseStatus> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default)
	{
		var project = await LoadProjectAsync(projectId, cancellationToken);
		var status = new ProjectReleaseStatus
		{
			DevelopmentBranch = project.DevelopmentBranch,
			ReleaseBranch = project.ReleaseBranch,
			DeployError = project.DeployError,
			AutoDeploy = GetAutoDeployStatus(project, await FindBusyProjectsAsync([project], cancellationToken))
		};
		if (!status.IsConfigured)
		{
			return status;
		}

		status.ResolvingJobId = await FindResolvingJobAsync(project, cancellationToken);
		if (!await _versionControl.IsGitRepositoryAsync(project.WorkingPath, cancellationToken))
		{
			status.Error = "The project folder isn't a git repository.";
			return status;
		}

		var fetch = await _versionControl.FetchAsync(project.WorkingPath, cancellationToken: cancellationToken);
		if (!fetch.Success)
		{
			_logger.LogWarning("Couldn't fetch {Project} for its release status: {Error}", project.Name, fetch.Error);
		}

		var developmentRef = await _releaseGit.ResolveRefAsync(project.WorkingPath, project.DevelopmentBranch!, cancellationToken);
		var releaseRef = await _releaseGit.ResolveRefAsync(project.WorkingPath, project.ReleaseBranch!, cancellationToken);
		if (developmentRef == null || releaseRef == null)
		{
			status.Error = $"The branch '{(developmentRef == null ? project.DevelopmentBranch : project.ReleaseBranch)}' doesn't exist yet.";
			return status;
		}

		(status.PendingCount, status.PendingChanges) = await _releaseGit.GetChangesAsync(
			project.WorkingPath, releaseRef, developmentRef, ListedChanges, cancellationToken);
		status.ReleaseHead = await _releaseGit.GetCommitAsync(project.WorkingPath, releaseRef, cancellationToken);
		return status;
	}

	public async Task<DeployResult> DeployAsync(Guid projectId, CancellationToken cancellationToken = default)
	{
		var deployLock = GetDeployLock(projectId);
		if (!await deployLock.WaitAsync(0, cancellationToken))
		{
			return Fail("A deploy is already running for this project.");
		}

		return await DeployAndReleaseAsync(deployLock, projectId, automatic: false, cancellationToken);
	}

	/// <summary>
	/// Deploys once any deploy already running for the project is done. An <paramref name="automatic"/>
	/// one queues a job for conflicts only if none has been queued since the last deploy that went out.
	/// </summary>
	internal async Task<DeployResult> DeployInTurnAsync(Guid projectId, bool automatic, CancellationToken cancellationToken)
	{
		var deployLock = GetDeployLock(projectId);
		await deployLock.WaitAsync(cancellationToken);
		return await DeployAndReleaseAsync(deployLock, projectId, automatic, cancellationToken);
	}

	private static SemaphoreSlim GetDeployLock(Guid projectId) => DeployLocks.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));

	private bool IsDeploying(Guid projectId)
		=> _runner?.IsWaiting(projectId) == true || (DeployLocks.TryGetValue(projectId, out var deployLock) && deployLock.CurrentCount == 0);

	private async Task<DeployResult> DeployAndReleaseAsync(SemaphoreSlim deployLock, Guid projectId, bool automatic, CancellationToken cancellationToken)
	{
		try
		{
			var project = await LoadProjectAsync(projectId, cancellationToken);
			if (string.IsNullOrWhiteSpace(project.DevelopmentBranch) || string.IsNullOrWhiteSpace(project.ReleaseBranch))
			{
				return Fail("Set a development branch and a release branch in the project's settings first.");
			}

			var development = project.DevelopmentBranch.Trim();
			var release = project.ReleaseBranch.Trim();
			var resolvingJobId = await FindResolvingJobAsync(project, cancellationToken);
			if (resolvingJobId != null)
			{
				return new DeployResult
				{
					Outcome = DeployOutcome.ResolvingConflicts,
					Message = "A provider is still resolving the conflicts. Deploy again once its job finishes.",
					JobId = resolvingJobId
				};
			}

			_logger.LogInformation("Deploying {Development} to {Release} for {Project}", development, release, project.Name);
			var merge = await _versionControl.MergeBranchAsync(
				project.WorkingPath,
				development,
				release,
				cancellationToken: cancellationToken,
				pushAfterMerge: true,
				preferRemoteSource: true);

			if (merge.Success)
			{
				await RecordOutcomeAsync(projectId, error: null, conflictJobId: null);
				return merge.ChangedFilesCount == 0
					? new DeployResult { Outcome = DeployOutcome.NothingToDeploy, Message = $"'{release}' already has everything on '{development}'." }
					: new DeployResult { Outcome = DeployOutcome.Deployed, Message = $"Deployed '{development}' to '{release}'.", CommitHash = merge.CommitHash };
			}

			if (merge.MergeConflictFiles.Count == 0)
			{
				_logger.LogWarning("Deploy of {Project} failed: {Error}", project.Name, merge.Error);
				var failure = merge.Error ?? "The merge failed.";
				if (!cancellationToken.IsCancellationRequested)
				{
					await RecordOutcomeAsync(projectId, failure, project.DeployConflictJobId);
				}

				return Fail(failure);
			}

			if (automatic && project.DeployConflictJobId is Guid earlierJobId)
			{
				var conflict = $"'{release}' still conflicts with '{development}' after a job was queued to resolve it. Deploy it yourself to queue another.";
				_logger.LogWarning("Automatic deploy of {Project} still conflicts after job {JobId}; not queueing another", project.Name, earlierJobId);
				await RecordOutcomeAsync(projectId, conflict, earlierJobId);
				return new DeployResult { Outcome = DeployOutcome.Conflicted, Message = conflict, JobId = earlierJobId };
			}

			var conflictedFiles = merge.MergeConflictFiles.Select(file => file.FileName).ToList();
			Job job;
			try
			{
				job = await QueueConflictJobAsync(project, development, release, conflictedFiles, cancellationToken);
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				_logger.LogError(ex, "Deploy of {Project} conflicted, and no job could be queued to resolve it", project.Name);
				var failure = $"'{release}' conflicts with '{development}', and no job could be queued to resolve it: {ex.Message}";
				await RecordOutcomeAsync(projectId, failure, project.DeployConflictJobId);
				return Fail(failure);
			}

			await RecordOutcomeAsync(projectId, error: null, job.Id);
			_logger.LogInformation("Deploy of {Project} conflicted in {Count} file(s); queued job {JobId} to resolve them",
				project.Name, conflictedFiles.Count, job.Id);
			return new DeployResult
			{
				Outcome = DeployOutcome.ResolvingConflicts,
				Message = $"'{release}' has changes that conflict with '{development}' in {(conflictedFiles.Count == 1 ? "1 file" : $"{conflictedFiles.Count} files")}. " +
					"Nothing was deployed; a provider is resolving them on the development branch. Deploy again once its job finishes.",
				JobId = job.Id
			};
		}
		finally
		{
			deployLock.Release();
		}
	}

	public async Task<Dictionary<Guid, int>> GetPendingCountsAsync(CancellationToken cancellationToken = default)
	{
		var counts = new Dictionary<Guid, int>();
		await ReadReleaseBranchesAsync(await LoadReleaseProjectsAsync(cancellationToken), async (project, releaseRef, developmentRef) =>
			counts[project.Id] = await _releaseGit.CountChangesAsync(project.WorkingPath, releaseRef, developmentRef, cancellationToken), cancellationToken);
		return counts;
	}

	public async Task<List<ProjectDeployment>> GetDeploymentsAsync(CancellationToken cancellationToken = default)
	{
		var projects = await LoadReleaseProjectsAsync(cancellationToken);
		var busyProjects = await FindBusyProjectsAsync(projects, cancellationToken);
		var deployments = new List<ProjectDeployment>();
		await ReadReleaseBranchesAsync(projects, async (project, releaseRef, developmentRef) =>
		{
			var isDeploying = IsDeploying(project.Id);
			var (count, latest) = await _releaseGit.GetChangesAsync(project.WorkingPath, releaseRef, developmentRef, LatestChanges, cancellationToken);
			if (count == 0 && !isDeploying)
			{
				return;
			}

			deployments.Add(new ProjectDeployment
			{
				ProjectId = project.Id,
				ProjectName = project.Name,
				DevelopmentBranch = project.DevelopmentBranch!.Trim(),
				ReleaseBranch = project.ReleaseBranch!.Trim(),
				PendingCount = count,
				LatestChanges = latest,
				IsDeploying = isDeploying,
				ResolvingJobId = busyProjects.Contains(project.Id) ? await FindResolvingJobAsync(project, cancellationToken) : null,
				DeployError = project.DeployError,
				AutoDeploy = GetAutoDeployStatus(project, busyProjects)
			});
		}, cancellationToken);

		return deployments.OrderBy(deployment => deployment.ProjectName, StringComparer.OrdinalIgnoreCase).ToList();
	}

	public Task StartDeploysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default)
	{
		(_runner ?? throw new InvalidOperationException("Deploys can't run in the background here.")).Start(projectIds);
		return Task.CompletedTask;
	}

	/// <summary>Every project with both branches set, without its long text columns.</summary>
	private async Task<List<Project>> LoadReleaseProjectsAsync(CancellationToken cancellationToken) =>
		(await _dbContext.Projects
			.AsNoTracking()
			.Where(project => project.DevelopmentBranch != null && project.ReleaseBranch != null)
			.Select(project => new Project
			{
				Id = project.Id,
				Name = project.Name,
				WorkingPath = project.WorkingPath,
				DevelopmentBranch = project.DevelopmentBranch,
				ReleaseBranch = project.ReleaseBranch,
				IdeasProcessingActive = project.IdeasProcessingActive,
				AutoDeployEnabled = project.AutoDeployEnabled,
				AutoDeployTrigger = project.AutoDeployTrigger,
				AutoDeployNextRunAtUtc = project.AutoDeployNextRunAtUtc,
				DeployError = project.DeployError
			})
			.ToListAsync(cancellationToken))
			.Where(AutoDeploySchedule.HasReleaseBranches)
			.ToList();

	/// <summary>
	/// Hands each project's release and development refs to <paramref name="read"/>: the ones a deploy
	/// merges (origin's when origin has them), as of the last fetch. Skips projects whose branches don't exist.
	/// </summary>
	private async Task ReadReleaseBranchesAsync(IEnumerable<Project> projects, Func<Project, string, string, Task> read, CancellationToken cancellationToken)
	{
		foreach (var project in projects)
		{
			try
			{
				var developmentRef = await _releaseGit.ResolveRefAsync(project.WorkingPath, project.DevelopmentBranch!.Trim(), cancellationToken);
				var releaseRef = developmentRef == null
					? null
					: await _releaseGit.ResolveRefAsync(project.WorkingPath, project.ReleaseBranch!.Trim(), cancellationToken);
				if (developmentRef != null && releaseRef != null)
				{
					await read(project, releaseRef, developmentRef);
				}
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				_logger.LogDebug(ex, "Couldn't read the changes waiting to deploy for {Project}", project.Name);
			}
		}
	}

	/// <summary>
	/// The projects with work still to finish: an active job, or Start All, which queues its ideas
	/// one at a time and so leaves the project idle for a moment between them.
	/// </summary>
	internal async Task<HashSet<Guid>> FindBusyProjectsAsync(IReadOnlyCollection<Project> projects, CancellationToken cancellationToken)
	{
		var projectIds = projects.Select(project => project.Id).ToList();
		var busy = (await _dbContext.Jobs
			.AsNoTracking()
			.Where(job => projectIds.Contains(job.ProjectId) && ActiveStatuses.Contains(job.Status))
			.Select(job => job.ProjectId)
			.Distinct()
			.ToListAsync(cancellationToken))
			.ToHashSet();
		busy.UnionWith(projects.Where(project => project.IdeasProcessingActive).Select(project => project.Id));
		return busy;
	}

	private static AutoDeployStatus GetAutoDeployStatus(Project project, HashSet<Guid> busyProjects) => new()
	{
		Enabled = project.AutoDeployEnabled,
		Trigger = project.AutoDeployTrigger,
		NextRunAtUtc = project.AutoDeployNextRunAtUtc,
		WaitingForJobs = project.AutoDeployTrigger == AutoDeployTrigger.AfterJobs && busyProjects.Contains(project.Id)
	};

	/// <summary>
	/// Keeps how a deploy went for the Deployments page and the next automatic one. Written straight
	/// to the row, so it can't undo settings being saved at the same time.
	/// </summary>
	private async Task RecordOutcomeAsync(Guid projectId, string? error, Guid? conflictJobId)
	{
		var stored = error is { Length: > ValidationLimits.ProjectDeployErrorMaxLength } ? error[..ValidationLimits.ProjectDeployErrorMaxLength] : error;
		await _dbContext.Projects
			.Where(project => project.Id == projectId)
			.ExecuteUpdateAsync(update => update
				.SetProperty(project => project.DeployError, stored)
				.SetProperty(project => project.DeployConflictJobId, conflictJobId), CancellationToken.None);
	}

	private Task<Job> QueueConflictJobAsync(Project project, string development, string release, IReadOnlyList<string> conflictedFiles, CancellationToken cancellationToken)
	{
		var fileList = string.Join(Environment.NewLine, conflictedFiles.Take(30).Select(file => $"- {file}"));
		return _jobService.CreateAsync(new Job
		{
			ProjectId = project.Id,
			Title = $"Resolve conflicts to deploy {development} to {release}",
			GoalPrompt =
				$"Deploying '{development}' to '{release}' hit merge conflicts, so nothing was deployed. " +
				$"Merge '{release}' into '{development}' and resolve the conflicts so the next deploy goes through cleanly. " +
				$"VibeSwarm starts the merge before you begin. The deploy conflicted in:{Environment.NewLine}{fileList}",
			Branch = development,
			MergeFromBranch = release,
			GitChangeDeliveryMode = GitChangeDeliveryMode.CommitToBranch,
			CommitModeOverride = AutoCommitMode.CommitAndPush,
			Priority = ConflictJobPriority
		}, cancellationToken);
	}

	private async Task<Guid?> FindResolvingJobAsync(Project project, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(project.ReleaseBranch))
		{
			return null;
		}

		var release = project.ReleaseBranch.Trim();
		return await _dbContext.Jobs
			.AsNoTracking()
			.Where(job => job.ProjectId == project.Id && job.MergeFromBranch == release && ActiveStatuses.Contains(job.Status))
			.OrderByDescending(job => job.CreatedAt)
			.Select(job => (Guid?)job.Id)
			.FirstOrDefaultAsync(cancellationToken);
	}

	private async Task<Project> LoadProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
		await _dbContext.Projects.AsNoTracking().FirstOrDefaultAsync(project => project.Id == projectId, cancellationToken)
			?? throw new KeyNotFoundException("Project not found.");

	private static DeployResult Fail(string message) => new() { Outcome = DeployOutcome.Failed, Message = message };
}

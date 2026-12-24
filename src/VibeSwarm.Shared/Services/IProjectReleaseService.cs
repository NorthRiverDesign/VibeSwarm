using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// Deploys a project by merging its development branch into its release branch, which CI/CD
/// ships from. Changes collect on development until the user deploys them, or until the project's
/// auto-deploy does.
/// </summary>
public interface IProjectReleaseService
{
	Task<ProjectReleaseStatus> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default);

	/// <summary>
	/// Merges the development branch, as it is on origin, into the release branch and pushes it.
	/// When the two conflict, nothing is pushed and a job is queued for a provider to resolve the
	/// conflicts on the development branch; deploying again afterwards goes through cleanly.
	/// </summary>
	Task<DeployResult> DeployAsync(Guid projectId, CancellationToken cancellationToken = default);

	/// <summary>
	/// How many commits wait to deploy, keyed by project, for every project with both branches set
	/// whose branches exist. Read from the last fetch, never fetching, so a list of projects can ask
	/// without racing running jobs for the checkout's ref locks.
	/// </summary>
	Task<Dictionary<Guid, int>> GetPendingCountsAsync(CancellationToken cancellationToken = default);

	/// <summary>
	/// The projects with changes waiting to deploy, by name. Reads the last fetch, as
	/// <see cref="GetPendingCountsAsync"/> does.
	/// </summary>
	Task<List<ProjectDeployment>> GetDeploymentsAsync(CancellationToken cancellationToken = default);

	/// <summary>
	/// Deploys the projects one after another in the background and returns at once, so a phone that
	/// locks or loses its connection doesn't stop them. <see cref="GetDeploymentsAsync"/> shows
	/// which are still going and what went wrong.
	/// </summary>
	Task StartDeploysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default);
}

/// <summary>A project with changes waiting to deploy.</summary>
public sealed class ProjectDeployment
{
	public Guid ProjectId { get; set; }

	public string ProjectName { get; set; } = string.Empty;

	public string DevelopmentBranch { get; set; } = string.Empty;

	public string ReleaseBranch { get; set; } = string.Empty;

	public int PendingCount { get; set; }

	/// <summary>The newest few of the waiting commits.</summary>
	public List<ReleaseChange> LatestChanges { get; set; } = [];

	/// <summary>Whether a deploy is running, or waiting its turn.</summary>
	public bool IsDeploying { get; set; }

	/// <summary>The job resolving conflicts between the branches, while it is queued or running.</summary>
	public Guid? ResolvingJobId { get; set; }

	/// <summary>Why the last deploy didn't go out.</summary>
	public string? DeployError { get; set; }

	public AutoDeployStatus AutoDeploy { get; set; } = new();

	public bool CanDeploy => !IsDeploying && ResolvingJobId == null;
}

/// <summary>Whether a project deploys itself, and when it next will.</summary>
public sealed class AutoDeployStatus
{
	public bool Enabled { get; set; }

	public AutoDeployTrigger Trigger { get; set; }

	/// <summary>When a scheduled deploy runs next, or a failed automatic one is tried again.</summary>
	public DateTime? NextRunAtUtc { get; set; }

	/// <summary>Whether a deploy after jobs is held back by work still queued or running.</summary>
	public bool WaitingForJobs { get; set; }
}

public sealed class ProjectReleaseStatus
{
	public string? DevelopmentBranch { get; set; }

	public string? ReleaseBranch { get; set; }

	public bool IsConfigured => !string.IsNullOrWhiteSpace(DevelopmentBranch) && !string.IsNullOrWhiteSpace(ReleaseBranch);

	/// <summary>Commits on the development branch the release branch doesn't have yet, newest first.</summary>
	public List<ReleaseChange> PendingChanges { get; set; } = [];

	/// <summary>How many commits are waiting in total; <see cref="PendingChanges"/> lists only the latest.</summary>
	public int PendingCount { get; set; }

	/// <summary>The latest commit on the release branch: the last thing deployed.</summary>
	public ReleaseChange? ReleaseHead { get; set; }

	/// <summary>The job resolving conflicts between the branches, while it is queued or running.</summary>
	public Guid? ResolvingJobId { get; set; }

	/// <summary>Why the branches couldn't be read, such as a branch that doesn't exist yet.</summary>
	public string? Error { get; set; }

	/// <summary>Why the last deploy, automatic or not, didn't go out.</summary>
	public string? DeployError { get; set; }

	public AutoDeployStatus AutoDeploy { get; set; } = new();
}

public sealed class ReleaseChange
{
	public string Hash { get; set; } = string.Empty;

	public string Subject { get; set; } = string.Empty;

	public DateTime CommittedAt { get; set; }
}

public enum DeployOutcome
{
	Deployed,
	NothingToDeploy,
	ResolvingConflicts,
	Failed,

	/// <summary>An automatic deploy hit conflicts that a job already tried to resolve, so it queued no other.</summary>
	Conflicted
}

public sealed class DeployResult
{
	public DeployOutcome Outcome { get; set; }

	public string Message { get; set; } = string.Empty;

	public string? CommitHash { get; set; }

	/// <summary>The conflict-resolution job, when the deploy handed conflicts to a provider.</summary>
	public Guid? JobId { get; set; }
}

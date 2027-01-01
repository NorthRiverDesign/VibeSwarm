using Microsoft.EntityFrameworkCore;
using System.Text;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Jobs that work in several repositories at once. The agent starts in the project's VibeSwarm folder
/// (<see cref="ProjectFiles"/>). Around it, each step that touches git runs once per repository, on a
/// copy of the job narrowed to that one, so a repository is prepared, saved, checked and delivered
/// the same way whether or not it is the job's only one.
/// </summary>
public partial class JobProcessingService
{
	/// <summary>What the run changed in one repository.</summary>
	/// <param name="Unread">The change couldn't be read, so it is checked and delivered like any other.</param>
	private sealed record RepositoryChange(JobRepository Repository, string? Diff, IReadOnlyList<string> CommitLog, bool Unread = false)
	{
		public bool HasWork => Diff != null || Unread;
	}

	/// <summary>
	/// Settles where the run starts: in the project's own folder, or outside it with the repositories
	/// listed in <see cref="Job.Repositories"/>. The choice is kept on the job, so a follow-up or a
	/// resumed run starts where its session did even if the project has gained a repository since.
	/// Returns a notice when a repository the job was to work in has left the project.
	/// </summary>
	private async Task<string?> ChooseRepositoriesAsync(Job job, VibeSwarmDbContext dbContext, CancellationToken cancellationToken)
	{
		if (job.Project is not { } project)
		{
			return null;
		}

		if (await StartsInOwnFolderAsync(job, project, dbContext, cancellationToken))
		{
			job.RepositoryIds = [];
			job.Repositories = null;
			await dbContext.SaveChangesAsync(cancellationToken);
			return null;
		}

		var wanted = job.RepositoryIds;
		var chosen = project.GetRepositories()
			.Where(repository => wanted == null || wanted.Contains(repository.Id))
			.ToList();
		if (chosen.Count == 0)
		{
			throw new GitPreparationException("None of the repositories this job works in belongs to the project any more.");
		}

		var earlier = job.Repositories ?? [];
		job.Repositories = chosen.Select(repository =>
		{
			var entry = earlier.FirstOrDefault(entry => entry.RepositoryId == repository.Id)?.StartOver(keepSavedWork: true)
				?? new JobRepository { RepositoryId = repository.Id };
			entry.Name = repository.Name;
			entry.Path = repository.Path;
			return entry;
		}).ToList();
		job.RepositoryIds = chosen.Select(repository => repository.Id).ToList();
		await dbContext.SaveChangesAsync(cancellationToken);

		var left = earlier.Where(entry => chosen.All(repository => repository.Id != entry.RepositoryId)).ToList();
		return left.Count == 0
			? null
			: $"Left out, no longer part of the project: {string.Join(", ", left.Select(entry => $"{entry.Name} ({entry.Path})"))}.";
	}

	private static async Task<bool> StartsInOwnFolderAsync(Job job, Project project, VibeSwarmDbContext dbContext, CancellationToken cancellationToken)
	{
		// The instances of a swarm and a job that merges a branch in work on one checkout: the project's first.
		if (job.RepositoryIds is { Count: 0 } || job.SwarmId.HasValue || !string.IsNullOrWhiteSpace(job.MergeFromBranch))
		{
			return true;
		}

		// Nothing chosen and no run has settled it: all of the project's repositories, unless the job
		// ran before the project had several.
		return job.RepositoryIds == null
			&& (!project.HasSeveralRepositories
				|| !string.IsNullOrEmpty(job.SessionId)
				|| await dbContext.JobChangeSets.AnyAsync(changeSet => changeSet.JobId == job.Id, cancellationToken));
	}

	private static bool IsFirstRepository(Job job, JobRepository repository) => repository.RepositoryId == job.ProjectId;

	/// <summary>
	/// The job as it stands for one of its repositories: its own fields, with that repository's folder,
	/// branch, commands and git state in place of the project's. Never saved; what a step leaves on it
	/// is copied back to <paramref name="repository"/> by whoever ran the step.
	/// </summary>
	private static Job NarrowToRepository(Job job, JobRepository repository, string? branch)
	{
		var project = job.Project;
		var settings = project?.GetRepositories().FirstOrDefault(candidate => candidate.Id == repository.RepositoryId);
		var isFirst = IsFirstRepository(job, repository);
		var ownBranch = string.IsNullOrWhiteSpace(settings?.Branch) ? null : settings.Branch.Trim();
		// A branch made for the job starts from, and goes back to, the branch the repository works on.
		// Otherwise the work is on that branch already and goes where the job's work does.
		var targetBranch = !isFirst && ownBranch != null && !string.IsNullOrWhiteSpace(branch) && branch != ownBranch
			? ownBranch
			: job.TargetBranch;
		return new Job
		{
			Id = job.Id,
			ProjectId = job.ProjectId,
			ProviderId = job.ProviderId,
			Provider = job.Provider,
			Title = job.Title,
			GoalPrompt = job.GoalPrompt,
			SessionSummary = job.SessionSummary,
			ConsoleOutput = job.ConsoleOutput,
			Status = job.Status,
			Branch = branch,
			TargetBranch = targetBranch,
			GitChangeDeliveryMode = job.GitChangeDeliveryMode,
			CommitModeOverride = job.CommitModeOverride,
			GitCommitBefore = repository.GitCommitBefore,
			GitCommitHash = repository.GitCommitHash,
			BuildVerified = job.BuildVerified,
			BuildCheckedTreeHash = repository.BuildCheckedTreeHash,
			Project = project == null ? null : new Project
			{
				Id = project.Id,
				Name = project.Name,
				WorkingPath = repository.Path,
				DevelopmentBranch = ownBranch,
				DefaultTargetBranch = project.DefaultTargetBranch,
				BuildVerificationEnabled = project.BuildVerificationEnabled,
				BuildCommand = settings?.BuildCommand,
				TestCommand = settings?.TestCommand,
				AutoCommitMode = project.AutoCommitMode,
				IdeasAutoCommit = project.IdeasAutoCommit,
				CommitSummaryInferenceProviderId = project.CommitSummaryInferenceProviderId,
				CommitSummaryInferenceModelId = project.CommitSummaryInferenceModelId,
				Trust = project.Trust
			}
		};
	}

	private static Job NarrowToRepository(Job job, JobRepository repository) => NarrowToRepository(job, repository, repository.Branch);

	/// <summary>
	/// Brings every repository of the job up to date on its branch, as a job with one does, puts back
	/// what earlier runs did in each, and links them into the folder the agent starts in.
	/// </summary>
	private async Task PrepareRepositoriesAsync(Job job, JobExecutionContext executionContext, VibeSwarmDbContext dbContext, CancellationToken cancellationToken)
	{
		var repositories = job.Repositories!;
		if (repositories.FirstOrDefault(repository => !Directory.Exists(repository.Path)) is { } missing)
		{
			throw new GitPreparationException($"{missing.Name}: its folder {missing.Path} doesn't exist.");
		}

		using (KeepJobAlive(job.Id))
		using (await LockCheckoutAsync(job.ProjectId, cancellationToken))
		{
			var jobBranch = await FindBranchOfItsOwnAsync(job, cancellationToken);
			foreach (var repository in repositories)
			{
				if (!await _versionControlService.IsGitRepositoryAsync(repository.Path, cancellationToken))
				{
					continue;
				}

				try
				{
					await PrepareRepositoryAsync(job, repository, jobBranch, dbContext, cancellationToken);
				}
				catch (GitRemoteUnavailableException ex)
				{
					throw new GitRemoteUnavailableException($"{repository.Name}: {ex.Message}");
				}
				catch (GitPreparationException ex)
				{
					throw new GitPreparationException($"{repository.Name}: {ex.Message}");
				}
			}

			await EnsureProjectIsSafeAsync(job, cancellationToken);
		}

		job.GitCommitBefore = repositories[0].GitCommitBefore;
		executionContext.GitCommitBefore = job.GitCommitBefore;
		executionContext.PriorWorkRestore = await RestoreRepositoriesAsync(job, executionContext, dbContext, cancellationToken);
		await dbContext.SaveChangesAsync(cancellationToken);

		if (_workSnapshots != null)
		{
			foreach (var repository in repositories)
			{
				if (await _versionControlService.IsGitRepositoryAsync(repository.Path, cancellationToken))
				{
					executionContext.RepositoryWorktreesBefore[repository.RepositoryId] = await _workSnapshots.ListWorktreesAsync(repository.Path, cancellationToken);
				}
			}
		}

		ProjectFiles.LinkRepositories(job.ProjectId, repositories.Select(repository => (repository.Name, repository.Path)).ToList());
	}

	private async Task PrepareRepositoryAsync(Job job, JobRepository repository, string? jobBranch, VibeSwarmDbContext dbContext, CancellationToken cancellationToken)
	{
		var isFirst = IsFirstRepository(job, repository);
		if (isFirst)
		{
			await SweepSwarmWorktreesAsync(job, repository.Path, dbContext, cancellationToken);
		}

		// A run that already put this repository on the job's branch goes back to it.
		var branch = isFirst || (jobBranch == null && repository.Branch == job.Branch?.Trim()) ? job.Branch?.Trim() : jobBranch;
		var part = NarrowToRepository(job, repository, branch);
		var checkpointBaseBranch = await PreserveWorkingTreeBeforeBranchPreparationAsync(
			part,
			repository.Path,
			dbContext,
			captureJobDiff: false,
			reason: "Protected local changes before preparing the job branch.",
			cancellationToken: cancellationToken);
		KeepRecoveryBranch(job, repository, part);
		await dbContext.SaveChangesAsync(cancellationToken);

		var activity = $"Syncing {repository.Name}...";
		await UpdateHeartbeatAsync(job.Id, activity, dbContext, cancellationToken);
		await NotifyJobActivityAsync(job.Id, activity, DateTime.UtcNow);

		await PrepareWorkingBranchAsync(part, repository.Path, checkpointBaseBranch, cancellationToken);
		repository.Branch = await _versionControlService.GetCurrentBranchAsync(repository.Path, cancellationToken);
		repository.GitCommitBefore = await _versionControlService.GetCurrentCommitHashAsync(repository.Path, cancellationToken);
		await dbContext.SaveChangesAsync(cancellationToken);
	}

	/// <summary>
	/// The branch a job was given to work on, when it isn't simply the one the project's first
	/// repository is worked on. The other repositories then use the same branch, made where it is
	/// missing; otherwise each stays on its own.
	/// </summary>
	private async Task<string?> FindBranchOfItsOwnAsync(Job job, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(job.Branch))
		{
			return null;
		}

		var usual = string.IsNullOrWhiteSpace(job.Project?.DevelopmentBranch)
			? await _versionControlService.GetCurrentBranchAsync(job.Project!.WorkingPath, cancellationToken)
			: job.Project.DevelopmentBranch.Trim();
		var branch = job.Branch.Trim();
		return string.Equals(branch, usual, StringComparison.Ordinal) ? null : branch;
	}

	/// <summary>Records the branch a repository's uncommitted changes were moved to, on it and on the job.</summary>
	private static void KeepRecoveryBranch(Job job, JobRepository repository, Job part)
	{
		if (part.GitCheckpointStatus != GitCheckpointStatus.Preserved || string.IsNullOrEmpty(part.GitCheckpointBranch))
		{
			return;
		}

		repository.RecoveryBranch = part.GitCheckpointBranch;
		job.GitCheckpointStatus = part.GitCheckpointStatus;
		job.GitCheckpointBranch = part.GitCheckpointBranch;
		job.GitCheckpointBaseBranch = part.GitCheckpointBaseBranch;
		job.GitCheckpointCommitHash = part.GitCheckpointCommitHash;
		job.GitCheckpointReason = $"{repository.Name}: {part.GitCheckpointReason}";
		job.GitCheckpointCapturedAt = part.GitCheckpointCapturedAt;
	}

	/// <summary>
	/// <see cref="RestorePriorRunWorkAsync"/> for each of the job's repositories. What it did in each
	/// is kept for the delivery checks; the sum of it is returned for the prompt.
	/// </summary>
	private async Task<JobWorkRestoreResult?> RestoreRepositoriesAsync(
		Job job,
		JobExecutionContext executionContext,
		VibeSwarmDbContext dbContext,
		CancellationToken cancellationToken)
	{
		if (_workSnapshots == null)
		{
			return null;
		}

		var resumes = JobRecoveryHelper.IsResumeCandidate(job) && job.Repositories!.Any(repository => !string.IsNullOrWhiteSpace(repository.WorkSnapshotCommit));
		var finishedStep = !resumes && job.TeamRun
			? await dbContext.JobSteps
				.Where(step => step.JobId == job.Id && step.Status == JobStepStatus.Done && step.SnapshotCommit != null)
				.OrderByDescending(step => step.Order)
				.FirstOrDefaultAsync(cancellationToken)
			: null;
		var priorRuns = resumes || finishedStep != null
			? []
			: (await dbContext.JobChangeSets
				.AsNoTracking()
				.Where(changeSet => changeSet.JobId == job.Id)
				.OrderByDescending(changeSet => changeSet.FollowUpIndex)
				.Select(changeSet => changeSet.Repositories)
				.ToListAsync(cancellationToken))
				.OfType<List<JobRepository>>()
				.ToList();

		var results = new List<(JobRepository Repository, JobWorkRestoreResult Result)>();
		foreach (var repository in job.Repositories!)
		{
			var result = await RestoreRepositoryAsync(job, repository, resumes, finishedStep?.Repositories, priorRuns, dbContext, cancellationToken);
			if (result == null)
			{
				continue;
			}

			_logger.LogInformation("Restored earlier work of job {JobId} in {Repository}: {Outcome}", job.Id, repository.Name, result.Outcome);
			executionContext.RepositoryRestores[repository.RepositoryId] = result;
			results.Add((repository, result));
		}

		if (finishedStep != null && results.Any(entry => entry.Result.Outcome != JobWorkRestoreOutcome.Failed))
		{
			// Saved again on top of where the branches are now, so the next step is measured from here.
			finishedStep.SnapshotCommit = await SaveRunWorkSnapshotAsync(job, string.Empty, null, cancellationToken) ?? finishedStep.SnapshotCommit;
			finishedStep.Repositories = job.Repositories!.Select(repository => repository.Clone()).ToList();
			job.WorkSnapshotCommit = finishedStep.SnapshotCommit;
			await dbContext.SaveChangesAsync(cancellationToken);
		}

		return SumUpRestores(results);
	}

	private async Task<JobWorkRestoreResult?> RestoreRepositoryAsync(
		Job job,
		JobRepository repository,
		bool resumes,
		List<JobRepository>? finishedStep,
		IReadOnlyList<List<JobRepository>> priorRuns,
		VibeSwarmDbContext dbContext,
		CancellationToken cancellationToken)
	{
		try
		{
			var snapshot = resumes
				? repository.WorkSnapshotCommit
				: finishedStep?.FirstOrDefault(entry => entry.RepositoryId == repository.RepositoryId)?.WorkSnapshotCommit;
			foreach (var run in priorRuns.Select(run => run.FirstOrDefault(entry => entry.RepositoryId == repository.RepositoryId)).OfType<JobRepository>())
			{
				if (!string.IsNullOrWhiteSpace(run.GitCommitHash)
					&& await _workSnapshots!.IsInHeadAsync(repository.Path, run.GitCommitHash, cancellationToken))
				{
					return JobWorkRestoreResult.AlreadyOnBranch();
				}

				if (!string.IsNullOrWhiteSpace(run.WorkSnapshotCommit))
				{
					snapshot = run.WorkSnapshotCommit;
					break;
				}
			}

			if (string.IsNullOrWhiteSpace(snapshot))
			{
				return null;
			}

			var activity = $"Restoring earlier changes in {repository.Name}...";
			await UpdateHeartbeatAsync(job.Id, activity, dbContext, cancellationToken);
			await NotifyJobActivityAsync(job.Id, activity, DateTime.UtcNow);
			return await _workSnapshots!.RestoreAsync(repository.Path, snapshot, cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogWarning(ex, "Could not restore earlier work of job {JobId} in {Repository}", job.Id, repository.Name);
			return JobWorkRestoreResult.Failed(ex.Message);
		}
	}

	internal static JobWorkRestoreResult? SumUpRestores(IReadOnlyList<(JobRepository Repository, JobWorkRestoreResult Result)> results)
	{
		if (results.Count == 0)
		{
			return null;
		}

		var failed = results.Where(entry => entry.Result.Outcome == JobWorkRestoreOutcome.Failed).ToList();
		var outcome = failed.Count > 0 ? JobWorkRestoreOutcome.Failed
			: results.Any(entry => entry.Result.Outcome == JobWorkRestoreOutcome.Conflicted) ? JobWorkRestoreOutcome.Conflicted
			: results.Any(entry => entry.Result.Outcome == JobWorkRestoreOutcome.Restored) ? JobWorkRestoreOutcome.Restored
			: JobWorkRestoreOutcome.AlreadyOnBranch;
		return new JobWorkRestoreResult
		{
			Outcome = outcome,
			Files = Prefixed(result => result.Files),
			ConflictedFiles = Prefixed(result => result.ConflictedFiles),
			Error = failed.Count == 0 ? null : string.Join("; ", failed.Select(entry => $"{entry.Repository.Name}: {entry.Result.Error?.Split('\n')[0].Trim()}"))
		};

		List<string> Prefixed(Func<JobWorkRestoreResult, IReadOnlyList<string>> files) => results
			.SelectMany(entry => files(entry.Result).Select(file => RepositoryDiff.PrefixPath(entry.Repository.Name, file)))
			.ToList();
	}

	/// <summary>
	/// Saves the work in each of the job's repositories. Returns one of the snapshots, which only tells
	/// that there is saved work: each repository's own is on its <see cref="JobRepository"/>.
	/// </summary>
	private async Task<string?> SaveRepositorySnapshotsAsync(Job job, CancellationToken cancellationToken)
	{
		string? saved = null;
		foreach (var repository in job.Repositories!.Where(repository => Directory.Exists(repository.Path)))
		{
			var snapshot = await SaveRunWorkSnapshotAsync(NarrowToRepository(job, repository), repository.Path, repository.GitCommitBefore, cancellationToken);
			repository.WorkSnapshotCommit = snapshot ?? repository.WorkSnapshotCommit;
			saved ??= snapshot;
		}

		return saved;
	}

	/// <summary>
	/// Moves the uncommitted changes of a stopped run to a recovery branch in each repository. One that
	/// can't be moved doesn't keep the others from it.
	/// </summary>
	private async Task PreserveRepositoriesAsync(Job job, VibeSwarmDbContext dbContext, bool captureJobDiff, string reason, CancellationToken cancellationToken)
	{
		var diffs = new List<(string, string?)>();
		var changedFiles = 0;
		foreach (var repository in job.Repositories!.Where(repository => Directory.Exists(repository.Path)))
		{
			var part = NarrowToRepository(job, repository);
			try
			{
				await PreserveWorkingTreeBeforeBranchPreparationAsync(part, repository.Path, dbContext, captureJobDiff, reason, cancellationToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				_logger.LogWarning(ex, "Could not move the changes of job {JobId} in {Repository} to a recovery branch", job.Id, repository.Name);
			}

			KeepRecoveryBranch(job, repository, part);
			diffs.Add((repository.Name, part.GitDiff));
			if (captureJobDiff && part.ChangedFilesCount is int count)
			{
				repository.ChangedFilesCount = count;
				changedFiles += count;
			}
		}

		if (captureJobDiff && RepositoryDiff.Combine(diffs) is { } diff)
		{
			job.GitDiff = diff;
			job.ChangedFilesCount = changedFiles;
		}

		await dbContext.SaveChangesAsync(cancellationToken);
	}

	private async Task<IReadOnlyList<RepositoryChange>> ReadRepositoryChangesAsync(Job job, int maxAttempts, CancellationToken cancellationToken)
	{
		for (var attempt = 1; ; attempt++)
		{
			var changes = new List<RepositoryChange>();
			foreach (var repository in job.Repositories!)
			{
				try
				{
					var (diff, commitLog) = await CaptureGitDiffWithRetryAsync(repository.Path, repository.GitCommitBefore, cancellationToken, maxAttempts: 1);
					changes.Add(new RepositoryChange(repository, diff, commitLog ?? []));
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					_logger.LogWarning(ex, "Could not read the changes of job {JobId} in {Repository}", job.Id, repository.Name);
					changes.Add(new RepositoryChange(repository, null, [], Unread: true));
				}
			}

			if (attempt >= maxAttempts || changes.Any(change => change.HasWork))
			{
				return changes;
			}

			await Task.Delay(1000, cancellationToken);
		}
	}

	/// <summary>
	/// Runs <paramref name="check"/> on each changed repository, stopping at the first that fails, and
	/// sums the build results up on the job. One repository's failed check holds them all back: a
	/// change across repositories is only whole with every part of it.
	/// </summary>
	private static async Task<bool> CheckRepositoriesAsync(
		Job job,
		IEnumerable<(JobRepository Repository, Job Part)> parts,
		Func<JobRepository, Job, Task<bool>> check)
	{
		var output = new StringBuilder();
		bool? verified = null;
		foreach (var (repository, part) in parts)
		{
			part.BuildOutput = null;
			repository.Problem = null;
			var passed = await check(repository, part);
			if (!passed)
			{
				repository.Problem = "Its checks failed, so nothing was committed in any repository.";
				job.BuildVerified = false;
				job.BuildOutput = TruncateBuildOutput($"=== {repository.Name} ==={Environment.NewLine}{part.BuildOutput}");
				return false;
			}

			if (!string.IsNullOrWhiteSpace(part.BuildOutput))
			{
				verified = part.BuildVerified;
				output.AppendLine($"=== {repository.Name} ===").AppendLine(part.BuildOutput);
			}
		}

		// Nothing was built when the review had already built exactly this; its result stands.
		if (output.Length > 0)
		{
			job.BuildVerified = verified;
			job.BuildOutput = TruncateBuildOutput(output.ToString());
		}

		return true;
	}

	/// <summary>The review's build check: every repository the job changed, each with its own commands.</summary>
	private async Task<bool> VerifyRepositoryBuildsAsync(Job job, bool rememberTrees, CancellationToken cancellationToken)
	{
		var parts = (await ReadRepositoryChangesAsync(job, maxAttempts: 1, cancellationToken))
			.Where(change => change.HasWork)
			.Select(change => (change.Repository, NarrowToRepository(job, change.Repository)));
		return await CheckRepositoriesAsync(job, parts, async (repository, part) =>
		{
			if (!await VerifyBuildAsync(part, repository.Path, cancellationToken))
			{
				return false;
			}

			if (rememberTrees && part.BuildVerified == true && part.BuildOutput != null && _workSnapshots != null)
			{
				repository.BuildCheckedTreeHash = await _workSnapshots.HashWorkingTreeAsync(repository.Path, cancellationToken);
			}

			return true;
		});
	}

	/// <summary>Whether delivery builds anything the job works in.</summary>
	private static bool HasBuildToVerify(Job job)
	{
		if (job.Project is not { BuildVerificationEnabled: true } project)
		{
			return false;
		}

		return job.StartsOutsideRepositories
			? project.GetRepositories().Any(repository => !string.IsNullOrWhiteSpace(repository.BuildCommand)
				&& job.Repositories!.Any(entry => entry.RepositoryId == repository.Id))
			: !string.IsNullOrWhiteSpace(project.BuildCommand);
	}

	/// <summary>
	/// The job's change for a reviewer, across its repositories. <paramref name="stepStart"/> is how the
	/// step before left each one, when only the current step is under review.
	/// </summary>
	private async Task<string?> DiffRepositoriesForReviewAsync(Job job, IReadOnlyList<JobRepository>? stepStart, bool onlyStep, CancellationToken cancellationToken)
	{
		var diffs = new List<(string, string?)>();
		foreach (var repository in job.Repositories!)
		{
			var baseCommit = stepStart?.FirstOrDefault(entry => entry.RepositoryId == repository.RepositoryId)?.WorkSnapshotCommit ?? repository.GitCommitBefore;
			var diff = onlyStep && _workSnapshots != null && !string.IsNullOrWhiteSpace(baseCommit)
				? await _workSnapshots.DiffWorkingTreeAgainstAsync(repository.Path, baseCommit, cancellationToken)
				: null;
			diffs.Add((repository.Name, diff ?? await _versionControlService.GetWorkingDirectoryDiffAsync(repository.Path, baseCommit, cancellationToken)));
		}

		return RepositoryDiff.Combine(diffs);
	}

	/// <summary>The files the job changed since it started, each led by its repository's name when it has several.</summary>
	private async Task<IReadOnlyList<string>> ListChangedFilesAsync(Job job, string workingDirectory, string? baseCommit, CancellationToken cancellationToken)
	{
		if (!job.StartsOutsideRepositories)
		{
			return await _versionControlService.GetChangedFilesAsync(workingDirectory, baseCommit, cancellationToken);
		}

		var files = new List<string>();
		foreach (var repository in job.Repositories!)
		{
			files.AddRange((await _versionControlService.GetChangedFilesAsync(repository.Path, repository.GitCommitBefore, cancellationToken))
				.Select(file => RepositoryDiff.PrefixPath(repository.Name, file)));
		}

		return files;
	}

	/// <summary>
	/// The end of a job's run across its repositories: records what changed in each, then checks,
	/// commits and pushes them, and saves the work for a follow-up. Returns whether anything changed.
	/// </summary>
	private async Task<bool> CompleteRepositoriesAsync(
		Job job,
		JobStatus status,
		JobExecutionContext executionContext,
		VibeSwarmDbContext dbContext,
		CancellationToken cancellationToken)
	{
		// Brief delay to let git release file locks after the agent process exits
		await Task.Delay(750, cancellationToken);

		var changes = (await ReadRepositoryChangesAsync(job, maxAttempts: 2, cancellationToken)).Where(change => change.HasWork).ToList();
		await RecordRepositoryChangesAsync(job, changes, cancellationToken);

		var parts = new List<(JobRepository Repository, Job Part)>();
		foreach (var change in changes)
		{
			var part = NarrowToRepository(job, change.Repository);
			part.GitDiff = change.Diff;
			parts.Add((change.Repository, part));
			try
			{
				await TryRecordAgentCommitAsync(part, change.Repository.Path, cancellationToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				_logger.LogWarning(ex, "Could not check {Repository} for commits job {JobId} made itself", change.Repository.Name, job.Id);
			}
		}

		if (status == JobStatus.Completed && ShouldProcessGitDelivery(job) && parts.Count > 0)
		{
			await DeliverRepositoriesAsync(job, parts, executionContext, dbContext, cancellationToken);
		}

		foreach (var (repository, part) in parts)
		{
			repository.GitCommitHash = part.GitCommitHash;
			repository.PullRequestNumber = part.PullRequestNumber;
			repository.PullRequestUrl = part.PullRequestUrl;
			repository.Problem = part.ErrorMessage ?? repository.Problem;
			if (!string.IsNullOrWhiteSpace(part.ErrorMessage))
			{
				job.ErrorMessage = CombineNotices(job.ErrorMessage, $"{repository.Name}: {part.ErrorMessage}");
			}
		}

		SumUpRepositories(job);

		// Only what this run leaves behind: a repository it ended up not changing has nothing to restore.
		foreach (var repository in job.Repositories!)
		{
			repository.WorkSnapshotCommit = null;
		}

		job.WorkSnapshotCommit = await SaveRepositorySnapshotsAsync(job, cancellationToken);
		return changes.Any(change => change.Diff != null);
	}

	private async Task RecordRepositoryChangesAsync(Job job, IReadOnlyList<RepositoryChange> changes, CancellationToken cancellationToken)
	{
		foreach (var repository in job.Repositories!)
		{
			repository.ChangedFilesCount = changes.Any(change => change.Repository == repository) ? null : 0;
		}

		foreach (var change in changes)
		{
			try
			{
				change.Repository.ChangedFilesCount = (await _versionControlService.GetChangedFilesAsync(
					change.Repository.Path, change.Repository.GitCommitBefore, cancellationToken)).Count;
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				_logger.LogWarning(ex, "Failed to count changed files for job {JobId} in {Repository}", job.Id, change.Repository.Name);
			}
		}

		job.ChangedFilesCount = changes.Sum(change => change.Repository.ChangedFilesCount ?? 0);
		if (RepositoryDiff.Combine(changes.Select(change => (change.Repository.Name, change.Diff))) is not { } diff)
		{
			return;
		}

		job.GitDiff = diff;
		if (string.IsNullOrWhiteSpace(job.SessionSummary)
			&& JobSummaryGenerator.GenerateSummary(job, changes.SelectMany(change => change.CommitLog).ToList()) is { Length: > 0 } summary)
		{
			job.SessionSummary = summary;
		}
	}

	/// <summary>
	/// Nothing is committed until every changed repository has passed its checks, so a change that
	/// fails in one isn't delivered in the others without it. Pushes wait until all are committed.
	/// </summary>
	private async Task DeliverRepositoriesAsync(
		Job job,
		IReadOnlyList<(JobRepository Repository, Job Part)> parts,
		JobExecutionContext executionContext,
		VibeSwarmDbContext dbContext,
		CancellationToken cancellationToken)
	{
		var passed = await CheckRepositoriesAsync(job, parts, async (repository, part) =>
			await VerifyWorkIsSafeAsync(part, repository.Path, cancellationToken)
			&& await VerifyRestoreConflictsResolvedAsync(part, repository.Path, executionContext.RepositoryRestores.GetValueOrDefault(repository.RepositoryId), cancellationToken)
			&& await VerifyBuildUnlessAlreadyCheckedAsync(part, repository.Path, cancellationToken));
		if (!passed)
		{
			_logger.LogWarning("Skipping auto-commit and push for job {JobId} because a check failed in one of its repositories", job.Id);
			return;
		}

		var enableCommitAttribution = await dbContext.AppSettings
			.OrderBy(settings => settings.Id)
			.Select(settings => (bool?)settings.EnableCommitAttribution)
			.FirstOrDefaultAsync(cancellationToken)
			?? true;
		foreach (var (repository, part) in parts)
		{
			await CommitJobWorkAsync(part, repository.Path, enableCommitAttribution, push: false, cancellationToken);
			if (string.IsNullOrEmpty(part.GitCommitHash) && part.GitDiff != null)
			{
				part.ErrorMessage ??= "The changes could not be committed.";
			}
		}

		var committed = parts.Where(entry => !string.IsNullOrEmpty(entry.Part.GitCommitHash)).ToList();
		if (GetEffectiveCommitMode(job) == AutoCommitMode.CommitAndPush)
		{
			foreach (var (repository, part) in committed)
			{
				try
				{
					await PushJobCommitAsync(part, repository.Path, cancellationToken);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					_logger.LogWarning(ex, "Push of {Repository} failed for job {JobId}", repository.Name, job.Id);
					part.ErrorMessage = CombineNotices(part.ErrorMessage, $"Committed, but the push failed: {ex.Message}");
				}
			}
		}

		foreach (var (repository, part) in committed)
		{
			await CreatePullRequestIfConfiguredAsync(part, repository.Path, cancellationToken);
		}
	}

	/// <summary>
	/// The job's own git fields, which lists and older pages read: committed once every repository it
	/// changed is, with the first one's commit and the first pull request standing for them all.
	/// </summary>
	internal static void SumUpRepositories(Job job)
	{
		var changed = job.Repositories!.Where(repository => repository.ChangedFilesCount > 0 || !string.IsNullOrEmpty(repository.GitCommitHash)).ToList();
		job.GitCommitHash = changed.Count > 0 && changed.All(repository => !string.IsNullOrEmpty(repository.GitCommitHash))
			? changed[0].GitCommitHash
			: null;
		if (job.Repositories!.FirstOrDefault(repository => !string.IsNullOrEmpty(repository.PullRequestUrl)) is { } withPullRequest)
		{
			job.PullRequestNumber = withPullRequest.PullRequestNumber;
			job.PullRequestUrl = withPullRequest.PullRequestUrl;
			job.PullRequestCreatedAt ??= DateTime.UtcNow;
		}
	}

	/// <summary>
	/// The prompt section on the job's repositories, with a map of the first few when maps are on, or
	/// null for a job that starts in its only one.
	/// </summary>
	private static string? DescribeRepositories(Job job, string? workingDirectory, bool withMaps)
	{
		if (job.Project is not { } project || !job.StartsOutsideRepositories || workingDirectory == null)
		{
			return null;
		}

		const int maxMaps = 3;
		var maps = new Dictionary<Guid, string>();
		foreach (var repository in withMaps ? job.Repositories!.Take(maxMaps) : [])
		{
			var map = IsFirstRepository(job, repository) ? project.RepoMap : RepoMapGenerator.GenerateRepoMap(repository.Path);
			if (!string.IsNullOrWhiteSpace(map))
			{
				maps[repository.RepositoryId] = map;
			}
		}

		return PromptBuilder.BuildRepositoryRules(project, job.Repositories!, workingDirectory, maps);
	}
}

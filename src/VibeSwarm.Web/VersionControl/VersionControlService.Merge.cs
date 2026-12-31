using VibeSwarm.Shared.VersionControl.Models;
using VibeSwarm.Web.Safety;
namespace VibeSwarm.Shared.VersionControl;

public sealed partial class VersionControlService
{
	/// <summary>
	/// Directory-name prefix of the temporary worktrees merges and deploys run in. They live
	/// outside the checkout and only exist for the length of one merge.
	/// </summary>
	public const string TemporaryMergeWorktreePrefix = "vibeswarm-merge-";

	/// <summary>Short waits before retrying a fetch that lost a ref-lock race with another git process.</summary>
	private static readonly TimeSpan[] MergeFetchLockRetryDelays = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)];

	/// <summary>
	/// Whether <paramref name="path"/> is a temporary worktree a merge or deploy is using, so a job
	/// that ends meanwhile doesn't take it for one its agent left behind.
	/// </summary>
	public static bool IsTemporaryMergeWorktree(string path) =>
		!string.IsNullOrWhiteSpace(path) &&
		Path.GetFileName(Path.TrimEndingDirectorySeparator(path.Trim()))
			.StartsWith(TemporaryMergeWorktreePrefix, StringComparison.Ordinal);

	/// <inheritdoc />
	public async Task<GitOperationResult> CreatePullRequestAsync(
		string workingDirectory,
		string sourceBranch,
		string targetBranch,
		string title,
		string? body = null,
		CancellationToken cancellationToken = default)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(sourceBranch))
			{
				return GitOperationResult.Failed("Source branch cannot be empty.");
			}

			if (string.IsNullOrWhiteSpace(targetBranch))
			{
				return GitOperationResult.Failed("Target branch cannot be empty.");
			}

			if (string.Equals(sourceBranch, targetBranch, StringComparison.Ordinal))
			{
				return GitOperationResult.Failed("Source and target branches must be different.");
			}

			if (string.IsNullOrWhiteSpace(title))
			{
				return GitOperationResult.Failed("Pull request title cannot be empty.");
			}

			var isRepo = await IsGitRepositoryAsync(workingDirectory, cancellationToken);
			if (!isRepo)
			{
				return GitOperationResult.Failed("The specified directory is not a git repository.");
			}

			var ghAvailable = await IsGitHubCliAvailableAsync(cancellationToken);
			if (!ghAvailable)
			{
				return GitOperationResult.Failed("GitHub CLI (gh) is not installed. Please install it from https://cli.github.com/");
			}

			var ghAuthenticated = await IsGitHubCliAuthenticatedAsync(cancellationToken);
			if (!ghAuthenticated)
			{
				return GitOperationResult.Failed("Not authenticated with GitHub CLI. Please run 'gh auth login' to authenticate.");
			}

			var pushResult = await PushAsync(workingDirectory, "origin", sourceBranch, cancellationToken);
			if (!pushResult.Success)
			{
				return GitOperationResult.Failed($"Failed to push source branch before creating pull request: {pushResult.Error}");
			}

			var ghArgs = new System.Text.StringBuilder("pr create");
			ghArgs.Append($" --base \"{EscapeCommandArgument(targetBranch)}\"");
			ghArgs.Append($" --head \"{EscapeCommandArgument(sourceBranch)}\"");
			ghArgs.Append($" --title \"{EscapeCommandArgument(title)}\"");
			ghArgs.Append($" --body \"{EscapeCommandArgument(body ?? string.Empty)}\"");

			var result = await _commandExecutor.ExecuteRawAsync(
				"gh",
				ghArgs.ToString(),
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 120);

			if (!result.Success)
			{
				var error = BuildCommandError(result, "Failed to create pull request.");
				if (error.Contains("already exists", StringComparison.OrdinalIgnoreCase))
				{
					return GitOperationResult.Failed("A pull request already exists for these branches.");
				}

				return GitOperationResult.Failed(error);
			}

			var output = string.Join('\n', new[] { result.Output, result.Error }
				.Where(value => !string.IsNullOrWhiteSpace(value)))
				.Trim();
			var pullRequestUrl = ExtractPullRequestUrl(output);
			var pullRequestNumber = ExtractPullRequestNumber(pullRequestUrl);

			return GitOperationResult.Succeeded(
				output: string.IsNullOrWhiteSpace(output) ? "Pull request created successfully." : output,
				branchName: sourceBranch,
				targetBranch: targetBranch,
				pullRequestUrl: pullRequestUrl,
				pullRequestNumber: pullRequestNumber);
		}
		catch (OperationCanceledException)
		{
			return GitOperationResult.Failed("Create pull request operation was cancelled or timed out.");
		}
		catch (Exception ex)
		{
			return GitOperationResult.Failed($"Unexpected error creating pull request: {ex.Message}");
		}
	}

	/// <inheritdoc />
	public Task<GitOperationResult> PreviewMergeBranchAsync(
		string workingDirectory,
		string sourceBranch,
		string targetBranch,
		string remoteName = "origin",
		CancellationToken cancellationToken = default)
		=> ExecuteMergeBranchAsync(
			workingDirectory,
			sourceBranch,
			targetBranch,
			remoteName,
			progressCallback: null,
			cancellationToken,
			previewOnly: true,
			pushAfterMerge: false);

	/// <inheritdoc />
	public Task<GitOperationResult> MergeBranchAsync(
		string workingDirectory,
		string sourceBranch,
		string targetBranch,
		string remoteName = "origin",
		Action<string>? progressCallback = null,
		CancellationToken cancellationToken = default,
		bool pushAfterMerge = true,
		IReadOnlyList<MergeConflictResolution>? conflictResolutions = null,
		bool preferRemoteSource = false)
		=> ExecuteMergeBranchAsync(
			workingDirectory,
			sourceBranch,
			targetBranch,
			remoteName,
			progressCallback,
			cancellationToken,
			previewOnly: false,
			pushAfterMerge: pushAfterMerge,
			conflictResolutions: conflictResolutions,
			preferRemoteSource: preferRemoteSource);

	private async Task<GitOperationResult> ExecuteMergeBranchAsync(
		string workingDirectory,
		string sourceBranch,
		string targetBranch,
		string remoteName,
		Action<string>? progressCallback,
		CancellationToken cancellationToken,
		bool previewOnly,
		bool pushAfterMerge,
		IReadOnlyList<MergeConflictResolution>? conflictResolutions = null,
		bool preferRemoteSource = false)
	{
		var tempWorktreeName = $"{TemporaryMergeWorktreePrefix}{Guid.NewGuid():N}";
		var tempWorktreePath = CheckoutSafety.GetWorkPath(workingDirectory, tempWorktreeName, Path.Combine(Path.GetTempPath(), tempWorktreeName));
		var worktreeAdded = false;
		GitOperationResult? operationResult = null;
		string? cleanupFailureMessage = null;

		try
		{
			var validationError = await ValidateMergeRequestAsync(
				workingDirectory,
				sourceBranch,
				targetBranch,
				remoteName,
				cancellationToken);

			if (validationError != null)
			{
				return validationError;
			}

			progressCallback?.Invoke($"Fetching latest from {remoteName}...");
			var fetchResult = await FetchForMergeAsync(workingDirectory, remoteName, cancellationToken);
			if (!fetchResult.Success)
			{
				return GitOperationResult.Failed(fetchResult.Error ?? "Failed to fetch remote branches.");
			}

			var sourceRef = await ResolveMergeSourceRefAsync(workingDirectory, sourceBranch, remoteName, preferRemoteSource, cancellationToken);
			if (sourceRef == null)
			{
				return GitOperationResult.Failed($"Source branch '{sourceBranch}' was not found locally or on remote '{remoteName}'.");
			}

			var targetRef = await ResolveMergeTargetRefAsync(workingDirectory, targetBranch, remoteName, cancellationToken);
			if (targetRef == null)
			{
				return GitOperationResult.Failed($"Target branch '{targetBranch}' was not found locally or on remote '{remoteName}'.");
			}

			var alreadyUpToDate = await IsBranchAlreadyMergedAsync(workingDirectory, sourceRef, targetRef.Reference, cancellationToken);
			if (alreadyUpToDate)
			{
				return GitOperationResult.Succeeded(
					output: $"Already up to date — '{sourceBranch}' has no unmerged changes for '{targetBranch}'.",
					branchName: sourceBranch,
					targetBranch: targetBranch,
					remoteName: remoteName,
					changedFilesCount: 0);
			}

			progressCallback?.Invoke(previewOnly
				? $"Preparing merge preview for {targetBranch}..."
				: $"Preparing temporary merge worktree for {targetBranch}...");

			// A job may have the target branch checked out. Moving that branch would shift the
			// ground under its work, so merge on a detached HEAD and push that to the remote
			// branch instead; the job catches up with origin when it pushes.
			var detached = previewOnly || (pushAfterMerge &&
				await IsBranchCheckedOutAsync(workingDirectory, targetRef.LocalBranchName, cancellationToken));
			var worktreeAddArguments = BuildTemporaryWorktreeAddArguments(tempWorktreePath, targetRef, detached);
			var addWorktreeResult = await _commandExecutor.ExecuteAsync(
				worktreeAddArguments,
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 120);

			if (!addWorktreeResult.Success)
			{
				return GitOperationResult.Failed(BuildCommandError(addWorktreeResult, "Failed to create temporary merge worktree."));
			}

			worktreeAdded = true;

			progressCallback?.Invoke(previewOnly
				? $"Checking whether {sourceBranch} can merge into {targetBranch}..."
				: $"Merging {sourceBranch} into {targetBranch}...");

			// git names a remote source "remote-tracking branch 'origin/x'", and a detached target
			// "HEAD"; say which branch went where instead.
			var messageArgument = string.Equals(sourceRef, sourceBranch, StringComparison.Ordinal) && !detached
				? "--no-edit"
				: $"-m \"{EscapeCommandArgument($"Merge branch '{sourceBranch}' into {targetBranch}")}\"";
			var mergeArguments = previewOnly
				? $"merge --no-commit --no-ff \"{EscapeCommandArgument(sourceRef)}\""
				: $"merge --no-ff {messageArgument} \"{EscapeCommandArgument(sourceRef)}\"";
			var mergeResult = await _commandExecutor.ExecuteAsync(
				mergeArguments,
				tempWorktreePath,
				cancellationToken,
				timeoutSeconds: 120);

			if (!mergeResult.Success)
			{
				var mergeError = BuildCommandError(mergeResult, "Merge failed.");
				var conflictMessage = previewOnly
					? $"Merging '{sourceBranch}' into '{targetBranch}' would create conflicts. No repository changes were applied."
					: $"Merging '{sourceBranch}' into '{targetBranch}' would create conflicts. No repository changes were applied.";

				operationResult = IsMergeConflictError(mergeError)
					? await BuildMergeConflictResultAsync(
						tempWorktreePath,
						conflictMessage,
						previewOnly,
						pushAfterMerge,
						targetBranch,
						sourceBranch,
						remoteName,
						progressCallback,
						cancellationToken,
						conflictResolutions)
					: GitOperationResult.Failed(mergeError);
			}
			else if (previewOnly)
			{
				operationResult = GitOperationResult.Succeeded(
					output: $"'{sourceBranch}' can be merged into '{targetBranch}' without conflicts.",
					branchName: sourceBranch,
					targetBranch: targetBranch,
					remoteName: remoteName);
			}
			else
			{
				var commitHash = await GetCurrentCommitHashAsync(tempWorktreePath, cancellationToken);
				if (pushAfterMerge)
				{
					progressCallback?.Invoke($"Pushing {targetBranch} to {remoteName}...");
					var pushResult = await PushAsync(tempWorktreePath, remoteName, BuildMergePushRefSpec(targetBranch), cancellationToken);
					if (!pushResult.Success)
					{
						operationResult = GitOperationResult.Failed(
							$"Merge succeeded locally, but pushing '{targetBranch}' failed: {pushResult.Error}",
							commitHash: commitHash);
					}
					else
					{
						operationResult = GitOperationResult.Succeeded(
							output: $"Merged '{sourceBranch}' into '{targetBranch}' and pushed to {remoteName}.",
							commitHash: commitHash,
							branchName: targetBranch,
							remoteName: remoteName,
							targetBranch: targetBranch);
					}
				}
				else
				{
					operationResult = GitOperationResult.Succeeded(
						output: $"Merged '{sourceBranch}' into '{targetBranch}' locally. Push when you are ready.",
						commitHash: commitHash,
						branchName: targetBranch,
						remoteName: remoteName,
						targetBranch: targetBranch);
				}
			}
		}
		catch (OperationCanceledException)
		{
			operationResult = GitOperationResult.Failed("Merge operation was cancelled or timed out.");
		}
		catch (Exception ex)
		{
			operationResult = GitOperationResult.Failed($"Unexpected error merging branches: {ex.Message}");
		}
		finally
		{
			cleanupFailureMessage = await RemoveTemporaryWorktreeAsync(
				workingDirectory,
				tempWorktreePath,
				worktreeAdded,
				cancellationToken);
		}

		if (!string.IsNullOrWhiteSpace(cleanupFailureMessage))
		{
			return GitOperationResult.Failed(cleanupFailureMessage);
		}

		return operationResult ?? GitOperationResult.Failed("Merge operation did not produce a result.");
	}

	/// <summary>
	/// Fetches before a merge. A job working in the same repository fetches and pushes too, and
	/// two git processes updating one remote-tracking ref make one of them fail on the ref's lock,
	/// so that failure is retried instead of failing the merge or deploy.
	/// </summary>
	private async Task<GitOperationResult> FetchForMergeAsync(string workingDirectory, string remoteName, CancellationToken cancellationToken)
	{
		for (var attempt = 0; ; attempt++)
		{
			var fetchResult = await FetchAsync(workingDirectory, remoteName, prune: true, cancellationToken);
			if (fetchResult.Success || attempt >= MergeFetchLockRetryDelays.Length || !IsRefLockContention(fetchResult.Error))
			{
				return fetchResult;
			}

			_logger.LogInformation("Fetch before a merge in {WorkingDirectory} lost a ref-lock race; retrying", workingDirectory);
			await Task.Delay(MergeFetchLockRetryDelays[attempt], cancellationToken);
		}
	}

	internal static bool IsRefLockContention(string? error) =>
		!string.IsNullOrEmpty(error) &&
		(error.Contains("cannot lock ref", StringComparison.OrdinalIgnoreCase)
			|| error.Contains("unable to update local ref", StringComparison.OrdinalIgnoreCase)
			|| (error.Contains("Unable to create", StringComparison.Ordinal) && error.Contains(".lock", StringComparison.Ordinal)));

	private async Task<string?> ResolveMergeSourceRefAsync(
		string workingDirectory,
		string sourceBranch,
		string remoteName,
		bool preferRemote,
		CancellationToken cancellationToken)
	{
		if (preferRemote)
		{
			var preferredRemoteRef = await _commandExecutor.ExecuteAsync(
				$"rev-parse --verify refs/remotes/{remoteName}/{sourceBranch}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 10);
			if (preferredRemoteRef.Success)
			{
				return $"{remoteName}/{sourceBranch}";
			}
		}

		var localRef = await _commandExecutor.ExecuteAsync(
			$"rev-parse --verify refs/heads/{sourceBranch}",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 10);
		if (localRef.Success)
		{
			return sourceBranch;
		}

		var remoteRef = await _commandExecutor.ExecuteAsync(
			$"rev-parse --verify refs/remotes/{remoteName}/{sourceBranch}",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 10);
		return remoteRef.Success ? $"{remoteName}/{sourceBranch}" : null;
	}

	private async Task<MergeTargetResolution?> ResolveMergeTargetRefAsync(
		string workingDirectory,
		string targetBranch,
		string remoteName,
		CancellationToken cancellationToken)
	{
		var remoteRef = await _commandExecutor.ExecuteAsync(
			$"rev-parse --verify refs/remotes/{remoteName}/{targetBranch}",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 10);
		if (remoteRef.Success)
		{
			return new MergeTargetResolution($"{remoteName}/{targetBranch}", targetBranch, true);
		}

		var localRef = await _commandExecutor.ExecuteAsync(
			$"rev-parse --verify refs/heads/{targetBranch}",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 10);
		if (localRef.Success)
		{
			return new MergeTargetResolution(targetBranch, targetBranch, false);
		}

		return null;
	}

	private async Task<GitOperationResult?> ValidateMergeRequestAsync(
		string workingDirectory,
		string sourceBranch,
		string targetBranch,
		string remoteName,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(sourceBranch))
		{
			return GitOperationResult.Failed("Source branch cannot be empty.");
		}

		if (string.IsNullOrWhiteSpace(targetBranch))
		{
			return GitOperationResult.Failed("Target branch cannot be empty.");
		}

		if (string.Equals(sourceBranch, targetBranch, StringComparison.Ordinal))
		{
			return GitOperationResult.Failed("Source and target branches must be different.");
		}

		if (string.IsNullOrWhiteSpace(remoteName))
		{
			return GitOperationResult.Failed("Remote name cannot be empty.");
		}

		var isRepo = await IsGitRepositoryAsync(workingDirectory, cancellationToken);
		if (!isRepo)
		{
			return GitOperationResult.Failed("The specified directory is not a git repository.");
		}

		return null;
	}

	/// <summary>
	/// The temporary worktree's HEAD, pushed to the target branch: the merge commit, whether the
	/// worktree has the target branch checked out or is detached.
	/// </summary>
	private static string BuildMergePushRefSpec(string targetBranch) =>
		$"\"HEAD:refs/heads/{EscapeCommandArgument(targetBranch)}\"";

	private async Task<bool> IsBranchCheckedOutAsync(string workingDirectory, string branch, CancellationToken cancellationToken)
	{
		var result = await _commandExecutor.ExecuteAsync(
			"worktree list --porcelain",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 10);
		var checkedOutLine = $"branch refs/heads/{branch}";
		return result.Success && result.Output
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Contains(checkedOutLine, StringComparer.Ordinal);
	}

	private string BuildTemporaryWorktreeAddArguments(
		string tempWorktreePath,
		MergeTargetResolution targetRef,
		bool detached)
	{
		var escapedPath = EscapeCommandArgument(tempWorktreePath);
		var escapedTargetBranch = EscapeCommandArgument(targetRef.LocalBranchName);
		var escapedTargetRef = EscapeCommandArgument(targetRef.Reference);

		if (detached)
		{
			return $"worktree add --force --detach \"{escapedPath}\" \"{escapedTargetRef}\"";
		}

		return targetRef.CreateOrResetLocalBranch
			? $"worktree add --force -B \"{escapedTargetBranch}\" \"{escapedPath}\" \"{escapedTargetRef}\""
			: $"worktree add --force \"{escapedPath}\" \"{escapedTargetRef}\"";
	}

	private async Task<string?> RemoveTemporaryWorktreeAsync(
		string workingDirectory,
		string tempWorktreePath,
		bool worktreeAdded,
		CancellationToken cancellationToken)
	{
		try
		{
			if (worktreeAdded)
			{
				var removeResult = await _commandExecutor.ExecuteAsync(
					$"worktree remove --force \"{EscapeCommandArgument(tempWorktreePath)}\"",
					workingDirectory,
					cancellationToken,
					timeoutSeconds: 60);

				if (!removeResult.Success)
				{
					var error = BuildCommandError(removeResult, "Failed to remove temporary merge worktree.");
					_logger.LogWarning("Temporary merge worktree cleanup failed for {Worktree}: {Error}", tempWorktreePath, error);
					return $"Merge cleanup failed for temporary worktree '{tempWorktreePath}': {error}";
				}

				await _commandExecutor.ExecuteAsync(
					"worktree prune",
					workingDirectory,
					cancellationToken,
					timeoutSeconds: 30);
			}
			else if (Directory.Exists(tempWorktreePath))
			{
				Directory.Delete(tempWorktreePath, recursive: true);
			}
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to clean up temporary merge worktree {Worktree}", tempWorktreePath);
			return $"Merge cleanup failed for temporary worktree '{tempWorktreePath}': {ex.Message}";
		}

		return null;
	}

	private async Task<bool> IsBranchAlreadyMergedAsync(
		string workingDirectory,
		string sourceRef,
		string targetRef,
		CancellationToken cancellationToken)
	{
		var result = await _commandExecutor.ExecuteAsync(
			$"merge-base --is-ancestor \"{EscapeCommandArgument(sourceRef)}\" \"{EscapeCommandArgument(targetRef)}\"",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 10);
		return result.Success;
	}

	private static bool IsMergeConflictError(string error)
		=> error.Contains("CONFLICT", StringComparison.OrdinalIgnoreCase)
			|| error.Contains("Automatic merge failed", StringComparison.OrdinalIgnoreCase);

	private async Task<GitOperationResult> BuildMergeConflictResultAsync(
		string tempWorktreePath,
		string conflictMessage,
		bool previewOnly,
		bool pushAfterMerge,
		string targetBranch,
		string sourceBranch,
		string remoteName,
		Action<string>? progressCallback,
		CancellationToken cancellationToken,
		IReadOnlyList<MergeConflictResolution>? conflictResolutions)
	{
		var conflictFiles = await GetMergeConflictFilesAsync(tempWorktreePath, cancellationToken);
		if (previewOnly || conflictResolutions == null || conflictResolutions.Count == 0)
		{
			return GitOperationResult.Failed(conflictMessage, mergeConflictFiles: conflictFiles);
		}

		return await CompleteMergeConflictResolutionAsync(
			tempWorktreePath,
			conflictFiles,
			conflictResolutions,
			sourceBranch,
			targetBranch,
			remoteName,
			pushAfterMerge,
			progressCallback,
			cancellationToken);
	}

	private async Task<GitOperationResult> CompleteMergeConflictResolutionAsync(
		string tempWorktreePath,
		IReadOnlyList<MergeConflictFile> conflictFiles,
		IReadOnlyList<MergeConflictResolution> conflictResolutions,
		string sourceBranch,
		string targetBranch,
		string remoteName,
		bool pushAfterMerge,
		Action<string>? progressCallback,
		CancellationToken cancellationToken)
	{
		var resolutionLookup = conflictResolutions
			.Where(resolution => !string.IsNullOrWhiteSpace(resolution.FileName))
			.GroupBy(resolution => resolution.FileName, StringComparer.Ordinal)
			.ToDictionary(group => group.Key, group => group.Last().ResolvedContent ?? string.Empty, StringComparer.Ordinal);

		var unresolvedFiles = conflictFiles
			.Where(conflict => !resolutionLookup.ContainsKey(conflict.FileName))
			.ToList();
		if (unresolvedFiles.Count > 0)
		{
			return GitOperationResult.Failed(
				"Provide resolved content for every conflicted file before merging.",
				mergeConflictFiles: conflictFiles);
		}

		progressCallback?.Invoke("Applying conflict resolutions...");
		var repositoryRoot = Path.GetFullPath(tempWorktreePath);
		foreach (var conflictFile in conflictFiles)
		{
			var resolvedContent = resolutionLookup[conflictFile.FileName];
			if (ContainsConflictMarkers(resolvedContent))
			{
				return GitOperationResult.Failed(
					"Remove all conflict markers before completing the merge.",
					mergeConflictFiles: conflictFiles);
			}

			var fullPath = GetPathWithinRoot(repositoryRoot, conflictFile.FileName);
			if (fullPath == null)
			{
				return GitOperationResult.Failed($"Conflicted file '{conflictFile.FileName}' is outside the repository root.");
			}

			var directoryPath = Path.GetDirectoryName(fullPath);
			if (!string.IsNullOrWhiteSpace(directoryPath))
			{
				Directory.CreateDirectory(directoryPath);
			}

			await File.WriteAllTextAsync(fullPath, resolvedContent, new System.Text.UTF8Encoding(false), cancellationToken);
		}

		var stageResult = await _commandExecutor.ExecuteAsync(
			"add -A",
			tempWorktreePath,
			cancellationToken,
			timeoutSeconds: 60);
		if (!stageResult.Success)
		{
			return GitOperationResult.Failed(
				BuildCommandError(stageResult, "Failed to stage resolved merge files."),
				mergeConflictFiles: await GetMergeConflictFilesAsync(tempWorktreePath, cancellationToken));
		}

		var remainingConflictFiles = await GetMergeConflictFilesAsync(tempWorktreePath, cancellationToken);
		if (remainingConflictFiles.Count > 0)
		{
			return GitOperationResult.Failed(
				"Some merge conflicts remain unresolved. Review each file and remove all conflict markers before merging.",
				mergeConflictFiles: remainingConflictFiles);
		}

		progressCallback?.Invoke("Creating merge commit from resolved conflicts...");
		var commitResult = await _commandExecutor.ExecuteAsync(
			"commit --no-edit",
			tempWorktreePath,
			cancellationToken,
			timeoutSeconds: 120);
		if (!commitResult.Success)
		{
			return GitOperationResult.Failed(
				BuildCommandError(commitResult, "Failed to create the merge commit."),
				mergeConflictFiles: await GetMergeConflictFilesAsync(tempWorktreePath, cancellationToken));
		}

		var commitHash = await GetCurrentCommitHashAsync(tempWorktreePath, cancellationToken);
		if (pushAfterMerge)
		{
			progressCallback?.Invoke($"Pushing {targetBranch} to {remoteName}...");
			var pushResult = await PushAsync(tempWorktreePath, remoteName, BuildMergePushRefSpec(targetBranch), cancellationToken);
			if (!pushResult.Success)
			{
				return GitOperationResult.Failed(
					$"Resolved merge conflicts locally, but pushing '{targetBranch}' failed: {pushResult.Error}",
					commitHash: commitHash);
			}

			return GitOperationResult.Succeeded(
				output: $"Resolved conflicts and merged '{sourceBranch}' into '{targetBranch}', then pushed to {remoteName}.",
				commitHash: commitHash,
				branchName: targetBranch,
				remoteName: remoteName,
				targetBranch: targetBranch);
		}

		return GitOperationResult.Succeeded(
			output: $"Resolved conflicts and merged '{sourceBranch}' into '{targetBranch}' locally. Push when you are ready.",
			commitHash: commitHash,
			branchName: targetBranch,
			remoteName: remoteName,
			targetBranch: targetBranch);
	}

	private async Task<List<MergeConflictFile>> GetMergeConflictFilesAsync(string tempWorktreePath, CancellationToken cancellationToken)
	{
		var conflictListResult = await _commandExecutor.ExecuteAsync(
			"diff --name-only --diff-filter=U",
			tempWorktreePath,
			cancellationToken,
			timeoutSeconds: 30);
		if (!conflictListResult.Success || string.IsNullOrWhiteSpace(conflictListResult.Output))
		{
			return [];
		}

		var repositoryRoot = Path.GetFullPath(tempWorktreePath);
		var conflictFiles = new List<MergeConflictFile>();
		foreach (var fileName in conflictListResult.Output
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Distinct(StringComparer.Ordinal))
		{
			var fullPath = GetPathWithinRoot(repositoryRoot, fileName);
			if (fullPath == null || !File.Exists(fullPath))
			{
				continue;
			}

			var content = await File.ReadAllTextAsync(fullPath, cancellationToken);
			conflictFiles.Add(new MergeConflictFile
			{
				FileName = fileName,
				Content = content,
				DiffContent = BuildConflictDiff(fileName, content)
			});
		}

		return conflictFiles;
	}

	private static string BuildConflictDiff(string fileName, string content)
	{
		var lines = content.ReplaceLineEndings("\n").Split('\n');
		var builder = new System.Text.StringBuilder();
		builder.AppendLine($"diff --git a/{fileName} b/{fileName}");
		builder.AppendLine($"--- a/{fileName}");
		builder.AppendLine($"+++ b/{fileName}");
		builder.AppendLine($"@@ -1,{Math.Max(lines.Length, 1)} +1,{Math.Max(lines.Length, 1)} @@");

		foreach (var line in lines)
		{
			builder.Append(' ');
			builder.AppendLine(line);
		}

		return builder.ToString().TrimEnd();
	}

	private static bool ContainsConflictMarkers(string content)
		=> content.Contains("<<<<<<<", StringComparison.Ordinal)
			|| content.Contains("=======", StringComparison.Ordinal)
			|| content.Contains(">>>>>>>", StringComparison.Ordinal);

	private static string? GetPathWithinRoot(string rootPath, string relativePath)
	{
		var normalizedRoot = Path.GetFullPath(rootPath)
			.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		var fullPath = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath));
		var rootWithSeparator = normalizedRoot + Path.DirectorySeparatorChar;

		if (!fullPath.StartsWith(rootWithSeparator, StringComparison.Ordinal) &&
			!string.Equals(fullPath, normalizedRoot, StringComparison.Ordinal))
		{
			return null;
		}

		return fullPath;
	}
}

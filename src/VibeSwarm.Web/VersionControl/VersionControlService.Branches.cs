using VibeSwarm.Shared.VersionControl.Models;
using VibeSwarm.Shared;

namespace VibeSwarm.Shared.VersionControl;

public sealed partial class VersionControlService
{
	/// <inheritdoc />
	public async Task<IReadOnlyList<GitBranchInfo>> GetBranchesAsync(string workingDirectory, bool includeRemote = true, CancellationToken cancellationToken = default)
	{
		var branches = new List<GitBranchInfo>();

		try
		{
			var currentBranch = await GetCurrentBranchAsync(workingDirectory, cancellationToken);

			// Get all branches with commit info
			var args = includeRemote ? "branch -a --format=%(refname:short)|%(objectname:short)|%(refname)" : "branch --format=%(refname:short)|%(objectname:short)|%(refname)";
			var result = await _commandExecutor.ExecuteAsync(
				args,
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 30);

			if (result.Success && !string.IsNullOrWhiteSpace(result.Output))
			{
				var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
				var seenBranches = new HashSet<string>();

				foreach (var line in lines)
				{
					var parts = line.Split('|');
					if (parts.Length < 2) continue;

					var name = parts[0].Trim();
					var commitHash = parts[1].Trim();
					var fullRef = parts.Length > 2 ? parts[2].Trim() : "";

					// Skip HEAD pointer (refs/remotes/origin/HEAD lists as plain "origin")
					if (name.Contains("HEAD") || fullRef.EndsWith("/HEAD", StringComparison.Ordinal)) continue;

					// The full ref tells them apart: a local branch can have a slash too (release/1.0).
					var isRemote = fullRef.Length > 0 ? fullRef.StartsWith("refs/remotes/", StringComparison.Ordinal) : name.Contains('/');
					string shortName;
					string? remoteName = null;

					if (isRemote && name.Contains('/'))
					{
						// Extract remote name and short branch name from "origin/main"
						var slashIndex = name.IndexOf('/');
						remoteName = name[..slashIndex];
						shortName = name[(slashIndex + 1)..];
					}
					else
					{
						shortName = name;
					}

					// Skip duplicates (prefer local over remote)
					var key = isRemote ? $"remote:{name}" : $"local:{name}";
					if (!seenBranches.Add(key)) continue;

					branches.Add(new GitBranchInfo
					{
						Name = name,
						ShortName = shortName,
						IsRemote = isRemote,
						IsCurrent = !isRemote && name == currentBranch,
						RemoteName = remoteName,
						CommitHash = commitHash
					});
				}
			}
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to get branches for {Directory}", workingDirectory);
		}

		// Sort: current branch first, then local branches, then remote branches
		return branches
			.OrderByDescending(b => b.IsCurrent)
			.ThenBy(b => b.IsRemote)
			.ThenBy(b => b.Name)
			.ToList();
	}

	/// <inheritdoc />
	public async Task<GitOperationResult> CreateBranchAsync(
		string workingDirectory,
		string branchName,
		bool switchToBranch = true,
		CancellationToken cancellationToken = default)
	{
		try
		{
			// Validate inputs
			if (string.IsNullOrWhiteSpace(workingDirectory))
			{
				return GitOperationResult.Failed("Working directory cannot be empty.");
			}

			if (string.IsNullOrWhiteSpace(branchName))
			{
				return GitOperationResult.Failed("Branch name cannot be empty.");
			}

			// Validate branch name format (basic check)
			if (branchName.Contains(" ") || branchName.Contains("..") || branchName.StartsWith("-"))
			{
				return GitOperationResult.Failed("Invalid branch name. Branch names cannot contain spaces, '..' sequences, or start with '-'.");
			}

			var gitAvailable = await IsGitAvailableAsync(cancellationToken);
			if (!gitAvailable)
			{
				return GitOperationResult.Failed("Git is not available on this system.");
			}

			var isRepo = await IsGitRepositoryAsync(workingDirectory, cancellationToken);
			if (!isRepo)
			{
				return GitOperationResult.Failed("The specified directory is not a git repository.");
			}

			// Check if branch already exists
			var branchCheckResult = await _commandExecutor.ExecuteAsync(
				$"rev-parse --verify refs/heads/{branchName}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 10);

			if (branchCheckResult.Success)
			{
				return GitOperationResult.Failed($"Branch '{branchName}' already exists.");
			}

			// Create the branch (optionally switching to it)
			var command = switchToBranch
				? $"checkout -b {branchName}"
				: $"branch {branchName}";

			var createResult = await _commandExecutor.ExecuteAsync(
				command,
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 30);

			if (!createResult.Success)
			{
				var errorMessage = !string.IsNullOrWhiteSpace(createResult.Error)
					? createResult.Error.Trim()
					: "Failed to create branch.";

				return GitOperationResult.Failed($"Failed to create branch: {errorMessage}");
			}

			var commitHash = await GetCurrentCommitHashAsync(workingDirectory, cancellationToken);

			return GitOperationResult.Succeeded(
				output: switchToBranch
					? $"Created and switched to new branch '{branchName}'"
					: $"Created new branch '{branchName}'",
				branchName: branchName,
				commitHash: commitHash);
		}
		catch (OperationCanceledException)
		{
			return GitOperationResult.Failed("Create branch operation was cancelled.");
		}
		catch (Exception ex)
		{
			return GitOperationResult.Failed($"Unexpected error creating branch: {ex.Message}");
		}
	}

	/// <inheritdoc />
	public async Task<GitOperationResult> HardCheckoutBranchAsync(
		string workingDirectory,
		string branchName,
		string remoteName = "origin",
		Action<string>? progressCallback = null,
		CancellationToken cancellationToken = default)
	{
		try
		{
			progressCallback?.Invoke($"Fetching latest from {remoteName}...");

			// First fetch to ensure we have latest refs
			var fetchResult = await FetchAsync(workingDirectory, remoteName, prune: true, cancellationToken);
			if (!fetchResult.Success)
			{
				return GitOperationResult.Failed($"Failed to fetch: {fetchResult.Error}");
			}

			progressCallback?.Invoke("Discarding local changes...");

			var preserveResult = await PreserveChangesAsync(
				workingDirectory,
				$"{AppConstants.AppName} auto-preserve before checkout to {branchName}",
				cancellationToken);

			if (!preserveResult.Success)
			{
				return GitOperationResult.Failed($"Failed to preserve local changes before checkout: {preserveResult.Error}");
			}

			// Clean untracked files and directories
			var cleanResult = await _commandExecutor.ExecuteAsync(
				"clean -fd",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 30);

			// Reset any staged/modified files
			var resetResult = await _commandExecutor.ExecuteAsync(
				"reset --hard HEAD",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 30);

			progressCallback?.Invoke($"Checking out {branchName}...");

			var localCommits = LocalCommitsOutcome.None;

			// Check if the branch exists locally
			var localBranchCheck = await _commandExecutor.ExecuteAsync(
				$"rev-parse --verify refs/heads/{branchName}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 10);

			if (localBranchCheck.Success)
			{
				// Branch exists locally, checkout and reset to remote
				var checkoutResult = await _commandExecutor.ExecuteAsync(
					$"checkout {branchName}",
					workingDirectory,
					cancellationToken,
					timeoutSeconds: 30);

				if (!checkoutResult.Success)
				{
					return GitOperationResult.Failed($"Failed to checkout branch: {checkoutResult.Error}");
				}

				progressCallback?.Invoke($"Resetting to {remoteName}/{branchName}...");

				// Check if remote tracking branch exists
				var remoteRefCheck = await _commandExecutor.ExecuteAsync(
					$"rev-parse --verify refs/remotes/{remoteName}/{branchName}",
					workingDirectory,
					cancellationToken,
					timeoutSeconds: 10);

				if (remoteRefCheck.Success)
				{
					localCommits = await ResetKeepingLocalCommitsAsync(workingDirectory, branchName, $"{remoteName}/{branchName}", cancellationToken);
					if (localCommits.Error != null)
					{
						return GitOperationResult.Failed($"Failed to reset to remote: {localCommits.Error}");
					}
				}
			}
			else
			{
				// Branch doesn't exist locally, create from remote
				var remoteRefCheck = await _commandExecutor.ExecuteAsync(
					$"rev-parse --verify refs/remotes/{remoteName}/{branchName}",
					workingDirectory,
					cancellationToken,
					timeoutSeconds: 10);

				if (!remoteRefCheck.Success)
				{
					return GitOperationResult.Failed($"Branch '{branchName}' not found locally or on remote '{remoteName}'.");
				}

				var checkoutResult = await _commandExecutor.ExecuteAsync(
					$"checkout -b {branchName} {remoteName}/{branchName}",
					workingDirectory,
					cancellationToken,
					timeoutSeconds: 30);

				if (!checkoutResult.Success)
				{
					return GitOperationResult.Failed($"Failed to create and checkout branch: {checkoutResult.Error}");
				}
			}

			var commitHash = await GetCurrentCommitHashAsync(workingDirectory, cancellationToken);
			var output = $"Successfully checked out and reset {branchName} to {remoteName}/{branchName}";
			if (preserveResult.ChangedFilesCount > 0)
			{
				output += BuildPreserveSummary(preserveResult);
			}
			output += localCommits.Describe(remoteName);

			return GitOperationResult.Succeeded(
				output: output,
				branchName: branchName,
				remoteName: remoteName,
				commitHash: commitHash,
				savedReference: preserveResult.SavedReference,
				changedFilesCount: preserveResult.ChangedFilesCount,
				keptLocalCommits: localCommits.Kept,
				recoveryBranch: localCommits.RecoveryBranch);
		}
		catch (OperationCanceledException)
		{
			return GitOperationResult.Failed("Checkout operation was cancelled or timed out");
		}
		catch (Exception ex)
		{
			return GitOperationResult.Failed($"Unexpected error: {ex.Message}");
		}
	}

	/// <inheritdoc />
	public async Task<GitOperationResult> SyncWithOriginAsync(
		string workingDirectory,
		string remoteName = "origin",
		Action<string>? progressCallback = null,
		CancellationToken cancellationToken = default)
	{
		try
		{
			var currentBranch = await GetCurrentBranchAsync(workingDirectory, cancellationToken);
			if (string.IsNullOrEmpty(currentBranch))
			{
				return GitOperationResult.Failed("Could not determine current branch.");
			}

			progressCallback?.Invoke($"Fetching latest from {remoteName}...");

			// Fetch latest
			var fetchResult = await FetchAsync(workingDirectory, remoteName, prune: true, cancellationToken);
			if (!fetchResult.Success)
			{
				return GitOperationResult.Failed($"Failed to fetch: {fetchResult.Error}");
			}

			// Check if remote tracking branch exists
			var remoteRefCheck = await _commandExecutor.ExecuteAsync(
				$"rev-parse --verify refs/remotes/{remoteName}/{currentBranch}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 10);

			if (!remoteRefCheck.Success)
			{
				if (string.IsNullOrEmpty(await GetCurrentCommitHashAsync(workingDirectory, cancellationToken)))
				{
					return GitOperationResult.Failed($"'{currentBranch}' has no commits yet, and {remoteName} has no '{currentBranch}' branch to sync from. Push a first commit to {remoteName}, then sync again.");
				}

				return GitOperationResult.Failed($"Remote tracking branch '{remoteName}/{currentBranch}' not found. The branch may not exist on the remote.");
			}

			progressCallback?.Invoke("Discarding local changes...");

			var preserveResult = await PreserveChangesAsync(
				workingDirectory,
				$"{AppConstants.AppName} auto-preserve before sync to {remoteName}/{currentBranch}",
				cancellationToken);

			if (!preserveResult.Success)
			{
				return GitOperationResult.Failed($"Failed to preserve local changes before sync: {preserveResult.Error}");
			}

			// Clean untracked files and directories
			await _commandExecutor.ExecuteAsync(
				"clean -fd",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 30);

			progressCallback?.Invoke($"Resetting to {remoteName}/{currentBranch}...");

			var localCommits = await ResetKeepingLocalCommitsAsync(workingDirectory, currentBranch, $"{remoteName}/{currentBranch}", cancellationToken);
			if (localCommits.Error != null)
			{
				return GitOperationResult.Failed($"Failed to reset: {localCommits.Error}");
			}

			var commitHash = await GetCurrentCommitHashAsync(workingDirectory, cancellationToken);
			var output = $"Successfully synced {currentBranch} with {remoteName}/{currentBranch}";
			if (preserveResult.ChangedFilesCount > 0)
			{
				output += BuildPreserveSummary(preserveResult);
			}
			output += localCommits.Describe(remoteName);

			return GitOperationResult.Succeeded(
				output: output,
				branchName: currentBranch,
				remoteName: remoteName,
				commitHash: commitHash,
				savedReference: preserveResult.SavedReference,
				changedFilesCount: preserveResult.ChangedFilesCount,
				keptLocalCommits: localCommits.Kept,
				recoveryBranch: localCommits.RecoveryBranch);
		}
		catch (OperationCanceledException)
		{
			return GitOperationResult.Failed("Sync operation was cancelled or timed out");
		}
		catch (Exception ex)
		{
			return GitOperationResult.Failed($"Unexpected error: {ex.Message}");
		}
	}

	/// <inheritdoc />
	public async Task<GitOperationResult> SwitchBranchAsync(
		string workingDirectory,
		string reference,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(reference) || reference.StartsWith('-'))
		{
			return GitOperationResult.Failed("Invalid branch name.");
		}

		try
		{
			var result = await _commandExecutor.ExecuteAsync(
				$"checkout {reference}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 30);

			return result.Success
				? GitOperationResult.Succeeded(
					output: $"Switched to {reference}",
					branchName: reference,
					commitHash: await GetCurrentCommitHashAsync(workingDirectory, cancellationToken))
				: GitOperationResult.Failed(BuildCommandError(result, $"Failed to switch to {reference}."));
		}
		catch (OperationCanceledException)
		{
			return GitOperationResult.Failed("Switch branch operation was cancelled.");
		}
		catch (Exception ex)
		{
			return GitOperationResult.Failed($"Unexpected error switching branch: {ex.Message}");
		}
	}

	/// <summary>
	/// Resets the checked-out branch to <paramref name="remoteRef"/> without dropping commits that
	/// were never pushed. Those are replayed on top of the remote; when that conflicts, they are kept
	/// on a recovery branch before the reset. Expects a clean working tree.
	/// </summary>
	private async Task<LocalCommitsOutcome> ResetKeepingLocalCommitsAsync(
		string workingDirectory,
		string branchName,
		string remoteRef,
		CancellationToken cancellationToken)
	{
		var aheadResult = await _commandExecutor.ExecuteAsync(
			$"rev-list --count {remoteRef}..HEAD",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 30);
		var ahead = aheadResult.Success && int.TryParse(aheadResult.Output.Trim(), out var count) ? count : 0;
		string? recoveryBranch = null;

		if (ahead > 0)
		{
			var rebaseResult = await _commandExecutor.ExecuteAsync(
				$"rebase {remoteRef}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 120);
			if (rebaseResult.Success)
			{
				return new LocalCommitsOutcome(ahead, null, null);
			}

			await _commandExecutor.ExecuteAsync("rebase --abort", workingDirectory, cancellationToken, timeoutSeconds: 30);

			recoveryBranch = $"vibeswarm/recovery/{SanitizeRecoverySegment(branchName)}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-unpushed";
			var saveResult = await _commandExecutor.ExecuteAsync(
				$"branch {recoveryBranch} HEAD",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 10);
			if (!saveResult.Success)
			{
				// Never reset away commits that could not be saved anywhere else.
				return new LocalCommitsOutcome(0, null, BuildCommandError(saveResult, $"Could not save {ahead} unpushed commit(s) before resetting."));
			}

			_logger.LogWarning(
				"Unpushed commits on {Branch} conflict with {RemoteRef}; kept them on {RecoveryBranch}",
				branchName,
				remoteRef,
				recoveryBranch);
		}

		var resetResult = await _commandExecutor.ExecuteAsync(
			$"reset --hard {remoteRef}",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 30);

		return resetResult.Success
			? new LocalCommitsOutcome(0, recoveryBranch, null)
			: new LocalCommitsOutcome(0, recoveryBranch, string.IsNullOrWhiteSpace(resetResult.Error) ? "git reset failed" : resetResult.Error.Trim());
	}

	private static string SanitizeRecoverySegment(string branchName)
	{
		var sanitized = System.Text.RegularExpressions.Regex.Replace(branchName.Trim().ToLowerInvariant(), @"[^a-z0-9/_-]+", "-");
		sanitized = sanitized.Replace("//", "/").Trim('-', '/');
		return string.IsNullOrWhiteSpace(sanitized) ? "branch" : sanitized;
	}

	private readonly record struct LocalCommitsOutcome(int Kept, string? RecoveryBranch, string? Error)
	{
		public static LocalCommitsOutcome None => new(0, null, null);

		public string Describe(string remoteName) => RecoveryBranch != null
			? $" Unpushed commits conflicted with {remoteName} and were kept on {RecoveryBranch}."
			: Kept > 0
				? $" Kept {Kept} unpushed commit(s) on top of {remoteName}."
				: string.Empty;
	}

	/// <inheritdoc />
	public async Task<GitOperationResult> FetchAsync(string workingDirectory, string remoteName = "origin", bool prune = true, CancellationToken cancellationToken = default)
	{
		try
		{
			var args = prune ? $"fetch {remoteName} --prune" : $"fetch {remoteName}";
			var result = await _commandExecutor.ExecuteAsync(
				args,
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 120);

			if (!result.Success)
			{
				var errorMessage = result.Error;

				if (errorMessage.Contains("Could not resolve host") || errorMessage.Contains("unable to access"))
				{
					return GitOperationResult.Failed("Network error: Could not reach the remote repository.");
				}

				if (errorMessage.Contains("Permission denied") || errorMessage.Contains("authentication"))
				{
					return GitOperationResult.Failed("Authentication failed. Please check your credentials.");
				}

				if (errorMessage.Contains("does not appear to be a git repository"))
				{
					return GitOperationResult.Failed($"Remote '{remoteName}' not found or is not a valid repository.");
				}

				return GitOperationResult.Failed($"Fetch failed: {errorMessage}");
			}

			return GitOperationResult.Succeeded(
				output: !string.IsNullOrWhiteSpace(result.Output) ? result.Output : "Fetch completed successfully.",
				remoteName: remoteName);
		}
		catch (OperationCanceledException)
		{
			return GitOperationResult.Failed("Fetch operation was cancelled or timed out");
		}
		catch (Exception ex)
		{
			return GitOperationResult.Failed($"Unexpected error: {ex.Message}");
		}
	}

	/// <inheritdoc />
	public async Task<GitRemoteSyncStatus> GetRemoteSyncStatusAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default)
	{
		try
		{
			var branch = await GetCurrentBranchAsync(workingDirectory, cancellationToken);
			if (string.IsNullOrEmpty(branch) || branch == "HEAD")
			{
				return new GitRemoteSyncStatus();
			}

			var remoteBranch = $"{remoteName}/{branch}";
			var branchRef = $"refs/heads/{branch}";

			// ls-remote only reads, unlike fetch, which would race a running job's fetch for ref locks.
			var lsRemote = await _commandExecutor.ExecuteAsync(
				$"ls-remote --heads {remoteName} {branchRef}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 20);

			if (lsRemote.Success)
			{
				var remoteHash = ParseNonEmptyGitOutputLines(lsRemote.Output)
					.Select(line => line.Split('\t', 2))
					.Where(parts => parts.Length == 2 && parts[1].Trim() == branchRef)
					.Select(parts => parts[0].Trim())
					.FirstOrDefault();

				if (string.IsNullOrEmpty(remoteHash))
				{
					return new GitRemoteSyncStatus { IsRemoteReachable = true };
				}

				return new GitRemoteSyncStatus
				{
					RemoteBranch = remoteBranch,
					// Null when the remote tip hasn't been fetched, so its commits aren't here to count.
					CommitsBehind = await CountCommitsMissingFromHeadAsync(workingDirectory, remoteHash, cancellationToken),
					IsRemoteReachable = true
				};
			}

			// Offline: compare with what the last fetch recorded.
			var trackingRef = $"refs/remotes/{remoteName}/{branch}";
			var tracking = await _commandExecutor.ExecuteAsync(
				$"rev-parse --verify --quiet {trackingRef}",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 10);

			if (!tracking.Success)
			{
				return new GitRemoteSyncStatus();
			}

			return new GitRemoteSyncStatus
			{
				RemoteBranch = remoteBranch,
				CommitsBehind = await CountCommitsMissingFromHeadAsync(workingDirectory, trackingRef, cancellationToken)
			};
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to compare {Directory} with {Remote}", workingDirectory, remoteName);
			return new GitRemoteSyncStatus();
		}
	}

	private async Task<int?> CountCommitsMissingFromHeadAsync(string workingDirectory, string target, CancellationToken cancellationToken)
	{
		var result = await _commandExecutor.ExecuteAsync(
			$"rev-list --count HEAD..{target}",
			workingDirectory,
			cancellationToken,
			timeoutSeconds: 30);

		return result.Success && int.TryParse(result.Output.Trim(), out var count) ? count : null;
	}

	/// <inheritdoc />
	public async Task<GitOperationResult> PruneRemoteBranchesAsync(
		string workingDirectory,
		string remoteName = "origin",
		CancellationToken cancellationToken = default)
	{
		try
		{
			var isRepo = await IsGitRepositoryAsync(workingDirectory, cancellationToken);
			if (!isRepo)
			{
				return GitOperationResult.Failed("The specified directory is not a git repository.");
			}

			// Use fetch --prune instead of remote prune to ensure fresh remote data is
			// retrieved before pruning. git remote prune can skip stale branches when the
			// locally-cached remote state does not reflect what was deleted on the actual remote.
			var result = await _commandExecutor.ExecuteAsync(
				$"fetch {remoteName} --prune",
				workingDirectory,
				cancellationToken,
				timeoutSeconds: 120);

			if (!result.Success)
			{
				var errorMessage = result.Error;

				if (errorMessage.Contains("Could not resolve host") || errorMessage.Contains("unable to access"))
				{
					return GitOperationResult.Failed("Network error: Could not reach the remote repository.");
				}

				if (errorMessage.Contains("Permission denied") || errorMessage.Contains("authentication"))
				{
					return GitOperationResult.Failed("Authentication failed. Please check your credentials.");
				}

				if (errorMessage.Contains("does not appear to be a git repository"))
				{
					return GitOperationResult.Failed($"Remote '{remoteName}' not found or is not a valid repository.");
				}

				return GitOperationResult.Failed($"Prune failed: {errorMessage}");
			}

			// git fetch --prune emits "[deleted]" for pruned remote-tracking refs
			var output = result.Output + result.Error; // Git writes fetch progress to stderr
			var prunedCount = output
				.Split('\n', StringSplitOptions.RemoveEmptyEntries)
				.Count(line => line.Contains("[deleted]", StringComparison.OrdinalIgnoreCase));

			var message = prunedCount > 0
				? $"Pruned {prunedCount} stale remote-tracking branch(es) from {remoteName}."
				: $"No stale branches to prune from {remoteName}.";

			return GitOperationResult.Succeeded(
				output: message,
				remoteName: remoteName);
		}
		catch (OperationCanceledException)
		{
			return GitOperationResult.Failed("Prune operation was cancelled or timed out");
		}
		catch (Exception ex)
		{
			return GitOperationResult.Failed($"Unexpected error: {ex.Message}");
		}
	}
}

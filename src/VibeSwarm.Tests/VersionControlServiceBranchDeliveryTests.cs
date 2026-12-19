using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

public sealed class VersionControlServiceBranchDeliveryTests
{
	[Fact]
	public async Task CreatePullRequestAsync_PushesBranchAndParsesPullRequestMetadata()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("push origin feature/test", new GitCommandResult { ExitCode = 0, Error = "Everything up-to-date" });
		executor.AddRawResult("gh", "--version", new GitCommandResult { ExitCode = 0, Output = "gh version 2.70.0" });
		executor.AddRawResult("gh", "auth status", new GitCommandResult { ExitCode = 0, Output = "Logged in to github.com" });
		executor.AddRawResult(
			"gh",
			"pr create --base \"main\" --head \"feature/test\" --title \"Add feature\" --body \"PR body\"",
			new GitCommandResult { ExitCode = 0, Output = "https://github.com/octocat/hello-world/pull/42\n" });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.CreatePullRequestAsync("/repo", "feature/test", "main", "Add feature", "PR body");

		Assert.True(result.Success);
		Assert.Equal("feature/test", result.BranchName);
		Assert.Equal("main", result.TargetBranch);
		Assert.Equal("https://github.com/octocat/hello-world/pull/42", result.PullRequestUrl);
		Assert.Equal(42, result.PullRequestNumber);
		Assert.Contains(executor.GitCommands, command => command == "push origin feature/test");
	}

	[Fact]
	public async Task PreviewMergeBranchAsync_ReturnsSuccessWithoutMutatingRepository()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("fetch origin --prune", new GitCommandResult { ExitCode = 0, Output = "fetch ok" });
		executor.AddGitResult("rev-parse --verify refs/heads/feature/test", new GitCommandResult { ExitCode = 0, Output = "feature/test\n" });
		executor.AddGitResult("rev-parse --verify refs/remotes/origin/main", new GitCommandResult { ExitCode = 0, Output = "origin/main\n" });
		executor.AddGitResult("rev-parse --verify refs/heads/main", new GitCommandResult { ExitCode = 0, Output = "main\n" });
		executor.AddGitResult("merge-base --is-ancestor \"feature/test\" \"origin/main\"", new GitCommandResult { ExitCode = 1 });
		executor.AddGitResult(command => command.StartsWith("worktree add --force --detach ", StringComparison.Ordinal) && command.EndsWith("\"origin/main\"", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("merge --no-commit --no-ff \"feature/test\"", new GitCommandResult { ExitCode = 0, Output = "Automatic merge went well." });
		executor.AddGitResult(command => command.StartsWith("worktree remove --force ", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("worktree prune", new GitCommandResult { ExitCode = 0 });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.PreviewMergeBranchAsync("/repo", "feature/test", "main");

		Assert.True(result.Success);
		Assert.Equal("feature/test", result.BranchName);
		Assert.Equal("main", result.TargetBranch);
		Assert.Equal("origin", result.RemoteName);
		Assert.Contains("without conflicts", result.Output);
		Assert.Contains(executor.GitCommands, command => command.StartsWith("worktree add --force --detach ", StringComparison.Ordinal) && command.EndsWith("\"origin/main\"", StringComparison.Ordinal));
		Assert.DoesNotContain(executor.GitCommands, command => command.StartsWith("push ", StringComparison.Ordinal));
	}

	[Fact]
	public async Task PreviewMergeBranchAsync_ReturnsConflictAndStillCleansUpTemporaryWorktree()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("fetch origin --prune", new GitCommandResult { ExitCode = 0, Output = "fetch ok" });
		executor.AddGitResult("rev-parse --verify refs/heads/feature/test", new GitCommandResult { ExitCode = 0, Output = "feature/test\n" });
		executor.AddGitResult("rev-parse --verify refs/remotes/origin/main", new GitCommandResult { ExitCode = 0, Output = "origin/main\n" });
		executor.AddGitResult("rev-parse --verify refs/heads/main", new GitCommandResult { ExitCode = 0, Output = "main\n" });
		executor.AddGitResult("merge-base --is-ancestor \"feature/test\" \"origin/main\"", new GitCommandResult { ExitCode = 1 });
		executor.AddGitResult(command => command.StartsWith("worktree add --force --detach ", StringComparison.Ordinal) && command.EndsWith("\"origin/main\"", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("merge --no-commit --no-ff \"feature/test\"", new GitCommandResult { ExitCode = 1, Error = "CONFLICT (content): Merge conflict in README.md" });
		executor.AddGitResult("diff --name-only --diff-filter=U", new GitCommandResult { ExitCode = 0, Output = "README.md\n" });
		executor.AddGitResult(command => command.StartsWith("worktree remove --force ", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("worktree prune", new GitCommandResult { ExitCode = 0 });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.PreviewMergeBranchAsync("/repo", "feature/test", "main");

		Assert.False(result.Success);
		Assert.Contains("would create conflicts", result.Error);
		Assert.Single(result.MergeConflictFiles);
		Assert.Equal("README.md", result.MergeConflictFiles[0].FileName);
		Assert.Contains("diff --git a/README.md b/README.md", result.MergeConflictFiles[0].DiffContent);
		Assert.Contains(executor.GitCommands, command => command.StartsWith("worktree remove --force ", StringComparison.Ordinal));
	}

	[Fact]
	public async Task MergeBranchAsync_AppliesConflictResolutionsAndCommitsResolvedMerge()
	{
		var repositoryPath = Path.Combine(Path.GetTempPath(), $"vibeswarm-merge-test-{Guid.NewGuid():N}");
		Directory.CreateDirectory(repositoryPath);
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("fetch origin --prune", new GitCommandResult { ExitCode = 0, Output = "fetch ok" });
		executor.AddGitResult("rev-parse --verify refs/heads/feature/test", new GitCommandResult { ExitCode = 0, Output = "feature/test\n" });
		executor.AddGitResult("rev-parse --verify refs/remotes/origin/main", new GitCommandResult { ExitCode = 0, Output = "origin/main\n" });
		executor.AddGitResult("merge-base --is-ancestor \"feature/test\" \"origin/main\"", new GitCommandResult { ExitCode = 1 });
		executor.AddGitResult(command => command.StartsWith("worktree add --force -B \"main\" ", StringComparison.Ordinal) && command.EndsWith("\"origin/main\"", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("merge --no-ff --no-edit \"feature/test\"", new GitCommandResult { ExitCode = 1, Error = "CONFLICT (content): Merge conflict in README.md" });
		executor.AddGitResult("diff --name-only --diff-filter=U", new GitCommandResult { ExitCode = 0, Output = "README.md\n" });
		executor.AddGitResult("add -A", new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("diff --name-only --diff-filter=U", new GitCommandResult { ExitCode = 0, Output = string.Empty });
		executor.AddGitResult("commit --no-edit", new GitCommandResult { ExitCode = 0, Output = "[main abc1234] Merge branch 'feature/test'" });
		executor.AddGitResult("rev-parse HEAD", new GitCommandResult { ExitCode = 0, Output = "abc123def456\n" });
		executor.AddGitResult(command => command.StartsWith("worktree remove --force ", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("worktree prune", new GitCommandResult { ExitCode = 0 });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.MergeBranchAsync(
			repositoryPath,
			"feature/test",
			"main",
			pushAfterMerge: false,
			conflictResolutions:
			[
				new MergeConflictResolution
				{
					FileName = "README.md",
					ResolvedContent = "resolved content\n"
				}
			]);

		Assert.True(result.Success);
		Assert.Contains("Resolved conflicts", result.Output);
		Assert.Contains(executor.GitCommands, command => command == "commit --no-edit");
		Assert.Equal("resolved content\n", await File.ReadAllTextAsync(Path.Combine(executor.LastWorktreePath!, "README.md")));
	}

	[Fact]
	public async Task MergeBranchAsync_MergesIntoTargetWithoutPushWhenDisabled()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("fetch origin --prune", new GitCommandResult { ExitCode = 0, Output = "fetch ok" });
		executor.AddGitResult("rev-parse --verify refs/heads/feature/test", new GitCommandResult { ExitCode = 0, Output = "feature/test\n" });
		executor.AddGitResult("rev-parse --verify refs/remotes/origin/main", new GitCommandResult { ExitCode = 0, Output = "origin/main\n" });
		executor.AddGitResult("rev-parse --verify refs/heads/main", new GitCommandResult { ExitCode = 0, Output = "main\n" });
		executor.AddGitResult("merge-base --is-ancestor \"feature/test\" \"origin/main\"", new GitCommandResult { ExitCode = 1 });
		executor.AddGitResult(command => command.StartsWith("worktree add --force -B \"main\" ", StringComparison.Ordinal) && command.EndsWith("\"origin/main\"", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("merge --no-ff --no-edit \"feature/test\"", new GitCommandResult { ExitCode = 0, Output = "Merge made by the 'ort' strategy." });
		executor.AddGitResult("rev-parse HEAD", new GitCommandResult { ExitCode = 0, Output = "abc123def456\n" });
		executor.AddGitResult(command => command.StartsWith("worktree remove --force ", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("worktree prune", new GitCommandResult { ExitCode = 0 });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.MergeBranchAsync("/repo", "feature/test", "main", pushAfterMerge: false);

		Assert.True(result.Success);
		Assert.Equal("main", result.BranchName);
		Assert.Equal("main", result.TargetBranch);
		Assert.Equal("origin", result.RemoteName);
		Assert.Equal("abc123def456", result.CommitHash);
		Assert.Contains("locally", result.Output);
		Assert.Contains(executor.GitCommands, command => command.StartsWith("worktree add --force -B \"main\" ", StringComparison.Ordinal) && command.EndsWith("\"origin/main\"", StringComparison.Ordinal));
		Assert.DoesNotContain(executor.GitCommands, command => command.StartsWith("push ", StringComparison.Ordinal));
		// A job finishing meanwhile must not take the merge's worktree for one its agent left.
		Assert.True(VersionControlService.IsTemporaryMergeWorktree(executor.LastWorktreePath!));
	}

	[Fact]
	public async Task MergeBranchAsync_RetriesAFetchThatLostARefLockRace()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("fetch origin --prune", new GitCommandResult
		{
			ExitCode = 1,
			Error = "error: cannot lock ref 'refs/remotes/origin/develop': Unable to create '/repo/.git/refs/remotes/origin/develop.lock': File exists.\n"
		});
		executor.AddGitResult("fetch origin --prune", new GitCommandResult { ExitCode = 0, Output = "fetch ok" });
		executor.AddGitResult("rev-parse --verify refs/heads/feature/test", new GitCommandResult { ExitCode = 0, Output = "feature/test\n" });
		executor.AddGitResult("rev-parse --verify refs/remotes/origin/main", new GitCommandResult { ExitCode = 0, Output = "origin/main\n" });
		executor.AddGitResult("merge-base --is-ancestor \"feature/test\" \"origin/main\"", new GitCommandResult { ExitCode = 0 });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.MergeBranchAsync("/repo", "feature/test", "main", pushAfterMerge: false);

		Assert.True(result.Success, result.Error);
		Assert.Equal(2, executor.GitCommands.Count(command => command == "fetch origin --prune"));
	}

	[Fact]
	public async Task MergeBranchAsync_DoesNotRetryAFetchThatCannotReachTheRemote()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("fetch origin --prune", new GitCommandResult
		{
			ExitCode = 128,
			Error = "fatal: unable to access 'https://example.com/repo.git/': Could not resolve host: example.com\n"
		});

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.MergeBranchAsync("/repo", "feature/test", "main", pushAfterMerge: false);

		Assert.False(result.Success);
		Assert.Single(executor.GitCommands, command => command == "fetch origin --prune");
	}

	[Fact]
	public async Task MergeBranchAsync_FallsBackToLocalTargetWhenRemoteBranchDoesNotExist()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("rev-parse --is-inside-work-tree", new GitCommandResult { ExitCode = 0, Output = "true\n" });
		executor.AddGitResult("fetch origin --prune", new GitCommandResult { ExitCode = 0, Output = "fetch ok" });
		executor.AddGitResult("rev-parse --verify refs/heads/feature/test", new GitCommandResult { ExitCode = 0, Output = "feature/test\n" });
		executor.AddGitResult("rev-parse --verify refs/remotes/origin/main", new GitCommandResult { ExitCode = 1, Error = "fatal: Needed a single revision" });
		executor.AddGitResult("rev-parse --verify refs/heads/main", new GitCommandResult { ExitCode = 0, Output = "main\n" });
		executor.AddGitResult("merge-base --is-ancestor \"feature/test\" \"main\"", new GitCommandResult { ExitCode = 1 });
		executor.AddGitResult(command => command.StartsWith("worktree add --force ", StringComparison.Ordinal) && !command.Contains("--detach", StringComparison.Ordinal) && !command.Contains(" -B ", StringComparison.Ordinal) && command.EndsWith("\"main\"", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("merge --no-ff --no-edit \"feature/test\"", new GitCommandResult { ExitCode = 0, Output = "Merge made by the 'ort' strategy." });
		executor.AddGitResult("rev-parse HEAD", new GitCommandResult { ExitCode = 0, Output = "abc123def456\n" });
		executor.AddGitResult(command => command.StartsWith("worktree remove --force ", StringComparison.Ordinal), new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult("worktree prune", new GitCommandResult { ExitCode = 0 });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.MergeBranchAsync("/repo", "feature/test", "main", pushAfterMerge: false);

		Assert.True(result.Success);
		Assert.Contains(executor.GitCommands, command => command.StartsWith("worktree add --force ", StringComparison.Ordinal) && !command.Contains(" -B ", StringComparison.Ordinal) && command.EndsWith("\"main\"", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("\nAdd a feature")]
	[InlineData("\r\nAdd a feature")]
	[InlineData("\n\nAdd a feature")]
	public async Task CommitAllChangesAsync_StripsLeadingNewlinesFromCommitMessage(string rawMessage)
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("add -A", new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult(
			command => command.StartsWith("commit -m \"Add a feature", StringComparison.Ordinal),
			new GitCommandResult { ExitCode = 0, Output = "[main abc1234] Add a feature" });
		executor.AddGitResult("rev-parse HEAD", new GitCommandResult { ExitCode = 0, Output = "abc1234\n" });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.CommitAllChangesAsync("/repo", rawMessage);

		Assert.True(result.Success);
		Assert.DoesNotContain(executor.GitCommands, command => command.Contains("\\n") || command.StartsWith("commit -m \"\n") || command.StartsWith("commit -m \"\r"));
		Assert.Contains(executor.GitCommands, command => command.StartsWith("commit -m \"Add a feature", StringComparison.Ordinal));
	}

	[Fact]
	public async Task CommitAllChangesAsync_AddsAuthorAndTrailersWhenConfigured()
	{
		var executor = new RecordingGitCommandExecutor();
		executor.AddGitResult("add -A", new GitCommandResult { ExitCode = 0 });
		executor.AddGitResult(
			command => command.Contains("--author \"Claude <noreply@anthropic.com>\"", StringComparison.Ordinal)
				&& command.Contains("-m \"Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>\"", StringComparison.Ordinal),
			new GitCommandResult { ExitCode = 0, Output = "[main abc1234] Add a feature" });
		executor.AddGitResult("rev-parse HEAD", new GitCommandResult { ExitCode = 0, Output = "abc1234\n" });

		var service = new VersionControlService(executor, NullLogger<VersionControlService>.Instance);

		var result = await service.CommitAllChangesAsync(
			"/repo",
			"Add a feature",
			commitOptions: new GitCommitOptions
			{
				AuthorName = "Claude",
				AuthorEmail = "noreply@anthropic.com",
				MessageTrailers = ["Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"]
			});

		Assert.True(result.Success);
		Assert.Contains(executor.GitCommands, command => command.Contains("--author \"Claude <noreply@anthropic.com>\"", StringComparison.Ordinal));
		Assert.Contains(executor.GitCommands, command => command.Contains("-m \"Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>\"", StringComparison.Ordinal));
	}

	private sealed class RecordingGitCommandExecutor : IGitCommandExecutor
	{
		private readonly List<(Func<string, bool> Match, Queue<GitCommandResult> Results)> _gitResults = [];
		private readonly Dictionary<string, Queue<GitCommandResult>> _rawResults = new(StringComparer.Ordinal);

		public List<string> GitCommands { get; } = [];

		public string? LastWorktreePath { get; private set; }

		public void AddGitResult(string arguments, GitCommandResult result)
			=> AddGitResult(command => string.Equals(command, arguments, StringComparison.Ordinal), result);

		public void AddGitResult(Func<string, bool> match, GitCommandResult result)
		{
			var entry = _gitResults.FirstOrDefault(candidate => ReferenceEquals(candidate.Match, match));
			if (entry.Match == null)
			{
				entry = (match, new Queue<GitCommandResult>());
				_gitResults.Add(entry);
			}

			entry.Results.Enqueue(result);
		}

		public void AddRawResult(string command, string arguments, GitCommandResult result)
		{
			var key = $"{command}::{arguments}";
			if (!_rawResults.TryGetValue(key, out var queue))
			{
				queue = new Queue<GitCommandResult>();
				_rawResults[key] = queue;
			}

			queue.Enqueue(result);
		}

		public Task<GitCommandResult> ExecuteAsync(
			string arguments,
			string workingDirectory,
			CancellationToken cancellationToken = default,
			int timeoutSeconds = 30)
		{
			GitCommands.Add(arguments);
			if (arguments.StartsWith("worktree add --force", StringComparison.Ordinal))
			{
				LastWorktreePath = ExtractWorktreePath(arguments);
				if (LastWorktreePath is not null)
				{
					Directory.CreateDirectory(LastWorktreePath);
					var conflictFilePath = Path.Combine(LastWorktreePath, "README.md");
					Directory.CreateDirectory(Path.GetDirectoryName(conflictFilePath)!);
					File.WriteAllText(conflictFilePath, "<<<<<<< HEAD\nmain\n=======\nfeature\n>>>>>>> feature/test\n");
				}
			}

			foreach (var (match, results) in _gitResults)
			{
				if (results.Count > 0 && match(arguments))
				{
					return Task.FromResult(results.Dequeue());
				}
			}

			throw new InvalidOperationException($"No recorded result for command: {arguments}");
		}

		public Task<GitCommandResult> ExecuteRawAsync(
			string command,
			string arguments,
			string workingDirectory,
			CancellationToken cancellationToken = default,
			int timeoutSeconds = 30)
		{
			return Task.FromResult(Dequeue(_rawResults, $"{command}::{arguments}"));
		}

		private static GitCommandResult Dequeue(Dictionary<string, Queue<GitCommandResult>> lookup, string key)
		{
			if (!lookup.TryGetValue(key, out var queue) || queue.Count == 0)
			{
				throw new InvalidOperationException($"No recorded result for command: {key}");
			}

			return queue.Dequeue();
		}

		private static string? ExtractWorktreePath(string arguments)
		{
			var matches = System.Text.RegularExpressions.Regex.Matches(arguments, "\"([^\"]+)\"");
			if (matches.Count == 0)
			{
				return null;
			}

			if (arguments.Contains(" --detach ", StringComparison.Ordinal))
			{
				return matches[0].Groups[1].Value;
			}

			return matches.Count >= 2 ? matches[1].Groups[1].Value : matches[0].Groups[1].Value;
		}
	}
}

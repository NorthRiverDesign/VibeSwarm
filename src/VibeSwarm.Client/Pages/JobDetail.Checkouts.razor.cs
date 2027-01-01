using Microsoft.AspNetCore.Components;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Client.Pages;

/// <summary>The checkouts a job's changes are in: its project's folder, or each repository it was given.</summary>
public partial class JobDetail : ComponentBase
{
	/// <summary>The id and name are null for a job that works in the project's folder alone.</summary>
	/// <param name="IsChanged">Whether the job is known to have changed anything here.</param>
	private sealed record JobCheckout(Guid? RepositoryId, string? Name, string Path, string? CommitBefore, bool IsChanged)
	{
		public string Describe(string message) => Name == null ? message : $"{Name}: {message}";
	}

	private bool WorksInSeveralRepositories => Job?.StartsOutsideRepositories == true;

	private IReadOnlyList<JobCheckout> Checkouts => Job switch
	{
		{ StartsOutsideRepositories: true } => Job.Repositories!
			.Select(repository => new JobCheckout(repository.RepositoryId, repository.Name, repository.Path, repository.GitCommitBefore,
				repository.ChangedFilesCount > 0 || !string.IsNullOrEmpty(repository.GitCommitHash)))
			.ToList(),
		{ Project.WorkingPath: { } path } => [new JobCheckout(null, null, path, Job.GitCommitBefore, IsChanged: true)],
		_ => []
	};

	/// <summary>Reads a diff from each checkout and joins them the way the job's own diff is.</summary>
	private async Task<string?> ReadDiffAsync(Func<JobCheckout, Task<string?>> read)
	{
		var checkouts = Checkouts;
		if (!WorksInSeveralRepositories)
		{
			return checkouts.Count == 0 ? null : await read(checkouts[0]);
		}

		var diffs = new List<(string Name, string? Diff)>();
		foreach (var checkout in checkouts)
		{
			diffs.Add((checkout.Name!, await read(checkout)));
		}

		return RepositoryDiff.Combine(diffs);
	}

	private async Task<List<JobCheckout>> FindUncommittedAsync(CancellationToken cancellationToken = default)
	{
		var uncommitted = new List<JobCheckout>();
		foreach (var checkout in Checkouts)
		{
			if (await VersionControlService.HasUncommittedChangesAsync(checkout.Path, cancellationToken))
			{
				uncommitted.Add(checkout);
			}
		}

		return uncommitted;
	}

	/// <summary>
	/// Commits what is uncommitted in the checkout and pushes it, or pushes what is committed already.
	/// Null when one of several repositories has neither.
	/// </summary>
	private async Task<GitOperationResult?> CommitAndPushAsync(JobCheckout checkout, CancellationToken cancellationToken)
	{
		if (await VersionControlService.HasUncommittedChangesAsync(checkout.Path, cancellationToken))
		{
			_pushStatus = checkout.Describe("Committing and pushing...");
			StateHasChanged();

			return await VersionControlService.CommitAndPushAsync(
				checkout.Path,
				_commitMessage,
				"origin",
				status => { _pushStatus = checkout.Describe(status); InvokeAsync(StateHasChanged); },
				cancellationToken);
		}

		if (!checkout.IsChanged)
		{
			return null;
		}

		if (checkout.Name != null && await VersionControlService.GetCurrentCommitHashAsync(checkout.Path, cancellationToken) == checkout.CommitBefore)
		{
			return null;
		}

		_pushStatus = checkout.Describe("Changes already committed. Pushing...");
		StateHasChanged();

		var result = await VersionControlService.PushAsync(checkout.Path, "origin", null, cancellationToken);
		return !result.Success
			? result
			: new GitOperationResult
			{
				Success = true,
				CommitHash = await VersionControlService.GetCurrentCommitHashAsync(checkout.Path, cancellationToken),
				BranchName = result.BranchName,
				RemoteName = result.RemoteName,
				Output = result.Output
			};
	}

	private async Task RecordCommitAsync(JobCheckout checkout, string? commitHash)
	{
		if (string.IsNullOrEmpty(commitHash) || Job == null)
		{
			return;
		}

		await JobService.UpdateGitCommitHashAsync(Job.Id, commitHash, checkout.RepositoryId);
		if (Job.Repositories?.FirstOrDefault(repository => repository.RepositoryId == checkout.RepositoryId) is { } repository)
		{
			repository.GitCommitHash = commitHash;
			repository.Problem = null;
		}
	}
}

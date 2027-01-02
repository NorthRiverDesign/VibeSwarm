using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.VersionControl;

namespace VibeSwarm.Client.Models;

/// <summary>A project's jobs as one of its repositories sees them.</summary>
public static class RepositoryJobs
{
	/// <summary>
	/// The jobs that changed the repository, each with its commit and diff there in place of those it
	/// sums up for all of them. A job that works in a single repository belongs to the project's first.
	/// </summary>
	public static List<Job> Narrow(IEnumerable<Job> jobs, ProjectRepository? repository) =>
		jobs.Select(job => Narrow(job, repository)).OfType<Job>().ToList();

	private static Job? Narrow(Job job, ProjectRepository? repository)
	{
		if (!job.StartsOutsideRepositories)
		{
			return repository == null || repository.Id == job.ProjectId ? job : null;
		}

		var work = job.Repositories!.FirstOrDefault(candidate => candidate.RepositoryId == (repository?.Id ?? job.ProjectId));
		if (work == null || (work.ChangedFilesCount is not > 0 && string.IsNullOrEmpty(work.GitCommitHash)))
		{
			return null;
		}

		return new Job
		{
			Id = job.Id,
			ProjectId = job.ProjectId,
			Title = job.Title,
			GoalPrompt = job.GoalPrompt,
			Status = job.Status,
			CreatedAt = job.CreatedAt,
			StartedAt = job.StartedAt,
			CompletedAt = job.CompletedAt,
			SessionSummary = job.SessionSummary,
			Branch = work.Branch,
			GitCommitBefore = work.GitCommitBefore,
			GitCommitHash = work.GitCommitHash,
			ChangedFilesCount = work.ChangedFilesCount,
			GitDiff = RepositoryDiff.Only(job.GitDiff, work.Name)
		};
	}
}

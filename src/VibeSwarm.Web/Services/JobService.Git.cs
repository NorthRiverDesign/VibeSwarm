using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Shared.Services;

public partial class JobService
{
    /// <summary>
    /// Records a commit made by hand. <paramref name="repositoryId"/> says which repository of a job
    /// that works in several; the job itself counts as committed once each one it changed is.
    /// </summary>
    public async Task<bool> UpdateGitCommitHashAsync(Guid id, string commitHash, Guid? repositoryId = null, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null)
        {
            return false;
        }

        if (repositoryId != null && job.StartsOutsideRepositories)
        {
            if (job.Repositories!.FirstOrDefault(candidate => candidate.RepositoryId == repositoryId) is not { } repository)
            {
                return false;
            }

            repository.GitCommitHash = commitHash;
            repository.Problem = null;
            JobProcessingService.SumUpRepositories(job);
        }
        else
        {
            job.GitCommitHash = commitHash;
        }

        if (!string.IsNullOrEmpty(job.GitCommitHash))
        {
            JobCheckpointStateMachine.TryTransition(job, GitCheckpointStatus.Cleared);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        return true;
    }

    /// <summary>
    /// Replaces the job's diff. With <paramref name="repositoryId"/>, for a job that works in several,
    /// <paramref name="gitDiff"/> is that repository's own diff and the others' parts stay.
    /// </summary>
    public async Task<bool> UpdateGitDiffAsync(Guid id, string? gitDiff, Guid? repositoryId = null, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null)
        {
            return false;
        }

        if (job.StartsOutsideRepositories)
        {
            if (repositoryId != null)
            {
                if (job.Repositories!.FirstOrDefault(candidate => candidate.RepositoryId == repositoryId) is not { } changed)
                {
                    return false;
                }

                gitDiff = RepositoryDiff.Without(job.GitDiff, changed.Name) + RepositoryDiff.Combine([(changed.Name, gitDiff)]);
            }

            foreach (var repository in job.Repositories!)
            {
                repository.ChangedFilesCount = CountFiles(RepositoryDiff.Only(gitDiff, repository.Name));
            }
        }

        job.GitDiff = gitDiff;
        job.ChangedFilesCount = CountFiles(gitDiff);
        await _dbContext.SaveChangesAsync(cancellationToken);

        // Notify about git diff update
        if (_jobUpdateService != null)
        {
            try
            {
                await _jobUpdateService.NotifyJobGitDiffUpdated(job.Id, !string.IsNullOrEmpty(gitDiff));
            }
            catch { }
        }

        return true;
    }

    private static int CountFiles(string? gitDiff)
        => string.IsNullOrWhiteSpace(gitDiff) ? 0 : GitDiffParser.ParseDiff(gitDiff).Count;

    public async Task<bool> UpdateGitDeliveryAsync(
        Guid id,
        string? commitHash = null,
        int? pullRequestNumber = null,
        string? pullRequestUrl = null,
        DateTime? pullRequestCreatedAt = null,
        DateTime? mergedAt = null,
        CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(commitHash))
        {
            job.GitCommitHash = commitHash.Trim();
            JobCheckpointStateMachine.TryTransition(job, GitCheckpointStatus.Cleared);
        }

        if (pullRequestNumber.HasValue)
        {
            job.PullRequestNumber = pullRequestNumber;
        }

        if (!string.IsNullOrWhiteSpace(pullRequestUrl))
        {
            job.PullRequestUrl = pullRequestUrl.Trim();
        }

        if (pullRequestCreatedAt.HasValue)
        {
            job.PullRequestCreatedAt = pullRequestCreatedAt;
        }

        if (mergedAt.HasValue)
        {
            job.MergedAt = mergedAt;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

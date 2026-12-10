using Microsoft.EntityFrameworkCore;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;

namespace VibeSwarm.Web.Services;

/// <summary>
/// One line on what each running job's agent is doing, worked out from the server's live copy of
/// its output the same way the job page's Activity view does, so a list of jobs can say "Running
/// tests…" without loading any transcript.
/// </summary>
internal static class JobActivityHeadlines
{
	private static readonly JobStatus[] RunningStatuses = [JobStatus.Started, JobStatus.Planning, JobStatus.Processing];

	public readonly record struct Headline(string Text, string? Progress);

	/// <summary>Fills in the headline of each job in <paramref name="jobs"/> running in this server.</summary>
	public static async Task ApplyAsync(
		VibeSwarmDbContext dbContext,
		JobProcessingService? jobProcessingService,
		IReadOnlyList<JobSummary> jobs,
		CancellationToken cancellationToken = default)
	{
		var headlines = await DescribeAsync(dbContext, jobProcessingService, jobs.Select(job => job.Id), cancellationToken);
		foreach (var job in jobs)
		{
			if (headlines.TryGetValue(job.Id, out var headline))
			{
				job.ActivityHeadline = headline.Text;
				job.ActivityProgress = headline.Progress;
			}
		}
	}

	/// <inheritdoc cref="ApplyAsync(VibeSwarmDbContext, JobProcessingService?, IReadOnlyList{JobSummary}, CancellationToken)"/>
	public static async Task ApplyAsync(
		VibeSwarmDbContext dbContext,
		JobProcessingService? jobProcessingService,
		IReadOnlyList<GlobalQueueJobSummary> jobs,
		CancellationToken cancellationToken = default)
	{
		var headlines = await DescribeAsync(dbContext, jobProcessingService, jobs.Select(job => job.Id), cancellationToken);
		foreach (var job in jobs)
		{
			if (headlines.TryGetValue(job.Id, out var headline))
			{
				job.ActivityHeadline = headline.Text;
				job.ActivityProgress = headline.Progress;
			}
		}
	}

	/// <summary>
	/// Headlines for those of <paramref name="jobIds"/> running in this server; jobs that are
	/// queued, finished or running elsewhere are left out.
	/// </summary>
	public static Task<IReadOnlyDictionary<Guid, Headline>> DescribeAsync(
		VibeSwarmDbContext dbContext,
		JobProcessingService? jobProcessingService,
		IEnumerable<Guid> jobIds,
		CancellationToken cancellationToken = default)
		=> jobProcessingService == null
			? Task.FromResult<IReadOnlyDictionary<Guid, Headline>>(new Dictionary<Guid, Headline>())
			: DescribeAsync(dbContext, jobId => jobProcessingService.GetLiveOutput(jobId, 0), jobIds, cancellationToken);

	/// <param name="readLiveOutput">A job's live output, or null when it isn't running here.</param>
	internal static async Task<IReadOnlyDictionary<Guid, Headline>> DescribeAsync(
		VibeSwarmDbContext dbContext,
		Func<Guid, JobLiveOutput?> readLiveOutput,
		IEnumerable<Guid> jobIds,
		CancellationToken cancellationToken = default)
	{
		var outputs = new Dictionary<Guid, IReadOnlyList<JobOutputLine>>();
		foreach (var jobId in jobIds.Distinct())
		{
			if (readLiveOutput(jobId) is { } output)
			{
				outputs[jobId] = output.Lines;
			}
		}

		if (outputs.Count == 0)
		{
			return new Dictionary<Guid, Headline>();
		}

		var ids = outputs.Keys.ToList();
		var jobs = await dbContext.Jobs
			.AsNoTracking()
			.Where(job => ids.Contains(job.Id) && RunningStatuses.Contains(job.Status))
			.Select(job => new { job.Id, job.Status, job.StartedAt, job.CurrentActivity, job.LastActivityAt })
			.ToListAsync(cancellationToken);
		if (jobs.Count == 0)
		{
			return new Dictionary<Guid, Headline>();
		}

		// A team job's plan is the honest measure of how far it has got, as on the job page.
		var runningIds = jobs.Select(job => job.Id).ToList();
		var steps = (await dbContext.JobSteps
				.AsNoTracking()
				.Where(step => runningIds.Contains(step.JobId))
				.ToListAsync(cancellationToken))
			.GroupBy(step => step.JobId)
			.ToDictionary(group => group.Key, group => (IReadOnlyList<JobStep>)group.OrderBy(step => step.Order).ToList());

		var headlines = new Dictionary<Guid, Headline>();
		foreach (var job in jobs)
		{
			var snapshot = JobActivitySummarizer.SummarizeLiveOutput(
				outputs[job.Id],
				job.Status,
				job.StartedAt,
				job.CurrentActivity,
				job.LastActivityAt,
				steps.GetValueOrDefault(job.Id));
			headlines[job.Id] = new Headline(snapshot.Headline, snapshot.Progress?.CountLabel);
		}

		return headlines;
	}
}

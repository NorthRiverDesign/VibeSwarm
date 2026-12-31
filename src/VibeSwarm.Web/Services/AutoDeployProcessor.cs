using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Deploys the projects set to deploy themselves: after their jobs finish, or on a schedule. A
/// project's state is saved once its deploy is over, so one a restart cuts short runs again;
/// deploying twice does nothing the second time.
/// </summary>
public sealed class AutoDeployProcessor
{
	/// <summary>How long after a failed deploy, such as one that couldn't reach origin, it is tried again.</summary>
	internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);

	private readonly VibeSwarmDbContext _dbContext;
	private readonly ProjectReleaseService _releaseService;
	private readonly ILogger<AutoDeployProcessor> _logger;

	public AutoDeployProcessor(VibeSwarmDbContext dbContext, ProjectReleaseService releaseService, ILogger<AutoDeployProcessor> logger)
	{
		_dbContext = dbContext;
		_releaseService = releaseService;
		_logger = logger;
	}

	/// <returns>How many deploys were attempted.</returns>
	public async Task<int> DeployDueProjectsAsync(CancellationToken cancellationToken = default)
	{
		var projects = (await _dbContext.Projects
			.AsNoTracking()
			.Where(project => project.AutoDeployEnabled && !project.SafetyBlocked)
			.Select(project => new Project
			{
				Id = project.Id,
				Name = project.Name,
				DevelopmentBranch = project.DevelopmentBranch,
				ReleaseBranch = project.ReleaseBranch,
				IdeasProcessingActive = project.IdeasProcessingActive,
				AutoDeployTrigger = project.AutoDeployTrigger,
				AutoDeployFrequency = project.AutoDeployFrequency,
				AutoDeployHour = project.AutoDeployHour,
				AutoDeployMinute = project.AutoDeployMinute,
				AutoDeployWeeklyDay = project.AutoDeployWeeklyDay,
				AutoDeployCheckedAtUtc = project.AutoDeployCheckedAtUtc,
				AutoDeployNextRunAtUtc = project.AutoDeployNextRunAtUtc,
				DeployConflictJobId = project.DeployConflictJobId
			})
			.ToListAsync(cancellationToken))
			.Where(AutoDeploySchedule.HasReleaseBranches)
			.ToList();

		var attempts = 0;
		foreach (var project in projects)
		{
			cancellationToken.ThrowIfCancellationRequested();

			// Read before looking for finished jobs, so one that finishes meanwhile counts next time.
			var now = DateTime.UtcNow;
			if (await IsDueAsync(project, now, cancellationToken))
			{
				attempts++;
				await DeployAsync(project, now, cancellationToken);
			}
		}

		return attempts;
	}

	private async Task<bool> IsDueAsync(Project project, DateTime now, CancellationToken cancellationToken)
	{
		var isScheduled = project.AutoDeployTrigger == AutoDeployTrigger.Schedule;
		if (project.AutoDeployCheckedAtUtc is not DateTime checkedAt || (isScheduled && project.AutoDeployNextRunAtUtc == null))
		{
			// Imported from another VibeSwarm, so nothing has started counting yet.
			await SaveProgressAsync(project, now, isScheduled ? await GetNextScheduledRunAsync(project, now, cancellationToken) : null);
			return false;
		}

		var isTimeUp = project.AutoDeployNextRunAtUtc <= now;
		var finishedJobs = _dbContext.Jobs
			.AsNoTracking()
			.Where(job => job.ProjectId == project.Id && job.Status == JobStatus.Completed && job.CompletedAt > checkedAt);
		if (isScheduled)
		{
			// Conflicts held a deploy up: send it out once they're resolved rather than at the next time.
			return isTimeUp || (project.DeployConflictJobId is Guid conflictJobId && await finishedJobs.AnyAsync(job => job.Id == conflictJobId, cancellationToken));
		}

		// A job shows as finished only once its commit is pushed, so nothing busy means nothing half-delivered.
		return (await _releaseService.FindBusyProjectsAsync([project], cancellationToken)).Count == 0
			&& (isTimeUp || await finishedJobs.AnyAsync(cancellationToken));
	}

	private async Task DeployAsync(Project project, DateTime startedAt, CancellationToken cancellationToken)
	{
		DeployOutcome outcome;
		try
		{
			var result = await _releaseService.DeployInTurnAsync(project.Id, automatic: true, cancellationToken);
			outcome = result.Outcome;
			_logger.LogInformation("Automatic deploy of {Project}: {Message}", project.Name, result.Message);
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			outcome = DeployOutcome.Failed;
			_logger.LogError(ex, "Automatic deploy of {Project} failed", project.Name);
		}

		// VibeSwarm is stopping, which cut the deploy short: leave it due.
		cancellationToken.ThrowIfCancellationRequested();

		var now = DateTime.UtcNow;
		var next = project.AutoDeployTrigger == AutoDeployTrigger.Schedule
			? await GetNextScheduledRunAsync(project, now, cancellationToken)
			: (DateTime?)null;
		if (outcome == DeployOutcome.Failed && (next == null || next > now + RetryDelay))
		{
			next = now + RetryDelay;
		}

		await SaveProgressAsync(project, startedAt, next);
	}

	/// <summary>Leaves a project alone whose auto-deploy settings were saved meanwhile: those start counting afresh.</summary>
	private Task SaveProgressAsync(Project project, DateTime checkedAt, DateTime? nextRun) =>
		_dbContext.Projects
			.Where(row => row.Id == project.Id
				&& row.AutoDeployCheckedAtUtc == project.AutoDeployCheckedAtUtc
				&& row.AutoDeployNextRunAtUtc == project.AutoDeployNextRunAtUtc)
			.ExecuteUpdateAsync(update => update
				.SetProperty(row => row.AutoDeployCheckedAtUtc, checkedAt)
				.SetProperty(row => row.AutoDeployNextRunAtUtc, nextRun), CancellationToken.None);

	private async Task<DateTime> GetNextScheduledRunAsync(Project project, DateTime afterUtc, CancellationToken cancellationToken)
	{
		var timeZoneId = await _dbContext.AppSettings
			.OrderBy(settings => settings.Id)
			.Select(settings => settings.TimeZoneId)
			.FirstOrDefaultAsync(cancellationToken);
		return AutoDeploySchedule.CalculateNextRunUtc(project, afterUtc, DateTimeHelper.ResolveTimeZone(timeZoneId));
	}
}

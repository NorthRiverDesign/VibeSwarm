using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;

namespace VibeSwarm.Web.Services;

public sealed partial class SwarmService
{
	/// <summary>How far back the overview looks for each project's last job and Lead report.</summary>
	private static readonly TimeSpan OverviewLookback = TimeSpan.FromDays(60);
	private const int RecentFinishedJobsScanned = 500;
	private const int RecentLeadReviewsScanned = 200;
	private const int LeadHeadlineLength = 240;
	private const int RecentUsageRecordsPerProvider = 20;

	public async Task<SwarmOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
	{
		var now = DateTime.UtcNow;
		var activeRuns = await _db.SwarmRuns.AsNoTracking()
			.Include(r => r.Projects)
			.Include(r => r.Agents)
			.AsSplitQuery()
			.Where(r => ActiveStatuses.Contains(r.Status))
			.OrderBy(r => r.CreatedAt)
			.ToListAsync(cancellationToken);
		var recentRuns = await _db.SwarmRuns.AsNoTracking()
			.Include(r => r.Projects)
			.Where(r => !ActiveStatuses.Contains(r.Status))
			.OrderByDescending(r => r.FinishedAt ?? r.CreatedAt)
			.Take(RecentRunsShown)
			.ToListAsync(cancellationToken);
		await FillRunDetailsAsync([.. activeRuns, .. recentRuns], cancellationToken);

		var overview = new SwarmOverview
		{
			ActiveRuns = activeRuns,
			RecentRuns = recentRuns,
			Projects = await GetFleetAsync(activeRuns, now, cancellationToken),
			Usage = await GetUsageLinesAsync(activeRuns, now, cancellationToken),
			MaxConcurrentJobs = await _db.AppSettings.AsNoTracking()
				.OrderBy(s => s.Id)
				.Select(s => (int?)s.MaxConcurrentJobs)
				.FirstOrDefaultAsync(cancellationToken) ?? JobConcurrency.DefaultTotalJobs
		};
		return overview;
	}

	private async Task<List<FleetProject>> GetFleetAsync(List<SwarmRun> activeRuns, DateTime now, CancellationToken cancellationToken)
	{
		var since = now - OverviewLookback;
		var projects = await _db.Projects.AsNoTracking()
			.OrderBy(p => p.Name)
			.Select(p => new { p.Id, p.Name, p.IdeasProcessingActive, p.LeadProviderId })
			.ToListAsync(cancellationToken);

		var openStatuses = new[] { JobStatus.New, JobStatus.Pending, JobStatus.Started, JobStatus.Planning, JobStatus.Processing, JobStatus.Paused };
		var jobCounts = await _db.Jobs.AsNoTracking()
			.Where(j => openStatuses.Contains(j.Status))
			.GroupBy(j => new { j.ProjectId, j.Status })
			.Select(g => new { g.Key.ProjectId, g.Key.Status, Count = g.Count() })
			.ToListAsync(cancellationToken);
		var readyIdeas = await _db.Ideas.AsNoTracking()
			.Where(i => i.JobId == null && !i.IsProcessing)
			.GroupBy(i => i.ProjectId)
			.Select(g => new { ProjectId = g.Key, Count = g.Count() })
			.ToDictionaryAsync(g => g.ProjectId, g => g.Count, cancellationToken);
		var suggestions = await _db.Ideas.IgnoreQueryFilters().AsNoTracking()
			.Where(i => i.NeedsApproval && i.DismissedAt == null)
			.GroupBy(i => i.ProjectId)
			.Select(g => new { ProjectId = g.Key, Count = g.Count() })
			.ToDictionaryAsync(g => g.ProjectId, g => g.Count, cancellationToken);
		var lastJobs = (await _db.Jobs.AsNoTracking()
				.Where(j => j.CompletedAt != null && j.CompletedAt >= since && FinishedJobStatuses.Contains(j.Status))
				.OrderByDescending(j => j.CompletedAt)
				.Take(RecentFinishedJobsScanned)
				.Select(j => new { j.Id, j.ProjectId, j.Title, j.Status, j.BuildVerified, j.CompletedAt })
				.ToListAsync(cancellationToken))
			.GroupBy(j => j.ProjectId)
			.ToDictionary(g => g.Key, g => g.First());
		var reviews = (await _db.LeadReviews.AsNoTracking()
				.Where(r => r.CreatedAt >= since)
				.OrderByDescending(r => r.CreatedAt)
				.Take(RecentLeadReviewsScanned)
				.Select(r => new { r.ProjectId, r.Status, r.CreatedAt, r.CompletedAt, Headline = r.Content == null ? null : r.Content.Substring(0, LeadHeadlineLength) })
				.ToListAsync(cancellationToken))
			.GroupBy(r => r.ProjectId)
			.ToDictionary(g => g.Key, g => g.ToList());
		var autoPilot = await GetAutoPilotProjectIdsAsync(cancellationToken);
		var swarmByProject = activeRuns
			.SelectMany(run => run.Projects.Select(rp => (rp.ProjectId, Run: run)))
			.GroupBy(entry => entry.ProjectId)
			.ToDictionary(g => g.Key, g => g.First().Run);

		return projects.Select(project =>
		{
			int Count(JobStatus status) => jobCounts.Where(c => c.ProjectId == project.Id && c.Status == status).Sum(c => c.Count);
			var last = lastJobs.GetValueOrDefault(project.Id);
			var projectReviews = reviews.GetValueOrDefault(project.Id);
			var latestDone = projectReviews?.FirstOrDefault(r => r.Status == LeadReviewStatus.Completed);
			var run = swarmByProject.GetValueOrDefault(project.Id);
			return new FleetProject
			{
				ProjectId = project.Id,
				Name = project.Name,
				RunningJobs = Count(JobStatus.Started) + Count(JobStatus.Planning) + Count(JobStatus.Processing),
				QueuedJobs = Count(JobStatus.New) + Count(JobStatus.Pending),
				WaitingForInput = Count(JobStatus.Paused),
				ReadyIdeas = readyIdeas.GetValueOrDefault(project.Id),
				Suggestions = suggestions.GetValueOrDefault(project.Id),
				LastJobId = last?.Id,
				LastJobTitle = last?.Title,
				LastJobStatus = last?.Status,
				LastJobFailedChecks = last is { Status: JobStatus.Completed, BuildVerified: false },
				LastActivityAt = last?.CompletedAt,
				LeadConfigured = project.LeadProviderId.HasValue,
				LeadReviewRunning = projectReviews?.Any(r => r.Status == LeadReviewStatus.Running) == true,
				LastLeadReviewAt = latestDone?.CompletedAt ?? latestDone?.CreatedAt,
				LeadHeadline = FirstLine(latestDone?.Headline),
				AutoPilotActive = autoPilot.Contains(project.Id),
				IdeasProcessingActive = project.IdeasProcessingActive,
				SwarmRunId = run?.Id,
				SwarmAgentsWorking = run?.Agents.Count(a => a.ProjectId == project.Id && a.Outcome == SwarmAgentOutcome.Working) ?? 0
			};
		}).ToList();
	}

	/// <summary>
	/// Each enabled provider's fullest limit window, what one agent has lately used of it, and how
	/// many swarm agents are drawing on it now.
	/// </summary>
	private async Task<List<SwarmUsageLine>> GetUsageLinesAsync(List<SwarmRun> activeRuns, DateTime now, CancellationToken cancellationToken)
	{
		var providers = await _db.Providers.AsNoTracking()
			.Where(p => p.IsEnabled)
			.OrderByDescending(p => p.IsDefault)
			.ThenBy(p => p.Name)
			.Select(p => new { p.Id, p.Name, p.Type })
			.ToListAsync(cancellationToken);
		var providerIds = providers.Select(p => p.Id).ToList();
		var summaries = await _db.ProviderUsageSummaries.AsNoTracking()
			.Where(s => providerIds.Contains(s.ProviderId))
			.ToDictionaryAsync(s => s.ProviderId, cancellationToken);
		var workingJobIds = activeRuns.SelectMany(r => r.Agents)
			.Where(a => a.Outcome == SwarmAgentOutcome.Working && a.JobId.HasValue)
			.Select(a => a.JobId!.Value)
			.ToList();
		var workingByProvider = workingJobIds.Count == 0
			? []
			: await _db.Jobs.AsNoTracking()
				.Where(j => workingJobIds.Contains(j.Id))
				.GroupBy(j => j.ProviderId)
				.Select(g => new { ProviderId = g.Key, Count = g.Count() })
				.ToDictionaryAsync(g => g.ProviderId, g => g.Count, cancellationToken);

		var lines = new List<SwarmUsageLine>();
		foreach (var provider in providers)
		{
			var summary = summaries.GetValueOrDefault(provider.Id);
			if (summary == null || ProviderMetering.IsUnmetered(summary.LimitType))
			{
				continue;
			}

			var window = summary.LimitWindows
				.Where(w => w != null && w.PercentUsed.HasValue && !w.HasResetBy(now))
				.OrderByDescending(w => w.IsLimitReached)
				.ThenByDescending(w => w.PercentUsed)
				.FirstOrDefault();
			if (window == null)
			{
				continue;
			}

			int? perAgent = null;
			if (SessionLimitPolicy.IsGuardedScope(window.Scope))
			{
				var records = await _db.ProviderUsageRecords.AsNoTracking()
					.Where(r => r.ProviderId == provider.Id && r.JobId != null && r.DetectedLimitWindowsJson != null)
					.OrderByDescending(r => r.RecordedAt)
					.Take(RecentUsageRecordsPerProvider)
					.ToListAsync(cancellationToken);
				perAgent = SessionLimitPolicy.EstimateJobUsagePercent(records.Select(r => (IReadOnlyCollection<UsageLimitWindow>)r.DetectedLimitWindows));
			}

			lines.Add(new SwarmUsageLine
			{
				ProviderId = provider.Id,
				ProviderName = provider.Name,
				ProviderType = provider.Type,
				PercentUsed = Math.Clamp(window.PercentUsed ?? 0, 0, 100),
				WindowLabel = string.IsNullOrWhiteSpace(window.Label) ? DescribeWindow(window) : window.Label!,
				ResetsAt = window.ResetTime,
				IsLimitReached = window.IsLimitReached || summary.IsLimitReached,
				PercentPerAgent = perAgent,
				UpdatedAt = summary.LimitsRefreshedAt is DateTime refreshed && refreshed > summary.LastUpdatedAt ? refreshed : summary.LastUpdatedAt,
				AgentsWorking = workingByProvider.GetValueOrDefault(provider.Id)
			});
		}

		return lines;
	}

	private static string? FirstLine(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Select(l => l.TrimStart('#', '*', '-', ' ').Trim())
			.FirstOrDefault(l => l.Length > 0);
		return line;
	}
}

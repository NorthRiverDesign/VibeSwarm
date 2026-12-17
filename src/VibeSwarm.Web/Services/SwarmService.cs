using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Runs swarms. Each tick looks at what a swarm's agents did since the last one, then starts more
/// where a project has room, budget and usage allow: an approved idea first, a polish pass once
/// enough changes have landed, and fresh ideas planned by the project's own provider once the
/// backlog runs dry. Everything it decides from is in the database, so a restart picks up where it
/// left off. It never raises the queue's own limits: agents it starts wait their turn like any job.
/// </summary>
public sealed partial class SwarmService : ISwarmService
{
	internal static readonly TimeSpan PlanRetryDelay = TimeSpan.FromMinutes(2);
	private const int RecentWorkCount = 20;
	private const int RecentRunsShown = 5;

	internal static readonly JobStatus[] FinishedJobStatuses = [JobStatus.Completed, JobStatus.Failed, JobStatus.Cancelled];

	/// <summary>Jobs that hold a project's checkout or wait for it, so a swarm lets them go first.</summary>
	internal static readonly JobStatus[] OccupyingJobStatuses =
		[JobStatus.New, JobStatus.Pending, JobStatus.Started, JobStatus.Planning, JobStatus.Processing];

	private static readonly SwarmRunStatus[] ActiveStatuses = [SwarmRunStatus.Running, SwarmRunStatus.Paused, SwarmRunStatus.Stopping];

	/// <summary>Ticks and the owner's controls take turns, so a stop never races an agent starting.</summary>
	private static readonly SemaphoreSlim Gate = new(1, 1);

	private readonly VibeSwarmDbContext _db;
	private readonly IIdeaService _ideas;
	private readonly IJobService _jobs;
	private readonly IProviderUsageService _usage;
	private readonly SwarmPlanningQueue _planning;
	private readonly ILeadAutomation? _lead;
	private readonly IServiceProvider? _services;
	private readonly ILogger<SwarmService> _logger;

	public SwarmService(
		VibeSwarmDbContext db,
		IIdeaService ideas,
		IJobService jobs,
		IProviderUsageService usage,
		SwarmPlanningQueue planning,
		ILogger<SwarmService> logger,
		ILeadAutomation? lead = null,
		IServiceProvider? services = null)
	{
		_db = db;
		_ideas = ideas;
		_jobs = jobs;
		_usage = usage;
		_planning = planning;
		_logger = logger;
		_lead = lead;
		_services = services;
	}

	#region Owner controls

	public async Task<SwarmRun> StartAsync(SwarmRunRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var projectIds = request.ProjectIds.Distinct().ToList();
		if (projectIds.Count == 0)
		{
			throw new InvalidOperationException("Choose at least one project.");
		}

		if (projectIds.Count > SwarmLimits.MaxProjects)
		{
			throw new InvalidOperationException($"A swarm can take up to {SwarmLimits.MaxProjects} projects.");
		}

		await Gate.WaitAsync(cancellationToken);
		try
		{
			var projects = await _db.Projects.AsNoTracking()
				.Where(p => projectIds.Contains(p.Id))
				.Select(p => new { p.Id, p.Name, p.IdeasProcessingActive })
				.ToListAsync(cancellationToken);
			if (projects.Count != projectIds.Count)
			{
				throw new InvalidOperationException("One of the chosen projects was removed.");
			}

			var swarming = await _db.SwarmRunProjects.AsNoTracking()
				.Where(rp => projectIds.Contains(rp.ProjectId)
					&& _db.SwarmRuns.Any(run => run.Id == rp.SwarmRunId && ActiveStatuses.Contains(run.Status)))
				.Select(rp => rp.ProjectId)
				.ToListAsync(cancellationToken);
			var autoPilot = await GetAutoPilotProjectIdsAsync(cancellationToken);
			foreach (var project in projects)
			{
				if (swarming.Contains(project.Id))
				{
					throw new InvalidOperationException($"{project.Name} is already part of a running swarm.");
				}

				if (autoPilot.Contains(project.Id))
				{
					throw new InvalidOperationException($"Auto-pilot is running in {project.Name}. Stop it first, or leave the project out.");
				}

				if (project.IdeasProcessingActive)
				{
					throw new InvalidOperationException($"{project.Name} is working through its ideas one at a time. Stop that first, or leave the project out.");
				}
			}

			if (request.ProfileId is Guid profileId
				&& !await _db.Profiles.AnyAsync(p => p.Id == profileId && p.Provider != null && p.Provider.IsEnabled, cancellationToken))
			{
				throw new InvalidOperationException("The chosen profile was removed or its provider is turned off.");
			}

			if (!await _db.Providers.AnyAsync(p => p.IsEnabled, cancellationToken))
			{
				throw new InvalidOperationException("Enable a provider before starting a swarm.");
			}

			var goal = string.IsNullOrWhiteSpace(request.Goal) ? null : Truncate(request.Goal.Trim(), SwarmLimits.GoalMaxLength);
			var run = new SwarmRun
			{
				Name = BuildName(request.Name, goal, projects.Select(p => p.Name).ToList()),
				Goal = goal,
				AgentsPerProject = Math.Clamp(request.AgentsPerProject, SwarmLimits.MinAgentsPerProject, SwarmLimits.MaxAgentsPerProject),
				MaxAgents = Math.Clamp(request.MaxAgents, SwarmLimits.MinMaxAgents, SwarmLimits.MaxMaxAgents),
				UsageCeilingPercent = request.UsageCeilingPercent is int ceiling
					? Math.Clamp(ceiling, SwarmLimits.MinUsageCeilingPercent, SwarmLimits.MaxUsageCeilingPercent)
					: null,
				MaxConsecutiveFailures = Math.Clamp(request.MaxConsecutiveFailures, SwarmLimits.MinConsecutiveFailures, SwarmLimits.MaxConsecutiveFailuresLimit),
				Refill = Enum.IsDefined(request.Refill) ? request.Refill : SwarmRefillMode.ProviderPlans,
				PolishEvery = Math.Clamp(request.PolishEvery, SwarmLimits.MinPolishEvery, SwarmLimits.MaxPolishEvery),
				ProfileId = request.ProfileId,
				Status = SwarmRunStatus.Running,
				Projects = projectIds.Select(id => new SwarmRunProject { ProjectId = id }).ToList()
			};
			run.Projects.ForEach(rp => rp.SwarmRunId = run.Id);

			_db.SwarmRuns.Add(run);
			LogEvent(run, SwarmEventKind.Started, DescribeSetup(run, projects.Count));
			await _db.SaveChangesAsync(cancellationToken);
			_logger.LogInformation("Started swarm {RunId} over {Count} project(s): {Name}", run.Id, projectIds.Count, run.Name);
			_planning.Wake();
			return run;
		}
		finally
		{
			Gate.Release();
		}
	}

	public async Task PauseAsync(Guid runId, CancellationToken cancellationToken = default)
	{
		await Gate.WaitAsync(cancellationToken);
		try
		{
			var run = await _db.SwarmRuns.FirstOrDefaultAsync(r => r.Id == runId, cancellationToken)
				?? throw new InvalidOperationException("Swarm not found.");
			if (run.Status != SwarmRunStatus.Running)
			{
				throw new InvalidOperationException("Only a running swarm can be paused.");
			}

			run.Status = SwarmRunStatus.Paused;
			run.StatusMessage = "Paused. Agents already working finish; no new ones start.";
			LogEvent(run, SwarmEventKind.Paused, "Paused by you. Agents already working finish.");
			_planning.CancelRun(runId);
			await _db.SaveChangesAsync(cancellationToken);
		}
		finally
		{
			Gate.Release();
		}
	}

	public async Task ResumeAsync(Guid runId, CancellationToken cancellationToken = default)
	{
		await Gate.WaitAsync(cancellationToken);
		try
		{
			var run = await _db.SwarmRuns.FirstOrDefaultAsync(r => r.Id == runId, cancellationToken)
				?? throw new InvalidOperationException("Swarm not found.");
			if (run.Status != SwarmRunStatus.Paused)
			{
				throw new InvalidOperationException("Only a paused swarm can be resumed.");
			}

			run.Status = SwarmRunStatus.Running;
			run.StatusMessage = null;
			// Failures before the pause were looked at by the owner; start counting afresh.
			run.ConsecutiveFailures = 0;
			LogEvent(run, SwarmEventKind.Resumed, "Resumed by you.");
			await _db.SaveChangesAsync(cancellationToken);
			_planning.Wake();
		}
		finally
		{
			Gate.Release();
		}
	}

	public async Task StopAsync(Guid runId, bool now = false, CancellationToken cancellationToken = default)
	{
		await Gate.WaitAsync(cancellationToken);
		try
		{
			var run = await LoadRunAsync(runId, CancellationToken.None)
				?? throw new InvalidOperationException("Swarm not found.");
			await StopCoreAsync(run, now ? OwnerStopNowReason : OwnerStopReason, now, CancellationToken.None);
		}
		finally
		{
			Gate.Release();
		}
	}

	public async Task<int> StopAllAsync(bool now = false, CancellationToken cancellationToken = default)
	{
		await Gate.WaitAsync(cancellationToken);
		try
		{
			var runIds = await _db.SwarmRuns.AsNoTracking()
				.Where(r => ActiveStatuses.Contains(r.Status))
				.Select(r => r.Id)
				.ToListAsync(CancellationToken.None);
			foreach (var runId in runIds)
			{
				var run = await LoadRunAsync(runId, CancellationToken.None);
				if (run != null)
				{
					await StopCoreAsync(run, now ? OwnerStopNowReason : OwnerStopReason, now, CancellationToken.None);
				}
			}

			return runIds.Count;
		}
		finally
		{
			Gate.Release();
		}
	}

	/// <summary>
	/// Marks the swarm Stopping first, so from that moment no tick starts another agent whatever
	/// happens next, then cancels the agents still queued (and, with <paramref name="cancelWorking"/>,
	/// the ones working) and its planning. It finishes as Stopped once its last agent is done. None
	/// of it follows the caller's token: a stop asked for from a phone that loses its connection
	/// still happens in full.
	/// </summary>
	private async Task StopCoreAsync(SwarmRun run, string reason, bool cancelWorking, CancellationToken cancellationToken)
	{
		if (!run.IsActive)
		{
			return;
		}

		run.StopReason = Truncate(reason, SwarmLimits.MessageMaxLength);
		run.Status = SwarmRunStatus.Stopping;
		run.StatusMessage = null;
		LogEvent(run, SwarmEventKind.Stopping, reason);
		await _db.SaveChangesAsync(CancellationToken.None);
		_planning.CancelRun(run.Id);

		var workingJobIds = run.Agents
			.Where(a => a.Outcome == SwarmAgentOutcome.Working && a.JobId.HasValue)
			.Select(a => a.JobId!.Value)
			.ToList();
		try
		{
			var statuses = await _db.Jobs.AsNoTracking()
				.Where(j => workingJobIds.Contains(j.Id))
				.Select(j => new { j.Id, j.Status })
				.ToListAsync(CancellationToken.None);
			// A finished job can still be counted as working while a merge brings its work in; the
			// merge is left to finish, since it only saves work already done.
			foreach (var job in statuses.Where(job => !FinishedJobStatuses.Contains(job.Status)
				&& (cancelWorking || job.Status is JobStatus.New or JobStatus.Pending)))
			{
				try
				{
					await _jobs.RequestCancellationAsync(job.Id, CancellationToken.None);
				}
				catch (Exception ex)
				{
					_logger.LogWarning(ex, "Couldn't cancel swarm agent job {JobId}", job.Id);
				}
			}

			await SyncAgentsAsync(run, CancellationToken.None);
			FinishIfIdle(run, SwarmRunStatus.Stopped);
			await _db.SaveChangesAsync(CancellationToken.None);
		}
		catch (Exception ex)
		{
			// The swarm is already Stopping; the next tick finishes it once its agents are done.
			_logger.LogWarning(ex, "Swarm {RunId} is stopping, but tidying up its agents failed", run.Id);
		}
	}

	internal const string OwnerStopReason = "Stopped by you.";
	internal const string OwnerStopNowReason = "Stopped by you, along with its working agents.";

	private static bool IsOwnerStop(string? reason) => reason is OwnerStopReason or OwnerStopNowReason;

	#endregion

	#region Reading

	public async Task<SwarmRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
	{
		var run = await _db.SwarmRuns.AsNoTracking()
			.Include(r => r.Projects)
			.Include(r => r.Agents)
			.AsSplitQuery()
			.FirstOrDefaultAsync(r => r.Id == runId, cancellationToken);
		if (run != null)
		{
			await FillRunDetailsAsync([run], cancellationToken);
		}

		return run;
	}

	internal async Task<List<Guid>> GetActiveRunIdsAsync(CancellationToken cancellationToken) =>
		await _db.SwarmRuns.AsNoTracking()
			.Where(r => ActiveStatuses.Contains(r.Status))
			.OrderBy(r => r.CreatedAt)
			.Select(r => r.Id)
			.ToListAsync(cancellationToken);

	private Task<SwarmRun?> LoadRunAsync(Guid runId, CancellationToken cancellationToken) =>
		_db.SwarmRuns
			.Include(r => r.Projects)
			.Include(r => r.Agents)
			.AsSplitQuery()
			.FirstOrDefaultAsync(r => r.Id == runId, cancellationToken);

	/// <summary>
	/// Project names for each swarm, and where each working agent's job stands and what it is doing.
	/// With <paramref name="everyAgent"/>, what every agent's job did too, for the run page.
	/// </summary>
	private async Task FillRunDetailsAsync(IReadOnlyCollection<SwarmRun> runs, CancellationToken cancellationToken, bool everyAgent = false)
	{
		var projectIds = runs.SelectMany(r => r.Projects).Select(p => p.ProjectId).Distinct().ToList();
		var names = await _db.Projects.AsNoTracking()
			.Where(p => projectIds.Contains(p.Id))
			.ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);
		var jobIds = runs.SelectMany(r => r.Agents)
			.Where(a => a.JobId.HasValue && (everyAgent || a.Outcome == SwarmAgentOutcome.Working))
			.Select(a => a.JobId!.Value)
			.ToList();
		var jobs = jobIds.Count == 0
			? []
			: await _db.Jobs.AsNoTracking()
				.Where(j => jobIds.Contains(j.Id))
				.Select(j => new { j.Id, j.Status, j.StartedAt, j.CurrentActivity, j.SessionSummary, j.GitCommitHash, j.ChangedFilesCount, j.ErrorMessage })
				.ToDictionaryAsync(j => j.Id, cancellationToken);
		var headlines = await JobActivityHeadlines.DescribeAsync(
			_db,
			_services?.GetService(typeof(JobProcessingService)) as JobProcessingService,
			jobs.Values.Where(j => j.Status is JobStatus.Started or JobStatus.Planning or JobStatus.Processing).Select(j => j.Id),
			cancellationToken);

		foreach (var run in runs)
		{
			foreach (var project in run.Projects)
			{
				project.ProjectName = names.GetValueOrDefault(project.ProjectId) ?? "Removed project";
			}

			var merges = run.Agents.Count == 0
				? []
				: await LoadMergeJobsAsync(run, run.Agents.Where(a => a.JobId.HasValue).Select(a => a.JobId!.Value).ToList(), cancellationToken);
			foreach (var agent in run.Agents)
			{
				agent.ProjectName = names.GetValueOrDefault(agent.ProjectId);
				if (agent.JobId is not Guid jobId)
				{
					continue;
				}

				if (merges.TryGetValue(jobId, out var merge))
				{
					agent.MergeJobId = merge.Id;
					agent.MergeJobStatus = merge.Status;
				}

				if (!jobs.TryGetValue(jobId, out var job))
				{
					continue;
				}

				agent.JobStatus = job.Status;
				agent.JobStartedAt = job.StartedAt;
				agent.Summary = FirstLine(job.SessionSummary);
				agent.CommitHash = job.GitCommitHash;
				agent.ChangedFiles = job.ChangedFilesCount;
				agent.Notice = string.IsNullOrWhiteSpace(job.ErrorMessage) ? null : Truncate(job.ErrorMessage.Trim(), NoticeLength);
				if (headlines.TryGetValue(jobId, out var headline))
				{
					agent.Activity = headline.Text;
					agent.ActivityProgress = headline.Progress;
				}
				else if (agent.Outcome == SwarmAgentOutcome.Working && !string.IsNullOrWhiteSpace(job.CurrentActivity))
				{
					agent.Activity = FirstLine(job.CurrentActivity);
				}
			}

			run.Agents = run.Agents.OrderByDescending(a => a.StartedAt).ToList();
		}
	}

	#endregion

	#region Helpers

	private async Task<HashSet<Guid>> GetAutoPilotProjectIdsAsync(CancellationToken cancellationToken)
	{
		var ids = await _db.IterationLoops.AsNoTracking()
			.Where(l => l.Status == IterationLoopStatus.Running
				|| l.Status == IterationLoopStatus.Paused
				|| l.Status == IterationLoopStatus.Stopping)
			.Select(l => l.ProjectId)
			.ToListAsync(cancellationToken);
		return ids.ToHashSet();
	}

	/// <summary>Marks the swarm finished once no agent is working and no planning is under way.</summary>
	private void FinishIfIdle(SwarmRun run, SwarmRunStatus finalStatus)
	{
		if (run.AgentsWorking > 0 || run.Projects.Any(rp => _planning.IsPlanning(rp.Id)))
		{
			return;
		}

		run.Status = finalStatus;
		run.FinishedAt = DateTime.UtcNow;
		run.StatusMessage = null;
		foreach (var project in run.Projects)
		{
			project.Note = null;
		}

		var failed = run.AgentsFailed > 0 ? $", {run.AgentsFailed} failed" : "";
		LogEvent(run, SwarmEventKind.Finished, $"{run.AgentsSucceeded} landed{failed}. {run.StopReason}".TrimEnd());
	}

	/// <summary>The settings a swarm started with, in a sentence, for the first line of its log.</summary>
	internal static string DescribeSetup(SwarmRun run, int projectCount)
	{
		var where = projectCount == 1 ? "" : $" in each of {projectCount} projects";
		var refill = run.Refill switch
		{
			SwarmRefillMode.ProviderPlans => "the coding provider plans more toward the goal",
			SwarmRefillMode.LeadSuggests => "the Lead suggests more, for your approval",
			_ => "the swarm finishes"
		};
		var polish = run.PolishEvery > 0 ? $" A polish pass follows every {run.PolishEvery} changes." : "";
		return $"Up to {run.AgentsPerProject} agent{(run.AgentsPerProject == 1 ? "" : "s")} at a time{where}, {run.MaxAgents} in all. " +
			$"When the backlog runs out, {refill}.{polish}";
	}

	private async Task NotifyFinishedAsync(SwarmRun run, CancellationToken cancellationToken)
	{
		try
		{
			var push = _services?.GetService(typeof(PushNotificationService)) as PushNotificationService;
			if (push == null)
			{
				return;
			}

			var landed = $"{run.AgentsSucceeded} change{(run.AgentsSucceeded == 1 ? "" : "s")} landed";
			var failed = run.AgentsFailed > 0 ? $", {run.AgentsFailed} failed" : "";
			var reason = string.IsNullOrWhiteSpace(run.StopReason) ? "" : $" {run.StopReason}";
			await push.SendAsync(
				run.AgentsFailed > run.AgentsSucceeded ? JobPushEvent.Failed : JobPushEvent.Completed,
				new PushMessage($"Swarm finished: {run.Name}", $"{landed}{failed}.{reason}", "/swarm", $"swarm-{run.Id}"),
				cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogDebug(ex, "Couldn't send the push for swarm {RunId}", run.Id);
		}
	}

	internal static string BuildName(string? requested, string? goal, IReadOnlyList<string> projectNames)
	{
		if (!string.IsNullOrWhiteSpace(requested))
		{
			return Truncate(requested.Trim(), SwarmLimits.NameMaxLength);
		}

		if (!string.IsNullOrWhiteSpace(goal))
		{
			var firstLine = goal.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? goal;
			return Truncate(firstLine, 80);
		}

		return projectNames.Count switch
		{
			0 => "Swarm",
			1 => projectNames[0],
			2 => $"{projectNames[0]} and {projectNames[1]}",
			_ => $"{projectNames[0]} and {projectNames.Count - 1} more"
		};
	}

	internal static string Truncate(string value, int maxLength) =>
		value.Length <= maxLength ? value : value[..(maxLength - 1)].TrimEnd() + "…";

	#endregion
}

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class SwarmServiceTests : IDisposable
{
	/// <summary>
	/// A database file of the test's own, opened on a connection per scope: planning rounds write
	/// from their own scope while a tick runs, and one connection shared between threads isn't safe.
	/// </summary>
	private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"vibeswarm-swarm-tests-{Guid.NewGuid():N}.db");
	private readonly ServiceProvider _root;
	private readonly PlanScript _plans = new();

	public SwarmServiceTests()
	{
		var connectionString = new SqliteConnectionStringBuilder
		{
			DataSource = _databasePath,
			Pooling = false,
			DefaultTimeout = 30
		}.ToString();

		var services = new ServiceCollection();
		services.AddLogging();
		services.AddDbContext<VibeSwarmDbContext>(options => options.UseSqlite(connectionString));
		services.AddSingleton(_plans);
		services.AddScoped<IIdeaService>(sp => new FakeSwarmIdeaService(sp.GetRequiredService<VibeSwarmDbContext>(), sp.GetRequiredService<PlanScript>()));
		services.AddSingleton<SwarmPlanningQueue>();
		_root = services.BuildServiceProvider();

		using var scope = _root.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>();
		db.Database.EnsureCreated();
		// Readers don't block the writer, as with the real databases.
		db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
	}

	[Fact]
	public async Task Start_RefusesNoProjects_AndProjectsBusyElsewhere()
	{
		using var h = await CreateHarnessAsync();
		await Assert.ThrowsAsync<InvalidOperationException>(() => h.Service.StartAsync(new SwarmRunRequest()));

		h.Db.IterationLoops.Add(new IterationLoop { ProjectId = h.Project.Id, Status = IterationLoopStatus.Running });
		await h.Db.SaveChangesAsync();
		var autoPilot = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Service.StartAsync(Request(h.Project.Id)));
		Assert.Contains("Auto-pilot", autoPilot.Message);

		var other = await h.AddProjectAsync("Other");
		await h.Service.StartAsync(Request(other.Id));
		var again = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Service.StartAsync(Request(other.Id)));
		Assert.Contains("already part of a running swarm", again.Message);
	}

	[Fact]
	public async Task Tick_StartsAgentsPerProject_InOneGroup_AndKeepsToTheBudget()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One", "Two", "Three", "Four");
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.AgentsPerProject = 3; r.MaxAgents = 3; }));

		await h.TickAsync(run.Id);

		var jobs = await h.Db.Jobs.AsNoTracking().ToListAsync();
		Assert.Equal(3, jobs.Count);
		var group = await h.Db.SwarmRunProjects.AsNoTracking().Select(p => p.AgentGroupId).SingleAsync();
		Assert.All(jobs, job => Assert.Equal(group, job.SwarmId));
		Assert.Equal(3, (await h.ReloadAsync(run.Id)).AgentsStarted);

		// The budget is spent: finishing the agents completes the swarm without starting the fourth idea.
		await h.FinishJobsAsync(JobStatus.Completed);
		await h.TickAsync(run.Id);

		var finished = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Completed, finished.Status);
		Assert.Equal(3, finished.AgentsSucceeded);
		Assert.Equal(3, await h.Db.Jobs.CountAsync());
		Assert.Contains("budget", finished.StopReason);
	}

	[Fact]
	public async Task Tick_LetsOtherQueuedJobsInTheProjectGoFirst()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One");
		h.Db.Jobs.Add(new Job { ProjectId = h.Project.Id, ProviderId = h.Provider.Id, Title = "Merge", GoalPrompt = "Merge", Status = JobStatus.New });
		await h.Db.SaveChangesAsync();
		var run = await h.Service.StartAsync(Request(h.Project.Id));

		await h.TickAsync(run.Id);

		Assert.Equal(1, await h.Db.Jobs.CountAsync());
		var project = await h.Db.SwarmRunProjects.AsNoTracking().SingleAsync();
		Assert.Contains("other jobs", project.Note);
	}

	[Fact]
	public async Task Tick_HoldsNewAgents_WhileUsageIsAboveTheCeiling()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One");
		var summary = new ProviderUsageSummary { ProviderId = h.Provider.Id, LimitType = UsageLimitType.SessionLimit };
		summary.LimitWindows =
		[
			new UsageLimitWindow { Scope = UsageLimitWindowScope.Weekly, LimitType = UsageLimitType.SessionLimit, CurrentUsage = 85, MaxUsage = 100, ResetTime = DateTime.UtcNow.AddDays(2) }
		];
		h.Db.ProviderUsageSummaries.Add(summary);
		await h.Db.SaveChangesAsync();
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => r.UsageCeilingPercent = 80));

		await h.TickAsync(run.Id);

		Assert.Equal(0, await h.Db.Jobs.CountAsync());
		var held = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Running, held.Status);
		Assert.Contains("80% ceiling", held.StatusMessage);
	}

	[Fact]
	public async Task Tick_StopsAfterFailuresInARow_AndNeverRetriesAnIdea()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One", "Two", "Three");
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.AgentsPerProject = 2; r.MaxConsecutiveFailures = 2; }));

		await h.TickAsync(run.Id);
		await h.FinishJobsAsync(JobStatus.Failed, resetIdeas: true);
		await h.TickAsync(run.Id);

		var stopped = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Stopped, stopped.Status);
		Assert.Contains("failed in a row", stopped.StopReason);
		Assert.Equal(2, await h.Db.Jobs.CountAsync());
		Assert.Equal(2, h.Ideas.Converted.Distinct().Count());
	}

	[Fact]
	public async Task Tick_PolishesAfterEnoughChanges_OnceTheProjectIsIdle()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One", "Two", "Three");
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.AgentsPerProject = 2; r.PolishEvery = 2; }));

		await h.TickAsync(run.Id);
		await h.FinishJobsAsync(JobStatus.Completed);
		await h.TickAsync(run.Id);

		var polish = await h.Db.Jobs.AsNoTracking().SingleAsync(j => j.Tags == SwarmPrompts.PolishJobTag);
		Assert.Contains("One", polish.GoalPrompt);
		Assert.Contains("Two", polish.GoalPrompt);
		// The third idea waits until the polish pass is done.
		Assert.Equal(3, await h.Db.Jobs.CountAsync());
	}

	[Fact]
	public async Task Tick_WhenTheBacklogRunsDry_PlansMoreWithTheProvider_ThenFinishesWhenThereIsNothingLeft()
	{
		using var h = await CreateHarnessAsync();
		_plans.Batches.Enqueue(["Planned A", "Planned B"]);
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.Goal = "Ship CSV export"; r.AgentsPerProject = 2; r.Refill = SwarmRefillMode.ProviderPlans; }));

		await h.TickAsync(run.Id);
		await h.WaitForPlanningAsync(run);
		var request = Assert.Single(_plans.Requests);
		Assert.False(request.UseInference);
		Assert.Equal(h.Provider.Id, request.ProviderId);
		Assert.Equal("Ship CSV export", request.Focus);

		await h.TickAsync(run.Id);
		Assert.Equal(2, await h.Db.Jobs.CountAsync());

		// Two planning rounds that find nothing: the goal looks met and the swarm completes.
		await h.FinishJobsAsync(JobStatus.Completed);
		for (var round = 0; round < SwarmLimits.MaxPlanMisses; round++)
		{
			await h.TickAsync(run.Id);
			await h.WaitForPlanningAsync(run);
			await h.Db.SwarmRunProjects.Where(p => p.SwarmRunId == run.Id)
				.ExecuteUpdateAsync(s => s.SetProperty(p => p.LastPlannedAt, DateTime.UtcNow.AddHours(-1)));
		}

		await h.TickAsync(run.Id);
		var done = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Completed, done.Status);
		Assert.Contains("goal looks met", done.StopReason);
	}

	[Fact]
	public async Task Tick_TreatsAFailedPlanningRoundAsAnOutage_NotAsTheGoalBeingMet()
	{
		using var h = await CreateHarnessAsync();
		_plans.FailuresLeft = SwarmLimits.MaxPlanFailures;
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.Goal = "Ship CSV export"; r.Refill = SwarmRefillMode.ProviderPlans; }));

		await h.TickAsync(run.Id);
		await h.WaitForPlanningAsync(run);
		var project = await h.Db.SwarmRunProjects.AsNoTracking().SingleAsync();
		Assert.Equal(1, project.PlanFailures);
		Assert.Equal(0, project.PlanMisses);
		Assert.Contains("Copilot is down", project.Note);

		// It backs off rather than asking again straight away.
		await h.TickAsync(run.Id);
		Assert.Single(_plans.Requests);

		for (var round = 1; round < SwarmLimits.MaxPlanFailures; round++)
		{
			await h.Db.SwarmRunProjects.ExecuteUpdateAsync(s => s.SetProperty(p => p.LastPlannedAt, DateTime.UtcNow.AddHours(-1)));
			await h.TickAsync(run.Id);
			await h.WaitForPlanningAsync(run);
		}

		await h.TickAsync(run.Id);
		var stopped = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Completed, stopped.Status);
		Assert.Contains("Planning kept failing", stopped.StopReason);
		Assert.Contains("Copilot is down", stopped.StopReason);
		Assert.DoesNotContain("goal looks met", stopped.StopReason);
	}

	[Fact]
	public async Task Tick_AskTheLead_WithNoLead_PlansTowardTheGoalWithTheProvider_InsteadOfFinishing()
	{
		using var h = await CreateHarnessAsync();
		_plans.Batches.Enqueue(["Planned A", "Planned B"]);
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.Goal = "Pick better stocks"; r.AgentsPerProject = 2; r.Refill = SwarmRefillMode.LeadSuggests; }));

		// No ideas and no Lead: the first tick plans with the provider rather than calling the backlog done.
		await h.TickAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Running, (await h.ReloadAsync(run.Id)).Status);
		await h.WaitForPlanningAsync(run);
		var request = Assert.Single(_plans.Requests);
		Assert.Equal(h.Provider.Id, request.ProviderId);
		Assert.Equal("Pick better stocks", request.Focus);

		await h.TickAsync(run.Id);
		Assert.Equal(2, await h.Db.Jobs.CountAsync());

		await h.FinishJobsAsync(JobStatus.Completed);
		for (var round = 0; round < SwarmLimits.MaxPlanMisses; round++)
		{
			await h.TickAsync(run.Id);
			await h.WaitForPlanningAsync(run);
			await h.Db.SwarmRunProjects.Where(p => p.SwarmRunId == run.Id)
				.ExecuteUpdateAsync(s => s.SetProperty(p => p.LastPlannedAt, DateTime.UtcNow.AddHours(-1)));
		}

		await h.TickAsync(run.Id);
		var done = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Completed, done.Status);
		Assert.Contains("goal looks met", done.StopReason);
	}

	[Fact]
	public async Task Tick_AskTheLead_WhenTheLeadCantBeAsked_PlansWithTheProvider_AndKeepsPlanning()
	{
		using var h = await CreateHarnessAsync();
		await h.Db.Projects.Where(p => p.Id == h.Project.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.LeadProviderId, h.Provider.Id));
		h.Lead = new FakeSwarmLead { Starts = false };
		_plans.Batches.Enqueue(["Planned A"]);
		_plans.Batches.Enqueue(["Planned B"]);
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.Goal = "Pick better stocks"; r.Refill = SwarmRefillMode.LeadSuggests; }));

		await h.TickAsync(run.Id);
		await h.WaitForPlanningAsync(run);
		Assert.Equal(1, h.Lead.Asked);
		Assert.Single(_plans.Requests);

		await h.TickAsync(run.Id);
		await h.FinishJobsAsync(JobStatus.Completed);

		// The Lead was asked once; once it couldn't be, the provider keeps planning for the rest of the run.
		await h.TickAsync(run.Id);
		await h.WaitForPlanningAsync(run);
		Assert.Equal(1, h.Lead.Asked);
		Assert.Equal(2, _plans.Requests.Count);
		Assert.Equal(SwarmRunStatus.Running, (await h.ReloadAsync(run.Id)).Status);
	}

	[Fact]
	public async Task Tick_SaysWhy_WhenASwarmFinishesWithoutStartingAnAgent()
	{
		using var h = await CreateHarnessAsync();
		var run = await h.Service.StartAsync(Request(h.Project.Id));

		await h.TickAsync(run.Id);

		var done = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Completed, done.Status);
		Assert.Equal("Finished without starting an agent. Backlog done.", done.StopReason);
	}

	[Fact]
	public async Task Tick_AdoptsAnAgentJobThatHasNoRow()
	{
		using var h = await CreateHarnessAsync();
		var run = await h.Service.StartAsync(Request(h.Project.Id));
		var group = run.Projects.Single().AgentGroupId;
		h.Db.Jobs.Add(new Job { ProjectId = h.Project.Id, ProviderId = h.Provider.Id, Title = "Orphan", GoalPrompt = "Orphan", SwarmId = group, Status = JobStatus.Processing });
		await h.Db.SaveChangesAsync();

		await h.TickAsync(run.Id);

		var agent = await h.Db.SwarmRunAgents.AsNoTracking().SingleAsync();
		Assert.Equal("Orphan", agent.Title);
		Assert.Equal(SwarmAgentOutcome.Working, agent.Outcome);
		Assert.Equal(SwarmRunStatus.Running, (await h.ReloadAsync(run.Id)).Status);
	}

	[Fact]
	public async Task Stop_CancelsQueuedAgents_AndFinishesOnceNoneWork()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One", "Two");
		var run = await h.Service.StartAsync(Request(h.Project.Id));
		await h.TickAsync(run.Id);

		await h.StopAsync(run.Id);

		Assert.Equal(2, h.Jobs.Cancelled.Count);
		var stopped = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Stopped, stopped.Status);
		Assert.Equal(SwarmService.OwnerStopReason, stopped.StopReason);
	}

	[Fact]
	public async Task Stop_HoldsEvenWhenCancellingItsAgentsFails_SoNoNewAgentStarts()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One", "Two", "Three");
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => r.AgentsPerProject = 1));
		await h.TickAsync(run.Id);
		h.Jobs.FailCancellations = true;

		await h.StopAsync(run.Id, now: true);

		Assert.Equal(SwarmRunStatus.Stopping, (await h.ReloadAsync(run.Id)).Status);
		await h.FinishJobsAsync(JobStatus.Completed);
		await h.TickAsync(run.Id);
		Assert.Equal(1, await h.Db.Jobs.CountAsync());
		Assert.Equal(SwarmRunStatus.Stopped, (await h.ReloadAsync(run.Id)).Status);
	}

	[Fact]
	public async Task Tick_ReturnsTheIdeaOfAnAgentCancelledMidRunToTheBacklog()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One");
		var run = await h.Service.StartAsync(Request(h.Project.Id));
		await h.TickAsync(run.Id);

		// Cancelled while working: nothing else unlinks the idea from its job.
		await h.FinishJobsAsync(JobStatus.Cancelled);
		await h.TickAsync(run.Id);

		var idea = await h.Db.Ideas.AsNoTracking().SingleAsync();
		Assert.Null(idea.JobId);
		Assert.False(idea.IsProcessing);
	}

	[Fact]
	public async Task Stop_LeavesRunningAgentsToFinish_UnlessStoppedNow()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One");
		var run = await h.Service.StartAsync(Request(h.Project.Id));
		await h.TickAsync(run.Id);
		await h.Db.Jobs.ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, JobStatus.Processing));

		await h.StopAsync(run.Id);
		Assert.Empty(h.Jobs.Cancelled);
		Assert.Equal(SwarmRunStatus.Stopping, (await h.ReloadAsync(run.Id)).Status);

		await h.StopAsync(run.Id, now: true);
		Assert.Single(h.Jobs.Cancelled);
	}

	[Fact]
	public async Task Overview_ShowsEachProjectsWork_AndUsageWithThePerAgentEstimate()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One", "Two");
		h.Db.Ideas.Add(new Idea { ProjectId = h.Project.Id, Description = "Suggested", NeedsApproval = true, Source = IdeaSource.Lead });
		var summary = new ProviderUsageSummary { ProviderId = h.Provider.Id, LimitType = UsageLimitType.SessionLimit };
		summary.LimitWindows =
		[
			new UsageLimitWindow { Scope = UsageLimitWindowScope.Session, LimitType = UsageLimitType.SessionLimit, CurrentUsage = 40, MaxUsage = 100, ResetTime = DateTime.UtcNow.AddHours(2) }
		];
		h.Db.ProviderUsageSummaries.Add(summary);
		await h.Db.SaveChangesAsync();

		var overview = await h.Service.GetOverviewAsync();

		var project = Assert.Single(overview.Projects);
		Assert.Equal(2, project.ReadyIdeas);
		Assert.Equal(1, project.Suggestions);
		var usage = Assert.Single(overview.Usage);
		Assert.Equal(40, usage.PercentUsed);
		Assert.Equal("Copilot", usage.ProviderName);
	}

	[Theory]
	[InlineData(JobStatus.Completed, null, 3, false, SwarmAgentOutcome.Succeeded)]
	[InlineData(JobStatus.Completed, false, 3, false, SwarmAgentOutcome.Failed)]
	[InlineData(JobStatus.Completed, true, 0, false, SwarmAgentOutcome.NoChange)]
	[InlineData(JobStatus.Failed, null, null, true, SwarmAgentOutcome.Interrupted)]
	[InlineData(JobStatus.Failed, null, null, false, SwarmAgentOutcome.Failed)]
	[InlineData(JobStatus.Cancelled, null, null, false, SwarmAgentOutcome.Interrupted)]
	public void ClassifyOutcome_CountsOnlyRealFailuresAgainstTheSwarm(JobStatus status, bool? verified, int? changed, bool usageLimited, SwarmAgentOutcome expected)
		=> Assert.Equal(expected, SwarmService.ClassifyOutcome(status, verified, changed, "boom", usageLimited));

	[Fact]
	public void CountTrailingFailures_StopsAtTheLastSuccess_AndIgnoresNeutralOutcomes()
	{
		var now = DateTime.UtcNow;
		var agents = new[]
		{
			new SwarmRunAgent { Outcome = SwarmAgentOutcome.Failed, FinishedAt = now.AddMinutes(-5) },
			new SwarmRunAgent { Outcome = SwarmAgentOutcome.Succeeded, FinishedAt = now.AddMinutes(-4) },
			new SwarmRunAgent { Outcome = SwarmAgentOutcome.Failed, FinishedAt = now.AddMinutes(-3) },
			new SwarmRunAgent { Outcome = SwarmAgentOutcome.Interrupted, FinishedAt = now.AddMinutes(-2) },
			new SwarmRunAgent { Outcome = SwarmAgentOutcome.Failed, FinishedAt = now.AddMinutes(-1) },
		};

		Assert.Equal(2, SwarmService.CountTrailingFailures(agents));
	}

	[Fact]
	public async Task Tick_BriefsEachAgentOnTheGoal_ItsTeammates_AndWhatLanded()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "Add volume filter", "Rank by relative strength");
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.Goal = "Pick better stocks"; r.AgentsPerProject = 2; }));

		await h.TickAsync(run.Id);

		// Started in the same tick, each knows about the other.
		var first = h.Ideas.Briefs["Add volume filter"]!;
		Assert.Contains("Pick better stocks", first);
		Assert.Contains("Teammates working right now", first);
		Assert.Contains("- Rank by relative strength", first);
		var second = h.Ideas.Briefs["Rank by relative strength"]!;
		Assert.Contains("Teammates working right now", second);
		Assert.Contains("- Add volume filter", second);

		await h.FinishJobsAsync(JobStatus.Completed);
		await h.AddIdeasAsync(h.Project.Id, "Add sector caps");
		await h.TickAsync(run.Id);

		var third = h.Ideas.Briefs["Add sector caps"]!;
		Assert.Contains("Already landed in this swarm", third);
		Assert.Contains("- Rank by relative strength", third);
		Assert.DoesNotContain("Teammates", third);
	}

	[Fact]
	public async Task Tick_PlansAroundWhatAgentsAreBuilding_AndNoMoreThanTheBudgetLeaves()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "Add volume filter");
		_plans.Batches.Enqueue(["Add sector caps"]);
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => { r.Goal = "Pick better stocks"; r.AgentsPerProject = 2; r.MaxAgents = 2; r.Refill = SwarmRefillMode.ProviderPlans; }));

		// The first tick starts the backlog's idea; the next plans more beside it.
		await h.TickAsync(run.Id);
		await h.TickAsync(run.Id);
		await h.WaitForPlanningAsync(run);

		var request = Assert.Single(_plans.Requests);
		Assert.Equal(1, request.IdeaCount);
		Assert.Contains("building these right now", request.AdditionalContext);
		Assert.Contains("- Add volume filter", request.AdditionalContext);

		var log = await h.Db.SwarmRunEvents.AsNoTracking().Where(e => e.SwarmRunId == run.Id).ToListAsync();
		Assert.Contains(log, e => e.Kind == SwarmEventKind.Started);
		Assert.Contains(log, e => e.Kind == SwarmEventKind.AgentStarted && e.Message == "Add volume filter" && e.JobId != null);
		Assert.Contains(log, e => e.Kind == SwarmEventKind.Planning && e.Message.Contains("clear of the 1 being built now"));
		var planned = Assert.Single(log, e => e.Kind == SwarmEventKind.Planned);
		Assert.Contains("- Add sector caps", planned.Detail);
	}

	[Fact]
	public async Task Tick_KeepsAnAgentWorking_UntilTheMergeOfItsOverlappingWorkEnds()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "Add volume filter");
		var run = await h.Service.StartAsync(Request(h.Project.Id));
		await h.TickAsync(run.Id);

		var member = await h.Db.Jobs.SingleAsync();
		member.Status = JobStatus.Completed;
		member.CompletedAt = DateTime.UtcNow;
		member.ChangedFilesCount = 3;
		member.SessionSummary = "Add a volume filter to the screener";
		var merge = new Job
		{
			ProjectId = h.Project.Id,
			ProviderId = h.Provider.Id,
			Title = "Merge an agent's work",
			GoalPrompt = "Merge",
			MergeFromBranch = $"vibeswarm/swarm/{member.Id.ToString("N")[..8]}-20261216211804",
			ParentJobId = member.Id,
			Status = JobStatus.New
		};
		h.Db.Jobs.Add(merge);
		h.Db.ProviderUsageRecords.Add(new ProviderUsageRecord { ProviderId = h.Provider.Id, JobId = merge.Id, CostUsd = 0.5m });
		await h.Db.SaveChangesAsync();

		await h.TickAsync(run.Id);

		var merging = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Running, merging.Status);
		Assert.Equal(0, merging.AgentsSucceeded);
		Assert.Equal(0.5m, merging.CostUsd);
		Assert.Equal(SwarmAgentOutcome.Working, (await h.Db.SwarmRunAgents.AsNoTracking().SingleAsync()).Outcome);
		Assert.Contains("Merging", (await h.Db.SwarmRunProjects.AsNoTracking().SingleAsync()).Note);
		var detail = await h.Service.GetDetailAsync(run.Id);
		Assert.Equal(merge.Id, Assert.Single(detail!.Run.Agents).MergeJobId);
		Assert.Contains(detail.Events, e => e.Kind == SwarmEventKind.Overlapped && e.JobId == merge.Id);

		// Another tick while the merge runs doesn't log the overlap again.
		await h.TickAsync(run.Id);
		Assert.Equal(1, await h.Db.SwarmRunEvents.CountAsync(e => e.Kind == SwarmEventKind.Overlapped));

		await h.Db.Jobs.Where(j => j.Id == merge.Id).ExecuteUpdateAsync(s => s
			.SetProperty(j => j.Status, JobStatus.Completed)
			.SetProperty(j => j.CompletedAt, DateTime.UtcNow));
		await h.TickAsync(run.Id);

		var finished = await h.ReloadAsync(run.Id);
		Assert.Equal(SwarmRunStatus.Completed, finished.Status);
		Assert.Equal(1, finished.AgentsSucceeded);
		var log = await h.Db.SwarmRunEvents.AsNoTracking().Where(e => e.SwarmRunId == run.Id).ToListAsync();
		var landed = Assert.Single(log, e => e.Kind == SwarmEventKind.Landed);
		Assert.Equal("Add a volume filter to the screener", landed.Message);
		Assert.Contains("Merged in", landed.Detail);
		Assert.Contains(log, e => e.Kind == SwarmEventKind.Finished && e.Message.StartsWith("1 landed", StringComparison.Ordinal));
	}

	[Fact]
	public async Task GetDetail_ListsWhatComesNext_AndWhatEachAgentDid()
	{
		using var h = await CreateHarnessAsync();
		await h.AddIdeasAsync(h.Project.Id, "One", "Two", "Three");
		var run = await h.Service.StartAsync(Request(h.Project.Id, r => r.AgentsPerProject = 1));
		await h.TickAsync(run.Id);
		await h.Db.Jobs.ExecuteUpdateAsync(s => s
			.SetProperty(j => j.Status, JobStatus.Processing)
			.SetProperty(j => j.StartedAt, DateTime.UtcNow)
			.SetProperty(j => j.CurrentActivity, "Running tests"));

		var detail = await h.Service.GetDetailAsync(run.Id);

		Assert.NotNull(detail);
		Assert.Equal(["Two", "Three"], detail.UpNext.Select(i => i.Title));
		Assert.All(detail.UpNext, i => Assert.Equal(h.Project.Name, i.ProjectName));
		var agent = Assert.Single(detail.Run.Agents);
		Assert.Equal(JobStatus.Processing, agent.JobStatus);
		Assert.Equal("Running tests", agent.Activity);
		Assert.Equal(SwarmEventKind.AgentStarted, detail.Events[0].Kind);
		Assert.Equal(SwarmEventKind.Started, detail.Events[^1].Kind);
		Assert.Null(await h.Service.GetDetailAsync(Guid.NewGuid()));
	}

	[Fact]
	public async Task GetDetail_TellsTheStoryOfARunOlderThanTheLog_FromItsAgents()
	{
		using var h = await CreateHarnessAsync();
		var started = DateTime.UtcNow.AddHours(-2);
		var memberId = Guid.NewGuid();
		h.Db.Jobs.Add(new Job { Id = memberId, ProjectId = h.Project.Id, ProviderId = h.Provider.Id, Title = "Add filter", GoalPrompt = "Add filter", Status = JobStatus.Completed, SessionSummary = "Add a volume filter", ChangedFilesCount = 3, CreatedAt = started });
		var mergeId = Guid.NewGuid();
		h.Db.Jobs.Add(new Job { Id = mergeId, ProjectId = h.Project.Id, ProviderId = h.Provider.Id, Title = "Merge", GoalPrompt = "Merge", Status = JobStatus.Completed, MergeFromBranch = $"vibeswarm/swarm/{memberId.ToString("N")[..8]}-20261216211804", CreatedAt = started.AddMinutes(5) });
		var run = new SwarmRun
		{
			Name = "Old swarm",
			Status = SwarmRunStatus.Completed,
			CreatedAt = started,
			FinishedAt = started.AddMinutes(13),
			AgentsStarted = 1,
			AgentsSucceeded = 1,
			StopReason = "Used its budget of 1 agents.",
			Projects = [new SwarmRunProject { ProjectId = h.Project.Id }],
			Agents = [new SwarmRunAgent { ProjectId = h.Project.Id, JobId = memberId, Title = "Add filter", Outcome = SwarmAgentOutcome.Succeeded, StartedAt = started, FinishedAt = started.AddMinutes(4) }]
		};
		h.Db.SwarmRuns.Add(run);
		await h.Db.SaveChangesAsync();
		h.Db.ChangeTracker.Clear();

		var detail = await h.Service.GetDetailAsync(run.Id);

		Assert.NotNull(detail);
		Assert.Equal(mergeId, Assert.Single(detail.Run.Agents).MergeJobId);
		Assert.Equal(
			[SwarmEventKind.Finished, SwarmEventKind.Landed, SwarmEventKind.Overlapped, SwarmEventKind.AgentStarted, SwarmEventKind.Started],
			detail.Events.Select(e => e.Kind));
		Assert.Contains(detail.Events, e => e.Kind == SwarmEventKind.Landed && e.Message == "Add a volume filter");
		Assert.Contains(detail.Events, e => e.Kind == SwarmEventKind.Finished && e.Message.Contains("Used its budget"));
	}

	private static SwarmRunRequest Request(Guid projectId, Action<SwarmRunRequest>? configure = null)
	{
		var request = new SwarmRunRequest { ProjectIds = [projectId], PolishEvery = 0, Refill = SwarmRefillMode.BacklogOnly };
		configure?.Invoke(request);
		return request;
	}

	private async Task<Harness> CreateHarnessAsync()
	{
		var scope = _root.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>();
		var provider = new Provider { Id = Guid.NewGuid(), Name = "Copilot", Type = ProviderType.Copilot, ConnectionMode = ProviderConnectionMode.CLI, IsEnabled = true, IsDefault = true };
		db.Providers.Add(provider);
		await db.SaveChangesAsync();

		var harness = new Harness(scope, db, provider, _root.GetRequiredService<SwarmPlanningQueue>(), (FakeSwarmIdeaService)scope.ServiceProvider.GetRequiredService<IIdeaService>());
		harness.Project = await harness.AddProjectAsync("VibeSwarm");
		return harness;
	}

	public void Dispose()
	{
		_root.Dispose();
		foreach (var path in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
		{
			try
			{
				File.Delete(path);
			}
			catch (IOException)
			{
			}
		}
	}

	private sealed class Harness(IServiceScope scope, VibeSwarmDbContext db, Provider provider, SwarmPlanningQueue queue, FakeSwarmIdeaService ideas) : IDisposable
	{
		public VibeSwarmDbContext Db { get; } = db;
		public Provider Provider { get; } = provider;
		public Project Project { get; set; } = default!;
		public FakeSwarmIdeaService Ideas { get; } = ideas;
		public FakeSwarmJobService Jobs { get; } = new(db);
		public FakeSwarmLead? Lead { get; set; }

		public SwarmService Service => new(Db, Ideas, Jobs, new NoUsageService(), queue, NullLogger<SwarmService>.Instance, Lead);

		public async Task<Project> AddProjectAsync(string name)
		{
			var project = new Project
			{
				Id = Guid.NewGuid(),
				Name = name,
				WorkingPath = $"/tmp/{name}",
				ProviderSelections = [new ProjectProvider { ProviderId = Provider.Id, Priority = 1, IsEnabled = true }]
			};
			Db.Projects.Add(project);
			await Db.SaveChangesAsync();
			return project;
		}

		public async Task AddIdeasAsync(Guid projectId, params string[] descriptions)
		{
			for (var i = 0; i < descriptions.Length; i++)
			{
				Db.Ideas.Add(new Idea { ProjectId = projectId, Description = descriptions[i], SortOrder = i });
			}

			await Db.SaveChangesAsync();
		}

		/// <summary>Finishes every open job, as the job service and idea completion would.</summary>
		public async Task FinishJobsAsync(JobStatus status, bool resetIdeas = false)
		{
			var open = await Db.Jobs.Where(j => j.Status == JobStatus.New || j.Status == JobStatus.Processing).ToListAsync();
			foreach (var job in open)
			{
				job.Status = status;
				job.CompletedAt = DateTime.UtcNow;
				job.ChangedFilesCount = status == JobStatus.Completed ? 2 : null;
				var idea = await Db.Ideas.FirstOrDefaultAsync(i => i.JobId == job.Id);
				if (idea != null)
				{
					if (status == JobStatus.Completed)
					{
						Db.Ideas.Remove(idea);
					}
					else if (resetIdeas)
					{
						idea.JobId = null;
						idea.IsProcessing = false;
					}
				}
			}

			await Db.SaveChangesAsync();
			Db.ChangeTracker.Clear();
		}

		public async Task<SwarmRun> ReloadAsync(Guid runId) =>
			await Db.SwarmRuns.AsNoTracking().SingleAsync(r => r.Id == runId);

		/// <summary>A tick as the background loop runs it: on a context that holds nothing from before.</summary>
		public async Task TickAsync(Guid runId)
		{
			Db.ChangeTracker.Clear();
			await Service.TickAsync(runId, CancellationToken.None);
			Db.ChangeTracker.Clear();
		}

		public async Task StopAsync(Guid runId, bool now = false)
		{
			Db.ChangeTracker.Clear();
			await Service.StopAsync(runId, now);
			Db.ChangeTracker.Clear();
		}

		/// <summary>Waits for the swarm's planning rounds, which run on their own scope, to finish.</summary>
		public async Task WaitForPlanningAsync(SwarmRun run)
		{
			var deadline = DateTime.UtcNow.AddSeconds(30);
			var ids = run.Projects.Select(p => p.Id).ToList();
			while (ids.Any(queue.IsPlanning) && DateTime.UtcNow < deadline)
			{
				await Task.Delay(20);
			}

			Assert.False(ids.Any(queue.IsPlanning), "Planning didn't finish in time.");
		}

		public void Dispose() => scope.Dispose();
	}

	internal sealed class PlanScript
	{
		public Queue<string[]> Batches { get; } = new();

		/// <summary>Planning rounds still to fail, as an unreachable provider would.</summary>
		public int FailuresLeft { get; set; }
		public List<SuggestIdeasRequest> Requests { get; } = [];
	}

	private sealed class FakeSwarmIdeaService(VibeSwarmDbContext db, PlanScript plans) : FakeIdeaServiceBase
	{
		public List<Guid> Converted { get; } = [];

		/// <summary>The brief each converted idea's job was given, by idea description.</summary>
		public Dictionary<string, string?> Briefs { get; } = [];

		public override async Task<Job?> ConvertToJobAsync(Guid ideaId, IdeaProcessingOptions? options = null, CancellationToken cancellationToken = default)
		{
			var idea = await db.Ideas.FirstAsync(i => i.Id == ideaId, cancellationToken);
			var providerId = await db.Providers.Select(p => p.Id).FirstAsync(cancellationToken);
			var job = new Job
			{
				Id = Guid.NewGuid(),
				ProjectId = idea.ProjectId,
				ProviderId = providerId,
				Title = idea.Description,
				GoalPrompt = idea.Description,
				SwarmId = options?.SwarmId,
				Status = JobStatus.New
			};
			db.Jobs.Add(job);
			idea.JobId = job.Id;
			idea.IsProcessing = true;
			await db.SaveChangesAsync(cancellationToken);
			Converted.Add(ideaId);
			Briefs[idea.Description] = options?.PromptAppendix;
			return job;
		}

		public override async Task<SuggestIdeasResult> SuggestIdeasFromCodebaseAsync(Guid projectId, SuggestIdeasRequest? request = null, CancellationToken cancellationToken = default)
		{
			lock (plans)
			{
				plans.Requests.Add(request!);
			}

			if (plans.FailuresLeft > 0)
			{
				plans.FailuresLeft--;
				return new SuggestIdeasResult { Success = false, Stage = SuggestIdeasStage.ProviderUnreachable, Message = "Copilot is down." };
			}

			var batch = plans.Batches.TryDequeue(out var next) ? next : [];
			var created = new List<Idea>();
			foreach (var description in batch)
			{
				var idea = new Idea { ProjectId = projectId, Description = description };
				db.Ideas.Add(idea);
				created.Add(idea);
			}

			await db.SaveChangesAsync(cancellationToken);
			return new SuggestIdeasResult { Success = true, Stage = SuggestIdeasStage.Success, Ideas = created };
		}
	}

	private sealed class FakeSwarmLead : ILeadAutomation
	{
		public bool Starts { get; init; } = true;
		public int Asked { get; private set; }

		public Task<bool> TryStartReviewForAutoPilotAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult(false);

		public Task<bool> TryStartReviewForSwarmAsync(Guid projectId, CancellationToken cancellationToken)
		{
			Asked++;
			return Task.FromResult(Starts);
		}

		public Task NudgeOwnerAsync(Project project, string title, string body, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	private sealed class FakeSwarmJobService(VibeSwarmDbContext db) : FakeJobServiceBase
	{
		public List<Guid> Cancelled { get; } = [];

		/// <summary>Makes every cancellation throw, as a database hiccup would.</summary>
		public bool FailCancellations { get; set; }

		public override async Task<Job> CreateAsync(Job job, CancellationToken cancellationToken = default)
		{
			job.Id = Guid.NewGuid();
			if (job.ProviderId == Guid.Empty)
			{
				job.ProviderId = await db.Providers.Select(p => p.Id).FirstAsync(cancellationToken);
			}

			db.Jobs.Add(job);
			await db.SaveChangesAsync(cancellationToken);
			return job;
		}

		public override async Task<bool> RequestCancellationAsync(Guid id, CancellationToken cancellationToken = default)
		{
			if (FailCancellations)
			{
				throw new InvalidOperationException("database is locked");
			}

			Cancelled.Add(id);
			await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s
				.SetProperty(j => j.Status, JobStatus.Cancelled)
				.SetProperty(j => j.CompletedAt, DateTime.UtcNow), cancellationToken);
			return true;
		}
	}

	private sealed class NoUsageService : IProviderUsageService
	{
		public Task<UsageExhaustionWarning?> CheckExhaustionAsync(Guid providerId, int warningThreshold = 80, CancellationToken cancellationToken = default) =>
			Task.FromResult<UsageExhaustionWarning?>(null);

		public Task RecordUsageAsync(Guid providerId, Guid? jobId, ExecutionResult executionResult, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<ProviderUsageSummary?> GetUsageSummaryAsync(Guid providerId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<Dictionary<Guid, ProviderUsageSummary>> GetAllUsageSummariesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<List<ProviderUsageRecord>> GetUsageHistoryAsync(Guid providerId, int limit = 100, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task UpdateVersionInfoAsync(Guid providerId, string version, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<ProviderUsageSummary> ApplyDetectedLimitsAsync(Guid providerId, UsageLimits limits, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task ResetPeriodAsync(Guid providerId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	}
}

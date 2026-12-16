using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Swarm;
using VibeSwarm.Client.Pages;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

public sealed class SwarmPageTests
{
	[Fact]
	public void ActiveSwarm_ShowsProgressUsageAndAStopThatIsAlwaysOnScreen()
	{
		var service = new FakeSwarmService(Overview(Run(SwarmRunStatus.Running)));
		using var context = CreateContext(service);

		var cut = context.Render<Swarm>();

		cut.WaitForAssertion(() => Assert.Contains("Ship CSV export", cut.Markup));
		Assert.Contains("2 landed · 1 failed · 1 working · 4 of 12 agents used", cut.Markup);
		Assert.Contains("1.5M in, 20K out tokens", cut.Markup);
		Assert.Contains("swarm-meter-ceiling", cut.Markup);
		Assert.Contains("room for ≈4 more under 80%", cut.Markup);
		Assert.NotNull(cut.Find("[data-testid=swarm-stop-bar]"));

		cut.FindAll("[data-testid=swarm-stop-bar] button").Single(b => b.TextContent.Contains("Stop all")).Click();
		cut.WaitForAssertion(() => Assert.Equal([false], service.StopAllCalls));
	}

	[Fact]
	public void Stop_IsOneTap_AndAStoppingSwarmOffersToCancelItsWorkingAgents()
	{
		var run = Run(SwarmRunStatus.Running);
		var service = new FakeSwarmService(Overview(run));
		using var context = CreateContext(service);
		var cut = context.Render<Swarm>();
		cut.WaitForAssertion(() => Assert.Contains("Ship CSV export", cut.Markup));

		cut.FindAll($"[data-run='{run.Id}'] button").Single(b => b.TextContent.Trim() == "Stop").Click();
		cut.WaitForAssertion(() => Assert.Equal([(run.Id, false)], service.StopCalls));

		service.Current = Overview(Run(SwarmRunStatus.Stopping, run.Id));
		cut.FindAll($"[data-run='{run.Id}'] button").Single(b => b.TextContent.Trim() == "Stop").Click();
		cut.WaitForAssertion(() => Assert.Contains("Cancel working agents", cut.Markup));
		cut.FindAll($"[data-run='{run.Id}'] button").Single(b => b.TextContent.Contains("Cancel working agents")).Click();
		cut.WaitForAssertion(() => Assert.Equal((run.Id, true), service.StopCalls.Last()));
	}

	[Fact]
	public void Fleet_PutsWhatNeedsYouFirst()
	{
		var overview = Overview();
		overview.Projects =
		[
			new FleetProject { ProjectId = Guid.NewGuid(), Name = "Alpha", ReadyIdeas = 3 },
			new FleetProject { ProjectId = Guid.NewGuid(), Name = "Beta", WaitingForInput = 1 },
			new FleetProject { ProjectId = Guid.NewGuid(), Name = "Gamma", Suggestions = 2 }
		];
		using var context = CreateContext(new FakeSwarmService(overview));

		var cut = context.Render<Swarm>();

		cut.WaitForAssertion(() => Assert.Contains("Beta", cut.Markup));
		var titles = cut.FindAll("section[aria-label=Projects] .list-group-item .fw-medium").Select(e => e.TextContent).ToList();
		Assert.Equal(["Beta", "Gamma", "Alpha"], titles);
		Assert.Contains("A job is waiting for your answer", cut.Markup);
		Assert.Contains("3 ideas ready to swarm", cut.Markup);
		Assert.Empty(cut.FindAll("[data-testid=swarm-stop-bar]"));
	}

	[Fact]
	public void Launch_TicksProjectsWithIdeas_SkipsBusyOnes_AndStartsWithTheChosenBudget()
	{
		var ready = new FleetProject { ProjectId = Guid.NewGuid(), Name = "Ready", ReadyIdeas = 2 };
		var busy = new FleetProject { ProjectId = Guid.NewGuid(), Name = "Busy", ReadyIdeas = 5, AutoPilotActive = true };
		var empty = new FleetProject { ProjectId = Guid.NewGuid(), Name = "Empty" };
		var service = new FakeSwarmService(new SwarmOverview { Projects = [ready, busy, empty], MaxConcurrentJobs = 5 });
		using var context = CreateContext(service);

		var cut = context.Render<SwarmLaunchModal>(parameters => parameters
			.Add(p => p.IsVisible, true)
			.Add(p => p.Projects, service.Current.Projects)
			.Add(p => p.MaxConcurrentJobs, 5));

		cut.WaitForAssertion(() => Assert.Contains("Up to 2 agents at once across 1 project, 12 in all.", cut.Markup));
		Assert.True(cut.Find($"#swarm-project-{busy.ProjectId:N}").HasAttribute("disabled"));
		Assert.Contains("Auto-pilot is running here", cut.Markup);

		cut.Find($"#swarm-project-{empty.ProjectId:N}").Change(true);
		cut.Find("#swarm-agents").Change("3");
		cut.Find("#swarm-max-agents").Change("20");
		Assert.Contains("Up to 6 agents at once across 2 projects, 20 in all. The queue runs 5 jobs at a time", cut.Markup);

		cut.FindAll("button").Single(b => b.TextContent.Contains("Start swarm")).Click();

		cut.WaitForAssertion(() => Assert.NotNull(service.Started));
		Assert.Equal([ready.ProjectId, empty.ProjectId], service.Started!.ProjectIds);
		Assert.Equal(3, service.Started.AgentsPerProject);
		Assert.Equal(20, service.Started.MaxAgents);
		Assert.Equal(SwarmRefillMode.ProviderPlans, service.Started.Refill);
		Assert.Equal(80, service.Started.UsageCeilingPercent);
	}

	[Fact]
	public void Launch_SaysWhatEachRefillChoiceDoes_ForTheChosenProjects()
	{
		var led = new FleetProject { ProjectId = Guid.NewGuid(), Name = "Led", ReadyIdeas = 1, LeadConfigured = true };
		var leadless = new FleetProject { ProjectId = Guid.NewGuid(), Name = "TradeNugget" };
		var service = new FakeSwarmService(new SwarmOverview { Projects = [led, leadless] });
		using var context = CreateContext(service);

		var cut = context.Render<SwarmLaunchModal>(parameters => parameters
			.Add(p => p.IsVisible, true)
			.Add(p => p.Projects, service.Current.Projects));

		cut.Find($"#swarm-project-{leadless.ProjectId:N}").Change(true);
		cut.Find("#swarm-refill").Change(nameof(SwarmRefillMode.LeadSuggests));
		Assert.Contains("TradeNugget has no Lead, so its coding provider plans the next changes instead", cut.Markup);
		Assert.Contains("Projects without a Lead plan small steps toward it", cut.Markup);

		cut.Find($"#swarm-project-{led.ProjectId:N}").Change(false);
		cut.Find("#swarm-refill").Change(nameof(SwarmRefillMode.BacklogOnly));
		Assert.Contains("The chosen projects have none, so it would end at once: choose Plan more.", cut.Markup);
		Assert.Contains("Choose Plan more to work toward a goal.", cut.Markup);
	}

	[Fact]
	public void FleetAdvice_ReadsEachStateAsOneLine()
	{
		var now = DateTime.UtcNow;
		Assert.Equal(FleetAdviceKind.LastJobFailed, FleetAdvice.Describe(new FleetProject { LastJobStatus = JobStatus.Completed, LastJobFailedChecks = true, LastJobTitle = "X" }, now).Kind);
		Assert.Equal(FleetAdviceKind.Busy, FleetAdvice.Describe(new FleetProject { LastJobStatus = JobStatus.Failed, RunningJobs = 1 }, now).Kind);
		Assert.Equal(FleetAdviceKind.Swarming, FleetAdvice.Describe(new FleetProject { SwarmRunId = Guid.NewGuid(), SwarmAgentsWorking = 2, ReadyIdeas = 4 }, now).Kind);
		Assert.Equal(FleetAdviceKind.AskLead, FleetAdvice.Describe(new FleetProject { LeadConfigured = true, LastLeadReviewAt = now.AddDays(-8) }, now).Kind);
		Assert.Equal(FleetAdviceKind.Idle, FleetAdvice.Describe(new FleetProject { LeadConfigured = true, LastLeadReviewAt = now.AddDays(-1) }, now).Kind);
	}

	[Fact]
	public void SwarmPrompts_StayWithinTheirLimits_AndAskForIndependentWork()
	{
		var work = Enumerable.Range(1, 60).Select(i => new AutoPilotWorkItem($"Change {i}: " + new string('x', 200), i % 2 == 0)).ToList();

		var context = SwarmPrompts.BuildPlanningContext(null, 0, 3, work);
		Assert.True(context.Length <= 4000);
		Assert.Contains("independent", context);

		var goalContext = SwarmPrompts.BuildPlanningContext("Ship CSV export", 0, 1, []);
		Assert.Contains("reply with no ideas", goalContext);

		var polish = SwarmPrompts.BuildPolishGoal(work.Select(w => w.Title).ToList(), new string('g', 3000));
		Assert.True(polish.Length <= 2000);
		Assert.Contains("Don't add features", polish);
	}

	private static SwarmOverview Overview(params SwarmRun[] runs) => new()
	{
		ActiveRuns = [.. runs],
		Projects = [new FleetProject { ProjectId = Guid.NewGuid(), Name = "VibeSwarm", ReadyIdeas = 2 }],
		Usage = [new SwarmUsageLine { ProviderId = Guid.NewGuid(), ProviderName = "Claude", PercentUsed = 40, WindowLabel = "session", PercentPerAgent = 9, AgentsWorking = 1 }],
		MaxConcurrentJobs = 5
	};

	private static SwarmRun Run(SwarmRunStatus status, Guid? id = null)
	{
		var projectId = Guid.NewGuid();
		return new SwarmRun
		{
			Id = id ?? Guid.NewGuid(),
			Name = "Ship CSV export",
			Goal = "Ship CSV export",
			Status = status,
			MaxAgents = 12,
			AgentsStarted = 4,
			AgentsSucceeded = 2,
			AgentsFailed = 1,
			InputTokens = 1_500_000,
			OutputTokens = 20_000,
			UsageCeilingPercent = 80,
			Projects = [new SwarmRunProject { ProjectId = projectId, ProjectName = "VibeSwarm" }],
			Agents =
			[
				new SwarmRunAgent { ProjectId = projectId, Title = "Add export button", Outcome = SwarmAgentOutcome.Working, JobId = Guid.NewGuid(), JobStatus = JobStatus.Processing },
				new SwarmRunAgent { ProjectId = projectId, Title = "Done", Outcome = SwarmAgentOutcome.Succeeded },
				new SwarmRunAgent { ProjectId = projectId, Title = "Done too", Outcome = SwarmAgentOutcome.Succeeded },
				new SwarmRunAgent { ProjectId = projectId, Title = "Broke", Outcome = SwarmAgentOutcome.Failed }
			]
		};
	}

	private static BunitContext CreateContext(FakeSwarmService service)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<ISwarmService>(service);
		context.Services.AddSingleton(EmptyResultProxy.Create<ILeadService>());
		context.Services.AddSingleton(EmptyResultProxy.Create<IProfileService>());
		context.Services.AddSingleton<NotificationService>();
		return context;
	}

	private sealed class FakeSwarmService(SwarmOverview overview) : ISwarmService
	{
		public SwarmOverview Current { get; set; } = overview;
		public SwarmRunRequest? Started { get; private set; }
		public List<(Guid RunId, bool Now)> StopCalls { get; } = [];
		public List<bool> StopAllCalls { get; } = [];

		public Task<SwarmOverview> GetOverviewAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);
		public Task<SwarmRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) => Task.FromResult<SwarmRun?>(null);

		public Task<SwarmRun> StartAsync(SwarmRunRequest request, CancellationToken cancellationToken = default)
		{
			Started = request;
			return Task.FromResult(new SwarmRun { Name = "Started" });
		}

		public Task PauseAsync(Guid runId, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task ResumeAsync(Guid runId, CancellationToken cancellationToken = default) => Task.CompletedTask;

		public Task StopAsync(Guid runId, bool now = false, CancellationToken cancellationToken = default)
		{
			StopCalls.Add((runId, now));
			return Task.CompletedTask;
		}

		public Task<int> StopAllAsync(bool now = false, CancellationToken cancellationToken = default)
		{
			StopAllCalls.Add(now);
			return Task.FromResult(Current.ActiveRuns.Count);
		}
	}

	/// <summary>A service whose every call completes with an empty result.</summary>
	public class EmptyResultProxy : DispatchProxy
	{
		public static T Create<T>() where T : class => Create<T, EmptyResultProxy>();

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			var returnType = targetMethod?.ReturnType;
			if (returnType == null || returnType == typeof(void))
			{
				return null;
			}

			if (returnType == typeof(Task))
			{
				return Task.CompletedTask;
			}

			if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
			{
				var resultType = returnType.GetGenericArguments()[0];
				object? result = resultType.IsGenericType && resultType.GetGenericTypeDefinition() == typeof(IEnumerable<>)
					? Array.CreateInstance(resultType.GetGenericArguments()[0], 0)
					: resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
				return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, [result]);
			}

			return null;
		}
	}
}

using System.Net;
using Bunit;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Client.Components.Dashboard;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

public sealed class DashboardPageTests
{
	[Fact]
	public async Task Dashboard_HidesDisabledProviders_AndShowsProjectSortOptions()
	{
		var nowUtc = DateTime.UtcNow;
		var activeProvider = new Provider
		{
			Id = Guid.NewGuid(),
			Name = "Claude",
			Type = ProviderType.Claude,
			ConnectionMode = ProviderConnectionMode.CLI,
			IsEnabled = true
		};
		var disabledProvider = new Provider
		{
			Id = Guid.NewGuid(),
			Name = "Copilot",
			Type = ProviderType.Copilot,
			ConnectionMode = ProviderConnectionMode.CLI,
			IsEnabled = false
		};
		var dashboardProjects = new[]
		{
			CreateProjectInfo("Alpha", nowUtc.AddHours(-12)),
			CreateProjectInfo("Gamma"),
			CreateProjectInfo("Beta", nowUtc.AddHours(-1))
		};

		var html = await RenderDashboardPageAsync(
			new FakeProjectService(dashboardProjects),
			new FakeProviderService([activeProvider, disabledProvider]));

		Assert.Contains("Sort by", html);
		Assert.Contains("Last ran", html);
		Assert.Contains("Name", html);
		Assert.Contains("Claude", html);
		Assert.DoesNotContain("Copilot", html);
		Assert.Contains("list-group rounded-9", html);
		Assert.DoesNotContain("row-cols", html);
		Assert.True(html.IndexOf("Beta", StringComparison.Ordinal) < html.IndexOf("Alpha", StringComparison.Ordinal));
		Assert.True(html.IndexOf("Alpha", StringComparison.Ordinal) < html.IndexOf("Gamma", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Dashboard_PrefersLiveInstalledVersion_FromCommonProviderSetup()
	{
		var provider = new Provider
		{
			Id = Guid.NewGuid(),
			Name = "Claude",
			Type = ProviderType.Claude,
			ConnectionMode = ProviderConnectionMode.CLI,
			IsEnabled = true
		};

		var html = await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))]),
			new FakeProviderService([provider]),
			usageSummaries: new Dictionary<Guid, ProviderUsageSummary>
			{
				[provider.Id] = new()
				{
					ProviderId = provider.Id,
					CliVersion = "2.1.80"
				}
			},
			commonProviderStatuses:
			[
				new CommonProviderSetupStatus
				{
					ProviderType = ProviderType.Claude,
					InstalledVersion = "2.1.87"
				}
			]);

		Assert.Contains("2.1.87", html);
		Assert.DoesNotContain("2.1.80", html);
	}

	[Fact]
	public async Task Dashboard_FallsBackToCachedUsageSummaryVersion_WhenLiveVersionUnavailable()
	{
		var provider = new Provider
		{
			Id = Guid.NewGuid(),
			Name = "Copilot",
			Type = ProviderType.Copilot,
			ConnectionMode = ProviderConnectionMode.CLI,
			IsEnabled = true
		};

		var html = await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))]),
			new FakeProviderService([provider]),
			usageSummaries: new Dictionary<Guid, ProviderUsageSummary>
			{
				[provider.Id] = new()
				{
					ProviderId = provider.Id,
					CliVersion = "1.0.16"
				}
			});

		Assert.Contains("1.0.16", html);
	}

	[Fact]
	public async Task Dashboard_ShowsRunningJobsSection_WhenProjectsHaveRunningJobs()
	{
		var nowUtc = DateTime.UtcNow;
		var dashboardProjects = new[]
		{
			CreateProjectInfo("Alpha", nowUtc.AddHours(-4)),
			CreateProjectInfo("Beta", nowUtc.AddHours(-2))
		};
		var runningJobs = new[]
		{
			CreateRunningJobInfo("Beta", "Beta active job", JobStatus.Processing, nowUtc.AddMinutes(-10), "Updating files"),
			CreateRunningJobInfo("Alpha", "Alpha active job", JobStatus.Started, nowUtc.AddMinutes(-25))
		};

		var html = await RenderDashboardPageAsync(
			new FakeProjectService(dashboardProjects, runningJobs),
			new FakeProviderService([]));

		Assert.Contains("Running now", html);
		Assert.Contains("Beta active job", html);
		Assert.Contains("Alpha active job", html);
		Assert.Contains("Updating files", html);
		Assert.True(html.IndexOf("Beta active job", StringComparison.Ordinal) < html.IndexOf("Alpha active job", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Dashboard_ShowsRunningJobsBeforeIdeasAndAnalytics_WhenPresent()
	{
		var nowUtc = DateTime.UtcNow;

		var html = await RenderDashboardPageAsync(
			new FakeProjectService(
				[CreateProjectInfo("Alpha", nowUtc.AddHours(-1))],
				[CreateRunningJobInfo("Alpha", "Alpha active job", JobStatus.Processing, nowUtc.AddMinutes(-5))]),
			new FakeProviderService([]),
			new FakeIdeaService(new GlobalIdeasProcessingStatus
			{
				TotalUnprocessedIdeas = 2,
				ProjectsCurrentlyProcessing = 1,
				Projects =
				[
					new ProjectIdeasSummary
					{
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						UnprocessedIdeas = 2,
						IsProcessing = true
					}
				]
			}));

		var runningJobsIndex = html.IndexOf("aria-label=\"Running now\"", StringComparison.Ordinal);
		var ideasProcessingIndex = html.IndexOf("aria-label=\"Ideas\"", StringComparison.Ordinal);
		var jobAnalyticsIndex = html.IndexOf("aria-label=\"Job analytics\"", StringComparison.Ordinal);

		Assert.True(runningJobsIndex >= 0);
		Assert.True(ideasProcessingIndex > runningJobsIndex);
		Assert.True(jobAnalyticsIndex > ideasProcessingIndex);
	}

	[Fact]
	public async Task Dashboard_HidesRunningJobsSection_WhenNoProjectsHaveRunningJobs()
	{
		var dashboardProjects = new[]
		{
			CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))
		};

		var html = await RenderDashboardPageAsync(
			new FakeProjectService(dashboardProjects, []),
			new FakeProviderService([]));

		Assert.DoesNotContain("Running now", html);
	}

	[Fact]
	public async Task Dashboard_ShowsStopWithoutStartAll_WhenIdeasProcessingIsActive()
	{
		var html = await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))]),
			new FakeProviderService([]),
			new FakeIdeaService(new GlobalIdeasProcessingStatus
			{
				TotalUnprocessedIdeas = 7,
				ProjectsCurrentlyProcessing = 2,
				Projects =
				[
					new ProjectIdeasSummary
					{
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						UnprocessedIdeas = 3,
						IsProcessing = true
					},
					new ProjectIdeasSummary
					{
						ProjectId = Guid.NewGuid(),
						ProjectName = "Beta",
						UnprocessedIdeas = 4,
						IsProcessing = false
					}
				]
			}));

		Assert.Contains("aria-label=\"Ideas\"", html);
		Assert.Contains("Stop all", html);
		Assert.DoesNotContain("Start all", html);
	}

	[Fact]
	public async Task Dashboard_ShowsStartAllWithoutStop_WhenIdeasRemainQueued()
	{
		var html = await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))]),
			new FakeProviderService([]),
			new FakeIdeaService(new GlobalIdeasProcessingStatus
			{
				TotalUnprocessedIdeas = 4,
				ProjectsCurrentlyProcessing = 0,
				Projects =
				[
					new ProjectIdeasSummary
					{
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						UnprocessedIdeas = 4,
						IsProcessing = false
					}
				]
			}));

		Assert.Contains("Start all", html);
		Assert.DoesNotContain("Stop all", html);
	}

	[Fact]
	public async Task Dashboard_ShowsStartedIdeasThatAreStillQueued()
	{
		var html = await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))]),
			new FakeProviderService([]),
			new FakeIdeaService(new GlobalIdeasProcessingStatus
			{
				TotalUnprocessedIdeas = 0,
				TotalQueuedIdeas = 1,
				ProjectsCurrentlyProcessing = 0,
				Projects =
				[
					new ProjectIdeasSummary
					{
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						QueuedIdeas = 1,
						IsProcessing = false
					}
				]
			}));

		Assert.Contains("aria-label=\"Ideas\"", html);
		Assert.Contains("1 idea left", html);
		Assert.Contains(">Queued<", html);
		Assert.DoesNotContain("Start all", html);
	}

	[Fact]
	public async Task Dashboard_IdeasProcessingCards_IncludeProjectDetailLinks()
	{
		var projectId = Guid.NewGuid();

		var html = await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))]),
			new FakeProviderService([]),
			new FakeIdeaService(new GlobalIdeasProcessingStatus
			{
				TotalUnprocessedIdeas = 2,
				ProjectsCurrentlyProcessing = 1,
				Projects =
				[
					new ProjectIdeasSummary
					{
						ProjectId = projectId,
						ProjectName = "Alpha",
						UnprocessedIdeas = 2,
						IsProcessing = true
					}
				]
			}));

		Assert.Contains($"href=\"/projects/{projectId}\"", html);
	}

	[Fact]
	public void Dashboard_RefreshUsage_ProbesOnDemandProvidersAndShowsNewFigures()
	{
		var claude = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, ConnectionMode = ProviderConnectionMode.CLI, IsEnabled = true };
		var copilot = new Provider { Id = Guid.NewGuid(), Name = "Copilot", Type = ProviderType.Copilot, ConnectionMode = ProviderConnectionMode.CLI, IsEnabled = true };
		var handler = new UsageRefreshHandler(new Dictionary<Guid, ProviderUsageSummary>
		{
			[claude.Id] = CreateUsageSummary(claude.Id, "Weekly limit 40/100 used")
		})
		{
			RefreshResult = id => new UsageRefreshResult { Success = true, Summary = CreateUsageSummary(id, "Weekly limit 85/100 used") }
		};
		using var context = CreateInteractiveContext([claude, copilot], handler);

		var cut = context.Render<DashboardView>();
		cut.WaitForAssertion(() => Assert.Contains("Weekly limit 40/100 used", cut.Markup));

		FindRefreshUsageButton(cut).Click();

		cut.WaitForAssertion(() => Assert.Contains("Weekly limit 85/100 used", cut.Markup));
		// Copilot reads its account quota for free, so it is read alongside Claude.
		Assert.Equivalent(new[] { claude.Id, copilot.Id }, handler.RefreshedProviderIds);
		Assert.Equal(2, handler.SummaryReloads);
		Assert.False(FindRefreshUsageButton(cut).HasAttribute("disabled"));
	}

	[Fact]
	public void Dashboard_RefreshUsage_ShowsWhyAProviderCouldNotBeRead()
	{
		var claude = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, ConnectionMode = ProviderConnectionMode.CLI, IsEnabled = true };
		var handler = new UsageRefreshHandler(new Dictionary<Guid, ProviderUsageSummary>
		{
			[claude.Id] = CreateUsageSummary(claude.Id, "Weekly limit 40/100 used")
		})
		{
			RefreshResult = _ => new UsageRefreshResult { Success = false, ErrorMessage = "Timed out waiting for the provider to report usage." }
		};
		using var context = CreateInteractiveContext([claude], handler);

		var cut = context.Render<DashboardView>();
		cut.WaitForAssertion(() => Assert.Contains("Weekly limit 40/100 used", cut.Markup));

		FindRefreshUsageButton(cut).Click();

		cut.WaitForAssertion(() => Assert.Contains("Timed out waiting for the provider to report usage.", cut.Markup));
		Assert.Contains("Weekly limit 40/100 used", cut.Markup);
	}

	[Fact]
	public void Dashboard_HidesRefreshUsage_WhenNoProvidersAreShown()
	{
		var disabled = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, ConnectionMode = ProviderConnectionMode.CLI, IsEnabled = false };
		using var context = CreateInteractiveContext([disabled], new UsageRefreshHandler([]));

		var cut = context.Render<DashboardView>();
		cut.WaitForAssertion(() => Assert.Contains("No active providers", cut.Markup));

		Assert.DoesNotContain("Refresh usage", cut.Markup);
	}

	[Fact]
	public async Task Dashboard_ShowsTheSuccessRate_AndCallsOutFailures()
	{
		var startUtc = DateTime.UtcNow.Date.AddDays(-6);
		var projectService = new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))])
		{
			Metrics = new DashboardJobMetrics
			{
				RangeDays = 7,
				TotalCompletedJobs = 19,
				TotalFailedJobs = 1,
				AverageDurationSeconds = 1394,
				Buckets = Enumerable.Range(0, 7)
					.Select(day => new DashboardJobMetricsBucket
					{
						BucketStartUtc = startUtc.AddDays(day),
						CompletedJobs = day switch { 0 => 9, 5 => 7, 6 => 3, _ => 0 },
						FailedJobs = day == 5 ? 1 : 0
					})
					.ToList()
			}
		};

		// The renderer encodes · and —, so read the page as text.
		var html = WebUtility.HtmlDecode(await RenderDashboardPageAsync(projectService, new FakeProviderService([])));

		Assert.Contains("aria-label=\"At a glance\"", html);
		Assert.Contains("Success · 7 days", html);
		// 19 of 20 rounds down to 95%: a failure never shows as 100%.
		Assert.Contains(">95%<", html);
		Assert.Contains("19 done ·<span class=\"fg-danger fw-semibold\"> 1 failed<", html);
		Assert.Contains("7 completed jobs · 1 failed", html);
		Assert.Contains("bg-data-danger", html);
	}

	[Fact]
	public async Task Dashboard_SaysItIsIdle_WhenNothingRunsOrWaits()
	{
		var html = WebUtility.HtmlDecode(await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))], []),
			new FakeProviderService([])));

		Assert.Contains(">Idle<", html);
		Assert.Contains("Nothing waiting", html);
		Assert.Contains("No jobs finished in the last 7 days", html);
		Assert.Contains(">—<", html);
		Assert.DoesNotContain("aria-label=\"Running now\"", html);
	}

	[Fact]
	public async Task Dashboard_ShowsTheFullestUsageWindow_InTheNumberStrip()
	{
		var claude = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, ConnectionMode = ProviderConnectionMode.CLI, IsEnabled = true };
		var copilot = new Provider { Id = Guid.NewGuid(), Name = "Copilot", Type = ProviderType.Copilot, ConnectionMode = ProviderConnectionMode.CLI, IsEnabled = true };
		var usage = new Dictionary<Guid, ProviderUsageSummary>
		{
			[claude.Id] = new() { ProviderId = claude.Id, LimitType = UsageLimitType.SessionLimit, CurrentUsage = 82, MaxUsage = 100, LimitResetTime = DateTime.UtcNow.AddMinutes(90) },
			[copilot.Id] = new() { ProviderId = copilot.Id, LimitType = UsageLimitType.PremiumRequests, CurrentUsage = 30, MaxUsage = 1500, LimitResetTime = DateTime.UtcNow.AddDays(12) }
		};

		var html = WebUtility.HtmlDecode(await RenderDashboardPageAsync(
			new FakeProjectService([CreateProjectInfo("Alpha")], []),
			new FakeProviderService([claude, copilot]),
			usageSummaries: usage));

		Assert.Contains(">82%<", html);
		Assert.Contains("Claude · resets in 1h", html);
		Assert.Contains("progress-bar bg-data-warning", html);
		Assert.Contains("Providers OK", html);
	}

	[Fact]
	public void Dashboard_ShowsHostUsage_AndEachRunningProjectsShare()
	{
		var running = CreateRunningJobInfo("Beta", "Beta active job", JobStatus.Processing, DateTime.UtcNow.AddMinutes(-5));
		var beta = CreateProjectInfo("Beta", DateTime.UtcNow.AddHours(-1));
		beta.Project.Id = running.Project.Id;
		using var context = CreateInteractiveContext([], new UsageRefreshHandler([]),
			new FakeProjectService([beta, CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-2))], [running]));
		context.Services.AddSingleton<ISystemMetricsService>(new FakeSystemMetricsService(new SystemMetrics
		{
			IsSupported = true,
			CpuPercent = 61.6,
			MemoryUsedBytes = 3L << 30,
			MemoryTotalBytes = 8L << 30,
			Jobs =
			[
				new JobResourceUsage { JobId = running.Job.Id, ProjectId = running.Project.Id, CpuPercent = 25, MemoryBytes = (512L << 20) + 300_000, ReceivedBytesPerSecond = 2100, SentBytesPerSecond = 100 },
				new JobResourceUsage { JobId = Guid.NewGuid(), ProjectId = running.Project.Id, CpuPercent = 5, MemoryBytes = 256L << 20 }
			]
		}));

		var cut = context.Render<DashboardView>();

		cut.WaitForAssertion(() =>
		{
			var tiles = cut.FindComponents<DashboardStatTile>().ToDictionary(tile => tile.Instance.Label, tile => tile.Instance);
			Assert.Equal(("62%", "used", "Jobs use 30%"), (tiles["CPU"].Value, tiles["CPU"].Unit, tiles["CPU"].Note));
			Assert.Equal(("3", "of 8 GB", "Jobs use 768 MB"), (tiles["Memory"].Value, tiles["Memory"].Unit, tiles["Memory"].Note));

			// The running row shows its own job; the project's row adds up both of its jobs.
			var jobLine = Assert.Single(cut.FindAll("section[aria-label='Running now'] .column-gap-3.flex-wrap")).TextContent;
			Assert.Contains("CPU 25%", jobLine);
			Assert.Contains("512 MB", jobLine);
			Assert.Contains("2 KB/s", jobLine);
			Assert.Contains("100 B/s", jobLine);
			var projectLine = Assert.Single(cut.FindAll("section[aria-label='Active projects'] .column-gap-3.flex-wrap")).TextContent;
			Assert.Contains("CPU 30%", projectLine);
			Assert.Contains("Running · 5m", cut.Find("section[aria-label='Active projects'] .fg-success").TextContent);
			Assert.Contains("768 MB", projectLine);
		});
	}

	[Fact]
	public void Dashboard_LeavesUsageOut_ForAJobWithNothingToMeasure()
	{
		var running = CreateRunningJobInfo("Beta", "SDK job", JobStatus.Processing, DateTime.UtcNow.AddMinutes(-5));
		using var context = CreateInteractiveContext([], new UsageRefreshHandler([]), new FakeProjectService([], [running]));
		context.Services.AddSingleton<ISystemMetricsService>(new FakeSystemMetricsService(new SystemMetrics { IsSupported = true, CpuPercent = 5, MemoryTotalBytes = 8L << 30 }));

		var cut = context.Render<DashboardView>();

		cut.WaitForAssertion(() =>
		{
			Assert.Contains("SDK job", cut.Markup);
			Assert.Contains("No job processes", cut.Markup);
		});
		Assert.Empty(cut.FindComponents<ResourceUsageLine>());
	}

	[Fact]
	public void Dashboard_HidesTheSystemTiles_WhereTheHostCannotBeMeasured()
	{
		using var context = CreateInteractiveContext([], new UsageRefreshHandler([]), new FakeProjectService([]));
		context.Services.AddSingleton<ISystemMetricsService>(new FakeSystemMetricsService(new SystemMetrics()));

		var cut = context.Render<DashboardView>();

		cut.WaitForAssertion(() => Assert.Equal(
			["Running", "Queue", "Success · 7 days", "Usage limit"],
			cut.FindComponents<DashboardStatTile>().Select(tile => tile.Instance.Label)));
	}

	[Fact]
	public void Dashboard_KeepsWorking_WhenAReadingFails()
	{
		using var context = CreateInteractiveContext([], new UsageRefreshHandler([]), new FakeProjectService([CreateProjectInfo("Alpha")]));
		context.Services.AddSingleton<ISystemMetricsService>(new FakeSystemMetricsService(null));

		var cut = context.Render<DashboardView>();

		cut.WaitForAssertion(() =>
		{
			Assert.Contains("Alpha", cut.Markup);
			Assert.Equal("—", cut.FindComponents<DashboardStatTile>().Single(tile => tile.Instance.Label == "CPU").Instance.Value);
		});
	}

	[Fact]
	public async Task Dashboard_ShowsTheLastVisitAtOnce_ThenTheFreshData()
	{
		var projectService = new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))])
		{
			Gate = new TaskCompletionSource()
		};
		using var context = CreateInteractiveContext([], new UsageRefreshHandler([]), projectService);
		context.Services.AddSingleton<ViewSnapshotCache>();

		// The first visit has nothing to show until the projects arrive.
		var first = context.Render<DashboardView>();
		Assert.NotEmpty(first.FindComponents<LoadingSpinner>());
		projectService.Gate.SetResult();
		first.WaitForAssertion(() => Assert.Contains("Alpha", first.Markup));
		// Leaving the page disposes it, as navigating away does.
		await context.DisposeComponentsAsync();

		projectService.DashboardProjects = [CreateProjectInfo("Beta", DateTime.UtcNow)];
		projectService.Gate = new TaskCompletionSource();

		// Back on the page: the last visit shows straight away while the reload is held.
		var second = context.Render<DashboardView>();
		Assert.Empty(second.FindComponents<LoadingSpinner>());
		Assert.Contains("Alpha", second.Markup);

		projectService.Gate.SetResult();
		second.WaitForAssertion(() =>
		{
			Assert.Contains("Beta", second.Markup);
			Assert.DoesNotContain("Alpha", second.Markup);
		});
	}

	[Fact]
	public async Task Dashboard_KeepsTheLastVisit_WhenTheReloadFails()
	{
		var projectService = new FakeProjectService([CreateProjectInfo("Alpha", DateTime.UtcNow.AddHours(-1))]);
		using var context = CreateInteractiveContext([], new UsageRefreshHandler([]), projectService);
		context.Services.AddSingleton<ViewSnapshotCache>();

		var first = context.Render<DashboardView>();
		first.WaitForAssertion(() => Assert.Contains("Alpha", first.Markup));
		// Leaving the page disposes it, as navigating away does.
		await context.DisposeComponentsAsync();

		projectService.Failure = new HttpRequestException("Server unavailable");

		var second = context.Render<DashboardView>();
		second.WaitForAssertion(() => Assert.Equal(1, projectService.Failures));
		Assert.Contains("Alpha", second.Markup);
		Assert.Empty(second.FindComponents<LoadingSpinner>());
	}

	private static BunitContext CreateInteractiveContext(IReadOnlyList<Provider> providers, UsageRefreshHandler handler,
		IProjectService? projectService = null)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddLogging();
		context.Services.AddSingleton<IProviderService>(new FakeProviderService(providers));
		context.Services.AddSingleton(projectService ?? new FakeProjectService([]));
		context.Services.AddSingleton<ICommonProviderSetupService>(new FakeCommonProviderSetupService([]));
		context.Services.AddSingleton<IVersionControlService>(new FakeVersionControlService());
		context.Services.AddSingleton<IIdeaService>(new FakeIdeaService());
		context.Services.AddSingleton(new HttpProviderService(new HttpClient(handler)
		{
			BaseAddress = new Uri("http://localhost")
		}));

		return context;
	}

	private static AngleSharp.Dom.IElement FindRefreshUsageButton(IRenderedComponent<DashboardView> cut)
		=> cut.FindAll("button").Single(button => button.TextContent.Contains("Refresh usage", StringComparison.Ordinal));

	private static ProviderUsageSummary CreateUsageSummary(Guid providerId, string limitMessage) => new()
	{
		ProviderId = providerId,
		LimitType = UsageLimitType.RateLimit,
		CurrentUsage = 1,
		LimitMessage = limitMessage,
		LastUpdatedAt = DateTime.UtcNow
	};

	private static async Task<string> RenderDashboardPageAsync(
		IProjectService projectService,
		IProviderService providerService,
		IIdeaService? ideaService = null,
		Dictionary<Guid, ProviderUsageSummary>? usageSummaries = null,
		IReadOnlyList<CommonProviderSetupStatus>? commonProviderStatuses = null)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton(providerService);
		services.AddSingleton(projectService);
		services.AddSingleton<ICommonProviderSetupService>(new FakeCommonProviderSetupService(commonProviderStatuses ?? []));
		services.AddSingleton<IVersionControlService>(new FakeVersionControlService());
		services.AddSingleton(ideaService ?? new FakeIdeaService());
		services.AddSingleton<NavigationManager>(new TestNavigationManager());
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());
		services.AddSingleton(new HttpProviderService(new HttpClient(new StaticJsonHandler(usageSummaries ?? new Dictionary<Guid, ProviderUsageSummary>()))
		{
			BaseAddress = new Uri("http://localhost")
		}));

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		return await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var output = await renderer.RenderComponentAsync<VibeSwarm.Client.Pages.Index>();
			return output.ToHtmlString();
		});
	}

	private static DashboardProjectInfo CreateProjectInfo(string name, DateTime? latestJobCreatedAt = null)
	{
		var projectId = Guid.NewGuid();

		return new DashboardProjectInfo
		{
			Project = new Project
			{
				Id = projectId,
				Name = name,
				WorkingPath = $"/tmp/{name.ToLowerInvariant()}",
				CreatedAt = DateTime.UtcNow.AddDays(-7)
			},
			LatestJob = latestJobCreatedAt.HasValue
				? new JobSummary
				{
					Id = Guid.NewGuid(),
					ProjectId = projectId,
					ProviderId = Guid.NewGuid(),
					GoalPrompt = $"{name} latest job",
					Status = JobStatus.Completed,
					CreatedAt = latestJobCreatedAt.Value
				}
				: null
		};
	}

	private static DashboardRunningJobInfo CreateRunningJobInfo(
		string projectName,
		string title,
		JobStatus status,
		DateTime startedAt,
		string? currentActivity = null)
	{
		var projectId = Guid.NewGuid();

		return new DashboardRunningJobInfo
		{
			Project = new Project
			{
				Id = projectId,
				Name = projectName,
				WorkingPath = $"/tmp/{projectName.ToLowerInvariant()}",
				CreatedAt = DateTime.UtcNow.AddDays(-7)
			},
			Job = new JobSummary
			{
				Id = Guid.NewGuid(),
				ProjectId = projectId,
				ProviderId = Guid.NewGuid(),
				Title = title,
				GoalPrompt = title,
				Status = status,
				CreatedAt = startedAt.AddMinutes(-1),
				StartedAt = startedAt,
				CurrentActivity = currentActivity
			}
		};
	}

	private sealed class FakeSystemMetricsService(SystemMetrics? metrics) : ISystemMetricsService
	{
		public Task<SystemMetrics> GetAsync(CancellationToken cancellationToken = default)
			=> metrics is null ? Task.FromException<SystemMetrics>(new HttpRequestException("offline")) : Task.FromResult(metrics);
	}

	private sealed class FakeProviderService(IReadOnlyList<Provider> providers) : FakeProviderServiceBase
	{
		private readonly IReadOnlyList<Provider> _providers = providers;
		public override Task<IEnumerable<Provider>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Provider>>(_providers);
		public override Task<Provider?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(_providers.FirstOrDefault(provider => provider.Id == id));
		public override Task<Provider?> GetDefaultAsync(CancellationToken cancellationToken = default) => Task.FromResult(_providers.FirstOrDefault(provider => provider.IsDefault));
	}

	private sealed class FakeCommonProviderSetupService(IReadOnlyList<CommonProviderSetupStatus> statuses) : ICommonProviderSetupService
	{
		private readonly IReadOnlyList<CommonProviderSetupStatus> _statuses = statuses;
		public Task<IReadOnlyList<CommonProviderSetupStatus>> GetStatusesAsync(CancellationToken cancellationToken = default) => Task.FromResult(_statuses);
		public Task<IReadOnlyList<CommonProviderSetupStatus>> RefreshAsync(CancellationToken cancellationToken = default) => Task.FromResult(_statuses);
		public Task<CommonProviderActionResult> InstallAsync(ProviderType providerType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<CommonProviderActionResult> SaveAuthenticationAsync(CommonProviderSetupRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	}

	private sealed class FakeProjectService(
		IReadOnlyList<DashboardProjectInfo> dashboardProjects,
		IReadOnlyList<DashboardRunningJobInfo>? runningJobs = null) : IProjectService
	{
		private readonly IReadOnlyList<DashboardRunningJobInfo> _runningJobs = runningJobs ?? [];
		public IReadOnlyList<DashboardProjectInfo> DashboardProjects { get; set; } = dashboardProjects;
		/// <summary>Holds the project list until set, to catch the page while it loads.</summary>
		public TaskCompletionSource? Gate { get; set; }
		/// <summary>Thrown by the project list when set, as a server that can't be reached would.</summary>
		public Exception? Failure { get; set; }
		public int Failures { get; private set; }
		private IReadOnlyList<DashboardProjectInfo> _dashboardProjects => DashboardProjects;
		public Task<IEnumerable<Project>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Project>>(_dashboardProjects.Select(project => project.Project));
		public Task<IEnumerable<Project>> GetRecentAsync(int count, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Project>>(_dashboardProjects.Select(project => project.Project).Take(count));
		public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(_dashboardProjects.Select(project => project.Project).FirstOrDefault(project => project.Id == id));
		public Task<Project?> GetByIdWithJobsAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<Project?>(null);
		public Task<Project> CreateAsync(Project project, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<Project> CreateProjectAsync(ProjectCreationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<Project> UpdateAsync(Project project, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<IEnumerable<ProjectWithStats>> GetAllWithStatsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<ProjectWithStats>>([]);
		public async Task<IEnumerable<DashboardProjectInfo>> GetRecentWithLatestJobAsync(int count, CancellationToken cancellationToken = default)
		{
			if (Gate is { } gate)
			{
				await gate.Task;
			}

			if (Failure is { } failure)
			{
				Failures++;
				throw failure;
			}

			return _dashboardProjects.Take(count).ToList();
		}
		public DashboardJobMetrics? Metrics { get; init; }

		public Task<DashboardJobMetrics> GetDashboardJobMetricsAsync(int rangeDays, CancellationToken cancellationToken = default)
			=> Task.FromResult(Metrics ?? new DashboardJobMetrics
			{
				RangeDays = rangeDays,
				Buckets = []
			});
		public Task<IEnumerable<DashboardRunningJobInfo>> GetDashboardRunningJobsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<DashboardRunningJobInfo>>(_runningJobs);
		public Task SetLinkedProjectsAsync(Guid projectId, IEnumerable<Guid> linkedProjectIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<IEnumerable<ProjectFolder>> GetFoldersAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<ProjectFolder>>([]);
		public Task<ProjectFolder> CreateFolderAsync(ProjectFolder folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<ProjectFolder> UpdateFolderAsync(ProjectFolder folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task DeleteFolderAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task MoveToFolderAsync(Guid projectId, Guid? folderId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	}

	private sealed class FakeVersionControlService : FakeVersionControlServiceBase
	{
		public override Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
		public override Task<bool> IsGitRepositoryAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<string?> GetCurrentCommitHashAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetRemoteUrlAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<bool> HasUncommittedChangesAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<IReadOnlyList<string>> GetChangedFilesAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
		public override Task<string?> GetWorkingDirectoryDiffAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetCommitRangeDiffAsync(string workingDirectory, string fromCommit, string? toCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<GitDiffSummary?> GetDiffSummaryAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<GitDiffSummary?>(null);
		public override Task<IReadOnlyList<GitBranchInfo>> GetBranchesAsync(string workingDirectory, bool includeRemote = true, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GitBranchInfo>>([]);
		public override string? ExtractGitHubRepository(string? remoteUrl) => null;
		public override Task<GitWorkingTreeStatus> GetWorkingTreeStatusAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(new GitWorkingTreeStatus());
		public override Task<bool> IsGitHubCliAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> IsGitHubCliAuthenticatedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
	}

	private sealed class FakeIdeaService(GlobalIdeasProcessingStatus? globalProcessingStatus = null) : FakeIdeaServiceBase
	{
		private readonly GlobalIdeasProcessingStatus _globalProcessingStatus = globalProcessingStatus ?? new GlobalIdeasProcessingStatus();
		public override Task<IEnumerable<Idea>> GetByProjectIdAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Idea>>([]);
		public override Task<ProjectIdeasListResult> GetPagedByProjectIdAsync(Guid projectId, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default) => Task.FromResult(new ProjectIdeasListResult());
		public override Task<Idea?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<Idea?>(null);
		public override Task<Idea?> GetNextUnprocessedAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<Idea?>(null);
		public override Task<Job?> ConvertToJobAsync(Guid ideaId, IdeaProcessingOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult<Job?>(null);
		public override Task<bool> CompleteIdeaFromJobAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> HandleJobCompletionAsync(Guid jobId, bool success, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<Idea?> GetByJobIdAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.FromResult<Idea?>(null);
		public override Task<IdeaAttachment?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default) => Task.FromResult<IdeaAttachment?>(null);
		public override Task StartProcessingAsync(Guid projectId, IdeaProcessingOptions? options = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public override Task StopProcessingAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public override Task<bool> IsProcessingActiveAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> ProcessNextIdeaIfReadyAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<IEnumerable<Guid>> GetActiveProcessingProjectsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Guid>>([]);
		public override Task RecoverStuckIdeasAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public override Task<GlobalIdeasProcessingStatus> GetGlobalProcessingStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(_globalProcessingStatus);
		public override Task<GlobalQueueSnapshot> GetGlobalQueueSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult(new GlobalQueueSnapshot());
		public override Task StartAllProcessingAsync(IdeaProcessingOptions? options = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public override Task StopAllProcessingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public override Task<SuggestIdeasResult> SuggestIdeasFromCodebaseAsync(Guid projectId, SuggestIdeasRequest? request = null, CancellationToken cancellationToken = default) => Task.FromResult(new SuggestIdeasResult());
	}

	private sealed class StaticJsonHandler(Dictionary<Guid, ProviderUsageSummary> usageSummaries) : HttpMessageHandler
	{
		private readonly Dictionary<Guid, ProviderUsageSummary> _usageSummaries = usageSummaries;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			if (request.RequestUri?.AbsolutePath == "/api/providers/usage-summaries")
			{
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
				{
					Content = JsonContent.Create(_usageSummaries)
				});
			}

			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
		}
	}

	/// <summary>Serves stored usage, and a probe that saves what it read the way the server does.</summary>
	private sealed class UsageRefreshHandler(Dictionary<Guid, ProviderUsageSummary> usageSummaries) : HttpMessageHandler
	{
		private readonly Dictionary<Guid, ProviderUsageSummary> _usageSummaries = usageSummaries;

		public Func<Guid, UsageRefreshResult> RefreshResult { get; init; } = _ => new UsageRefreshResult { Success = false, IsSupported = false };
		public List<Guid> RefreshedProviderIds { get; } = [];
		public int SummaryReloads { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var path = request.RequestUri?.AbsolutePath ?? string.Empty;
			if (request.Method == HttpMethod.Get && path == "/api/providers/usage-summaries")
			{
				SummaryReloads++;
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_usageSummaries) });
			}

			var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
			if (request.Method == HttpMethod.Post && segments is ["api", "providers", var id, "usage", "refresh"] && Guid.TryParse(id, out var providerId))
			{
				RefreshedProviderIds.Add(providerId);
				var result = RefreshResult(providerId);
				if (result.Summary != null)
				{
					_usageSummaries[providerId] = result.Summary;
				}

				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) });
			}

			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
		}
	}

	private sealed class TestNavigationManager : NavigationManager
	{
		public TestNavigationManager()
		{
			Initialize("http://localhost/", "http://localhost/");
		}

		protected override void NavigateToCore(string uri, bool forceLoad)
		{
			Uri = ToAbsoluteUri(uri).ToString();
		}
	}

	private sealed class NoOpJsRuntime : IJSRuntime
	{
		public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
			=> ValueTask.FromResult(default(TValue)!);

		public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
			=> ValueTask.FromResult(default(TValue)!);
	}
}

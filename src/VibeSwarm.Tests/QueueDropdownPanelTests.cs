using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

public sealed class QueueDropdownPanelTests
{
	[Fact]
	public void QueueDropdownPanel_RendersRunningJobsAndUpcomingIdeas()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				UpcomingIdeasCount = 2,
				ProjectsCurrentlyProcessing = 1,
				RunningJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						Title = "Fix auth refresh",
						GoalPrompt = "Fix auth refresh",
						Status = JobStatus.Processing,
						ProviderName = "Claude",
						CurrentActivity = "Running tests"
					}
				],
				UpcomingIdeas =
				[
					new GlobalQueueIdeaSummary
					{
						IdeaId = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Beta",
						Description = "Add queue controls to navbar",
						IsProjectProcessing = true
					},
					new GlobalQueueIdeaSummary
					{
						IdeaId = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Gamma",
						Description = "Tighten mobile spacing",
						IsProjectProcessing = false
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		Assert.Contains("Queue", cut.Markup);
		Assert.Contains("1 running", cut.Markup);
		Assert.Contains("2 upcoming", cut.Markup);
		Assert.Contains(">Running<", cut.Markup);
		Assert.Contains("Upcoming ideas", cut.Markup);
		Assert.Contains("Fix auth refresh", cut.Markup);
		Assert.Contains("Running tests", cut.Markup);
		Assert.Contains("Add queue controls to navbar", cut.Markup);
		Assert.Contains("Queued", cut.Markup);
		Assert.Contains("Pending", cut.Markup);
		Assert.Contains("All jobs", cut.Markup);
	}

	[Fact]
	public void QueueDropdownPanel_ShowsQueuedBadge_ForStartedIdeasWithQueuedJobs()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				UpcomingIdeasCount = 1,
				UpcomingIdeas =
				[
					new GlobalQueueIdeaSummary
					{
						IdeaId = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						Description = "Queued started idea",
						HasQueuedJob = true,
						IsProjectProcessing = false
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		Assert.Contains("Queued started idea", cut.Markup);
		Assert.Contains("Queued", cut.Markup);
		Assert.DoesNotContain("Pending", cut.Markup);
	}

	[Fact]
	public void QueueDropdownPanel_ShowsQueuedJobsSection_ForPendingDirectJobs()
	{
		var jobId = Guid.NewGuid();
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				QueuedJobsCount = 2,
				QueuedJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = jobId,
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						Title = "Add dark mode",
						GoalPrompt = "Add dark mode",
						Status = JobStatus.New,
						ProviderName = "Claude"
					},
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Beta",
						GoalPrompt = "Fix login bug",
						Status = JobStatus.Pending
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		Assert.Contains(">Queued<", cut.Markup);
		Assert.Contains("Add dark mode", cut.Markup);
		Assert.Contains("Fix login bug", cut.Markup);
		Assert.Contains("2 queued", cut.Markup);
		// Badge count should reflect queued jobs
		Assert.Equal("2 queue items", cut.Find(".notification-bell-badge").GetAttribute("aria-label"));
	}

	[Fact]
	public void QueueDropdownPanel_BadgeCount_OnlyCountsRunningAndQueuedJobs()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				QueuedJobsCount = 3,
				UpcomingIdeasCount = 2,
				ProjectsCurrentlyProcessing = 1,
				RunningJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						GoalPrompt = "Running job",
						Status = JobStatus.Processing
					}
				],
				QueuedJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Beta",
						GoalPrompt = "Queued job",
						Status = JobStatus.New
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		Assert.Equal("4 queue items", cut.Find(".notification-bell-badge").GetAttribute("aria-label"));
		Assert.Contains("1 running", cut.Markup);
		Assert.Contains("3 queued", cut.Markup);
		Assert.Contains("2 upcoming", cut.Markup);
	}

	[Fact]
	public void QueueDropdownPanel_ShowsStatusIconsInsteadOfBadges_ForJobs()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 3,
				QueuedJobsCount = 1,
				ProjectsCurrentlyProcessing = 1,
				RunningJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						GoalPrompt = "Busy job",
						Status = JobStatus.Processing,
						CurrentActivity = "Editing files"
					},
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Beta",
						GoalPrompt = "Paused job",
						Status = JobStatus.Paused
					},
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Gamma",
						GoalPrompt = "Stalled job",
						Status = JobStatus.Stalled
					}
				],
				QueuedJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Delta",
						GoalPrompt = "Waiting job",
						Status = JobStatus.New
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		var rows = cut.FindAll("a.list-group-item[href^='/jobs/view/']");
		Assert.Equal(4, rows.Count);
		Assert.Empty(cut.FindAll(".list-group-item .badge"));

		Assert.NotNull(rows[0].QuerySelector(".spinner-border"));
		Assert.Contains("Editing files", rows[0].TextContent);
		Assert.NotNull(rows[1].QuerySelector(".bi-chat-dots-fill[title='Waiting for your reply']"));
		Assert.NotNull(rows[2].QuerySelector(".bi-exclamation-lg[title='Stalled']"));
		Assert.NotNull(rows[3].QuerySelector(".bi-hourglass-split[title='Queued']"));
		Assert.Contains("Delta", rows[3].TextContent);
	}

	[Fact]
	public void QueueDropdownPanel_ShowsTheProjectAndState_OfUpcomingIdeas()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				UpcomingIdeasCount = 2,
				ProjectsCurrentlyProcessing = 1,
				UpcomingIdeas =
				[
					new GlobalQueueIdeaSummary
					{
						IdeaId = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						Description = "Picked up next",
						IsProjectProcessing = true
					},
					new GlobalQueueIdeaSummary
					{
						IdeaId = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Beta",
						Description = "Waiting for a start",
						IsProjectProcessing = false
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		var rows = cut.FindAll("a.list-group-item[href^='/projects/']");
		Assert.Equal(2, rows.Count);
		Assert.Empty(cut.FindAll(".list-group-item .badge"));
		Assert.Equal("AL", rows[0].QuerySelector(".app-project-mark")?.TextContent);
		Assert.Contains("Queued", rows[0].TextContent);
		Assert.Equal("BE", rows[1].QuerySelector(".app-project-mark")?.TextContent);
		Assert.Contains("Pending", rows[1].TextContent);
	}

	[Fact]
	public void QueueDropdownPanel_IdleQueue_DoesNotOfferStop()
	{
		using var context = CreateContext(new FakeIdeaService());
		var cut = context.Render<QueueDropdownPanel>();

		Assert.DoesNotContain("Stop queue", cut.Markup);
		Assert.DoesNotContain("Start queued ideas", cut.Markup);
		Assert.Contains("Idle", cut.Markup);
		Assert.Contains("All jobs", cut.Markup);
	}

	[Fact]
	public void QueueDropdownPanel_IdleQueueWithIdeas_OffersStartInsteadOfStop()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				UpcomingIdeasCount = 1,
				UpcomingIdeas =
				[
					new GlobalQueueIdeaSummary
					{
						IdeaId = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						Description = "Next idea"
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		Assert.DoesNotContain("Stop queue", cut.Markup);
		var start = cut.FindAll("button").Single(button => button.TextContent.Contains("Start queued ideas"));
		Assert.Contains("btn-solid", start.ClassList);
		Assert.Contains("theme-primary", start.ClassList);
	}

	[Fact]
	public void QueueDropdownPanel_QueuedJobsWaiting_OfferStop()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				QueuedJobsCount = 1,
				QueuedJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						GoalPrompt = "About to start",
						Status = JobStatus.Pending
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		Assert.Contains("Stop queue", cut.Markup);
		Assert.Contains("Running", cut.Find(".badge:not(.notification-bell-badge)").TextContent);
	}

	[Fact]
	public void QueueDropdownPanel_StartQueue_StartsGlobalProcessing()
	{
		var ideaService = new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 0,
				UpcomingIdeasCount = 2,
				ProjectsCurrentlyProcessing = 0,
				UpcomingIdeas =
				[
					new GlobalQueueIdeaSummary
					{
						IdeaId = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						Description = "Queue me"
					}
				]
			},
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				UpcomingIdeasCount = 1,
				ProjectsCurrentlyProcessing = 1
			});

		using var context = CreateContext(ideaService);
		var cut = context.Render<QueueDropdownPanel>();

		cut.FindAll("button").Single(button => button.TextContent.Contains("Start queued ideas")).Click();

		Assert.Equal(1, ideaService.StartAllProcessingCalls);
		Assert.Contains("Stop queue", cut.Markup);
	}

	[Fact]
	public void QueueDropdownPanel_PausedQueue_StartsAgainFromOneButton()
	{
		var queueControl = new FakeQueueControl(isPaused: true);
		using var context = CreateContext(new FakeIdeaService(), queueControl: queueControl);
		var cut = context.Render<QueueDropdownPanel>();

		Assert.Contains("Stopped", cut.Markup);
		cut.FindAll("button").Single(button => button.TextContent.Contains("Start queue")).Click();

		Assert.Equal(1, queueControl.ResumeCalls);
	}

	[Fact]
	public void QueueDropdownPanel_StopQueue_StopsGlobalProcessing()
	{
		var ideaService = new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				UpcomingIdeasCount = 1,
				ProjectsCurrentlyProcessing = 1,
				RunningJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(),
						ProjectId = Guid.NewGuid(),
						ProjectName = "Alpha",
						GoalPrompt = "Keep going",
						Status = JobStatus.Processing
					}
				]
			},
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				UpcomingIdeasCount = 1,
				ProjectsCurrentlyProcessing = 0
			});

		var queueControl = new FakeQueueControl(runningJobs: 1);
		using var context = CreateContext(ideaService, queueControl: queueControl);
		var cut = context.Render<QueueDropdownPanel>();

		cut.FindAll("button").Single(button => button.TextContent.Contains("Stop queue")).Click();

		// Stopping means both: no new jobs start, and ideas stop feeding the queue.
		Assert.Equal(1, queueControl.PauseCalls);
		Assert.False(queueControl.LastPauseCancelledRunningJobs);
		Assert.Equal(1, ideaService.StopAllProcessingCalls);
		Assert.Contains("Start queue", cut.Markup);
	}

	[Fact]
	public void QueueDropdownPanel_WhenPaused_OffersToStopTheJobsStillRunning()
	{
		var queueControl = new FakeQueueControl(isPaused: true, runningJobs: 2);
		using var context = CreateContext(new FakeIdeaService(), queueControl: queueControl);
		var cut = context.Render<QueueDropdownPanel>();

		cut.FindAll("button").Single(button => button.TextContent.Contains("Also stop 2 jobs")).Click();

		Assert.True(queueControl.LastPauseCancelledRunningJobs);
	}

	[Fact]
	public void QueueDropdownPanel_CompactMode_UsesStaticMenuDisplay()
	{
		using var context = CreateContext(new FakeIdeaService());
		var cut = context.Render<QueueDropdownPanel>(parameters => parameters
			.Add(component => component.Compact, true));

		var toggle = cut.Find("button[title='Queue']");
		var wrapper = cut.Find("div.mobile-header-dropdown");
		var menu = cut.Find("div.menu");

		Assert.Equal("menu", toggle.GetAttribute("data-bs-toggle"));
		Assert.Equal("static", toggle.GetAttribute("data-bs-display"));
		Assert.Contains("mobile-header-dropdown", menu.ParentElement!.ClassList);
		Assert.NotNull(wrapper);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void QueueDropdownPanel_Menu_SlidesInFromItsToggleWithAShadow(bool openUpward)
	{
		using var context = CreateContext(new FakeIdeaService());
		var cut = context.Render<QueueDropdownPanel>(parameters => parameters
			.Add(component => component.OpenUpward, openUpward));

		var menu = cut.Find("div.menu");

		Assert.Contains("menu-panel", menu.ClassList);
		Assert.Equal(openUpward, menu.ClassList.Contains("menu-panel-up"));
		Assert.Contains("shadow-xl", menu.ClassList);
	}

	[Fact]
	public async Task QueueDropdownPanel_RefreshRequest_UpdatesBadgeWithoutToggle()
	{
		var queuePanelStateService = new QueuePanelStateService();
		var ideaService = new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				QueuedJobsCount = 1,
				UpcomingIdeasCount = 1,
				ProjectsCurrentlyProcessing = 1
			},
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 0,
				QueuedJobsCount = 1,
				UpcomingIdeasCount = 1,
				ProjectsCurrentlyProcessing = 0
			});

		using var context = CreateContext(ideaService, queuePanelStateService);
		var cut = context.Render<QueueDropdownPanel>();

		Assert.Equal("2 queue items", cut.Find(".notification-bell-badge").GetAttribute("aria-label"));

		await cut.InvokeAsync(queuePanelStateService.RequestRefreshAsync);

		cut.WaitForAssertion(() =>
		{
			Assert.Equal("1 queue item", cut.Find(".notification-bell-badge").GetAttribute("aria-label"));
			Assert.Contains("Start queued ideas", cut.Markup);
		});
	}

	[Fact]
	public void QueueDropdownPanel_JobsWaitingOnTheUser_GetTheirOwnSection()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				// The server counts paused and stalled jobs as running.
				RunningJobsCount = 3,
				QueuedJobsCount = 1,
				RunningJobs =
				[
					new GlobalQueueJobSummary { Id = Guid.NewGuid(), ProjectName = "Alpha", GoalPrompt = "Busy job", Status = JobStatus.Processing },
					new GlobalQueueJobSummary { Id = Guid.NewGuid(), ProjectName = "Beta", GoalPrompt = "Paused job", Status = JobStatus.Paused },
					new GlobalQueueJobSummary { Id = Guid.NewGuid(), ProjectName = "Gamma", GoalPrompt = "Stalled job", Status = JobStatus.Stalled }
				],
				QueuedJobs =
				[
					new GlobalQueueJobSummary { Id = Guid.NewGuid(), ProjectName = "Delta", GoalPrompt = "Waiting job", Status = JobStatus.New }
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		var sections = cut.FindAll("section");
		Assert.Equal(["Running", "Needs you", "Queued"], sections.Select(section => section.QuerySelector("h2")!.TextContent.Trim()));
		Assert.Contains("Busy job", sections[0].TextContent);
		Assert.DoesNotContain("Paused job", sections[0].TextContent);

		var needsYouRows = sections[1].QuerySelectorAll("a.list-group-item");
		Assert.Equal(2, needsYouRows.Length);
		Assert.Equal("Waiting for your reply · Beta", needsYouRows[0].QuerySelector(".fg-emphasis-warning")!.TextContent.Trim());
		Assert.Equal("Stalled · Gamma", needsYouRows[1].QuerySelector(".fg-emphasis-warning")!.TextContent.Trim());

		var summary = cut.Find("div.menu p.small.fg-1");
		Assert.Equal("1 running · 2 need you · 1 queued", System.Text.RegularExpressions.Regex.Replace(summary.TextContent, @"\s+", " ").Trim());
		Assert.Equal(3, summary.QuerySelectorAll(".text-nowrap").Length);
	}

	[Fact]
	public void QueueDropdownPanel_EveryRowHasTheSameShape()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				QueuedJobsCount = 1,
				UpcomingIdeasCount = 1,
				RunningJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(), ProjectName = "Alpha", GoalPrompt = "Busy job", Status = JobStatus.Processing,
						CreatedAt = DateTime.UtcNow.AddHours(-3), StartedAt = DateTime.UtcNow.AddMinutes(-5)
					}
				],
				QueuedJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(), ProjectName = "", GoalPrompt = "Waiting job", Status = JobStatus.Pending,
						CreatedAt = DateTime.UtcNow.AddHours(-2)
					}
				],
				UpcomingIdeas =
				[
					new GlobalQueueIdeaSummary { IdeaId = Guid.NewGuid(), ProjectId = Guid.NewGuid(), ProjectName = "Gamma", Description = "An idea" }
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		var rows = cut.FindAll("a.list-group-item");
		Assert.Equal(3, rows.Count);
		foreach (var row in rows)
		{
			Assert.NotNull(row.QuerySelector(".fw-medium.text-truncate"));
			Assert.NotNull(row.QuerySelector(".small.fg-1.text-truncate"));
			Assert.NotNull(row.QuerySelector(".bi-chevron-right"));
			Assert.NotNull(row.QuerySelector("span.small.fg-1.flex-shrink-0"));
		}

		// The trailing fact is how long a job has run or waited, not a repeat of its section.
		Assert.Equal("5m", rows[0].QuerySelector("span.small.fg-1.flex-shrink-0")!.TextContent.Trim());
		Assert.Contains("Alpha · Working…", rows[0].TextContent);
		Assert.Equal("2h", rows[1].QuerySelector("span.small.fg-1.flex-shrink-0")!.TextContent.Trim());
		Assert.Contains("Unknown project", rows[1].TextContent);
	}

	[Fact]
	public void QueueDropdownPanel_RunningJob_SaysWhatItsAgentIsDoing()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				RunningJobsCount = 1,
				RunningJobs =
				[
					new GlobalQueueJobSummary
					{
						Id = Guid.NewGuid(), ProjectName = "Alpha", GoalPrompt = "Busy job", Status = JobStatus.Processing,
						CurrentActivity = "Running tool: Bash", ActivityHeadline = "Running tests…", ActivityProgress = "Step 2 of 5",
						CreatedAt = DateTime.UtcNow.AddHours(-3), StartedAt = DateTime.UtcNow.AddMinutes(-5)
					}
				]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		var row = Assert.Single(cut.FindAll("a.list-group-item"));
		Assert.Contains("Alpha · Running tests… · Step 2 of 5", row.TextContent);
		Assert.DoesNotContain("Running tool: Bash", row.TextContent);
	}

	[Fact]
	public void QueueDropdownPanel_EmptyQueue_SaysSoWithoutACountLine()
	{
		using var context = CreateContext(new FakeIdeaService(new GlobalQueueSnapshot()));

		var cut = context.Render<QueueDropdownPanel>();

		Assert.Contains("Nothing running or queued", cut.Markup);
		Assert.Empty(cut.FindAll("section"));
		// With nothing to press, All jobs sits under the empty message, not alone under the title.
		Assert.Single(cut.FindAll("a[href='/jobs']"));
		Assert.Contains("Nothing running or queued", cut.Find("a[href='/jobs']").ParentElement!.TextContent);
		Assert.DoesNotContain("0 running", cut.Markup);
		Assert.Contains("theme-secondary", cut.Find(".badge:not(.notification-bell-badge)").ClassList);
	}

	[Fact]
	public void QueueDropdownPanel_StoppedQueue_SaysStoppedLikeItsButton()
	{
		using var context = CreateContext(new FakeIdeaService(), queueControl: new FakeQueueControl(isPaused: true));

		var cut = context.Render<QueueDropdownPanel>();

		var status = cut.Find(".badge:not(.notification-bell-badge)");
		Assert.Equal("Stopped", status.TextContent.Trim());
		Assert.Contains("theme-warning", status.ClassList);
	}

	[Fact]
	public void QueueDropdownPanel_Menu_CapsItsHeightAndScrollsTheList()
	{
		using var context = CreateContext(new FakeIdeaService(
			new GlobalQueueSnapshot
			{
				QueuedJobsCount = 1,
				QueuedJobs = [new GlobalQueueJobSummary { Id = Guid.NewGuid(), ProjectName = "Alpha", GoalPrompt = "Waiting job", Status = JobStatus.New }]
			}));

		var cut = context.Render<QueueDropdownPanel>();

		var menu = cut.Find("div.menu");
		Assert.Contains("--bs-menu-max-height", menu.GetAttribute("style"));
		Assert.Contains("overflow-hidden", menu.ClassList);
		var scroller = menu.QuerySelector(".overflow-y-auto");
		Assert.NotNull(scroller);
		Assert.NotNull(scroller!.QuerySelector("section"));
		Assert.Single(cut.FindAll("a[href='/jobs']"));
	}

	private static BunitContext CreateContext(
		FakeIdeaService ideaService,
		QueuePanelStateService? queuePanelStateService = null,
		FakeQueueControl? queueControl = null)
	{
		var context = new BunitContext();
		context.Services.AddLogging();
		context.Services.AddSingleton<IIdeaService>(ideaService);
		context.Services.AddSingleton<IJobQueueControlService>(queueControl ?? new FakeQueueControl());
		context.Services.AddSingleton<NotificationService>();
		context.Services.AddSingleton(queuePanelStateService ?? new QueuePanelStateService());
		context.Services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());
		return context;
	}

	/// <summary>Records what the panel asked the queue to do.</summary>
	private sealed class FakeQueueControl : IJobQueueControlService
	{
		public FakeQueueControl(bool isPaused = false, int runningJobs = 0)
		{
			State = new JobQueueState { IsPaused = isPaused, RunningJobs = runningJobs };
		}

		public JobQueueState State { get; private set; }
		public int PauseCalls { get; private set; }
		public int ResumeCalls { get; private set; }
		public bool LastPauseCancelledRunningJobs { get; private set; }

		public Task<JobQueueState> GetStateAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult(State);

		public Task<JobQueueState> PauseAsync(string? reason = null, bool cancelRunningJobs = false, CancellationToken cancellationToken = default)
		{
			PauseCalls++;
			LastPauseCancelledRunningJobs = cancelRunningJobs;
			State = new JobQueueState { IsPaused = true, PausedReason = reason, RunningJobs = State.RunningJobs };
			return Task.FromResult(State);
		}

		public Task<JobQueueState> ResumeAsync(CancellationToken cancellationToken = default)
		{
			ResumeCalls++;
			State = new JobQueueState { IsPaused = false, RunningJobs = State.RunningJobs };
			return Task.FromResult(State);
		}

		public Task<ProjectQueueState> GetProjectStateAsync(Guid projectId, CancellationToken cancellationToken = default)
			=> Task.FromResult(new ProjectQueueState { ProjectId = projectId });

		public Task<ProjectQueueState> PauseProjectAsync(Guid projectId, CancellationToken cancellationToken = default)
			=> Task.FromResult(new ProjectQueueState { ProjectId = projectId, IsProjectPaused = true });

		public Task<ProjectQueueState> ResumeProjectAsync(Guid projectId, CancellationToken cancellationToken = default)
			=> Task.FromResult(new ProjectQueueState { ProjectId = projectId });
	}

	private sealed class FakeIdeaService(params GlobalQueueSnapshot[] snapshots) : FakeIdeaServiceBase
	{
		private readonly Queue<GlobalQueueSnapshot> _snapshots = new(snapshots.Length == 0 ? [new GlobalQueueSnapshot()] : snapshots);

		public int StartAllProcessingCalls { get; private set; }
		public int StopAllProcessingCalls { get; private set; }

		public override Task<IEnumerable<Idea>> GetByProjectIdAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Idea>>([]);
		public override Task<ProjectIdeasListResult> GetPagedByProjectIdAsync(Guid projectId, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default) => Task.FromResult(new ProjectIdeasListResult());
		public override Task<Idea?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<Idea?>(null);
		public override Task<Idea> CreateAsync(Idea idea, CancellationToken cancellationToken = default) => Task.FromResult(idea);
		public override Task<Idea> CreateAsync(CreateIdeaRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new Idea());
		public override Task<Idea> UpdateAsync(Idea idea, CancellationToken cancellationToken = default) => Task.FromResult(idea);
		public override Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => Task.CompletedTask;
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
		public override Task ReorderIdeasAsync(Guid projectId, IEnumerable<Guid> ideaIdsInOrder, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public override Task<Idea> CopyToProjectAsync(Guid ideaId, Guid targetProjectId, CancellationToken cancellationToken = default) => Task.FromResult(new Idea());
		public override Task<Idea> MoveToProjectAsync(Guid ideaId, Guid targetProjectId, CancellationToken cancellationToken = default) => Task.FromResult(new Idea());
		public override Task<GlobalIdeasProcessingStatus> GetGlobalProcessingStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(new GlobalIdeasProcessingStatus());
		public override Task<GlobalQueueSnapshot> GetGlobalQueueSnapshotAsync(CancellationToken cancellationToken = default)
		{
			if (_snapshots.Count > 1)
			{
				return Task.FromResult(_snapshots.Dequeue());
			}

			return Task.FromResult(_snapshots.Peek());
		}

		public override Task StartAllProcessingAsync(IdeaProcessingOptions? options = null, CancellationToken cancellationToken = default)
		{
			StartAllProcessingCalls++;
			return Task.CompletedTask;
		}

		public override Task StopAllProcessingAsync(CancellationToken cancellationToken = default)
		{
			StopAllProcessingCalls++;
			return Task.CompletedTask;
		}

		public override Task<SuggestIdeasResult> SuggestIdeasFromCodebaseAsync(Guid projectId, SuggestIdeasRequest? request = null, CancellationToken cancellationToken = default)
			=> Task.FromResult(new SuggestIdeasResult());
	}

	private sealed class NoOpJsRuntime : IJSRuntime
	{
		public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
			=> ValueTask.FromResult(default(TValue)!);

		public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
			=> ValueTask.FromResult(default(TValue)!);
	}
}

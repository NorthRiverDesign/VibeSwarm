using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Client.Pages;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Inference;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

public sealed class ProjectDetailTabMergeTests
{
	[Fact]
	public void ProjectDetail_RendersUnifiedJobsTabWithIdeaComposerAndLists()
	{
		using var context = CreateContext(
			ideas: [new Idea { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Description = "Existing idea" }],
			jobs: [new JobSummary { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Title = "Existing job", GoalPrompt = "Existing job", Status = JobStatus.Completed, CreatedAt = DateTime.UtcNow }]);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));

		cut.WaitForAssertion(() =>
		{
			var tabLabels = cut.FindAll("ul.nav button.nav-link")
				.Select(button => button.TextContent.Trim())
				.ToList();

			Assert.Contains("flex-nowrap overflow-x-auto overflow-y-hidden overscroll-contain", cut.Markup);
			Assert.DoesNotContain(tabLabels, label => label.StartsWith("Ideas", StringComparison.Ordinal));
			Assert.Contains(tabLabels, label => label.StartsWith("Jobs", StringComparison.Ordinal));
			Assert.Equal(4, tabLabels.Count);

			var createJobButtons = cut.FindAll("button")
				.Count(button => button.TextContent.Contains("New job with options", StringComparison.Ordinal));
			Assert.Equal(1, createJobButtons);
			Assert.Single(cut.FindAll("button.menu-item"), button => button.TextContent.Contains("Run a template", StringComparison.Ordinal));

			var markup = cut.Markup;
			Assert.Contains("Add an idea", markup);
			Assert.Contains("Existing idea", markup);
			Assert.Contains("Existing job", markup);
			Assert.Empty(cut.FindAll("[aria-label='Pagination']"));

			Assert.True(markup.IndexOf("Add an idea", StringComparison.Ordinal) < markup.IndexOf("Existing idea", StringComparison.Ordinal));
			Assert.True(markup.IndexOf("Existing idea", StringComparison.Ordinal) < markup.IndexOf("Existing job", StringComparison.Ordinal));
		});
	}

	[Fact]
	public void ProjectDetail_LeavesTheRunningJobsIdeaOutOfUpNext()
	{
		var runningJob = CreateJob("Add a link back to the project");
		runningJob.Status = JobStatus.Processing;
		runningJob.StartedAt = DateTime.UtcNow;
		var jobService = new FakeJobService([runningJob]) { ActiveJob = runningJob };
		using var context = CreateContext(
			ideas:
			[
				new Idea { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Description = "Add a link back to the project", JobId = runningJob.Id, IsProcessing = true, SortOrder = 0 },
				new Idea { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Description = "Waiting idea", SortOrder = 1 }
			],
			jobs: [],
			jobService: jobService);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));

		cut.WaitForAssertion(() =>
		{
			var running = cut.Find("section[aria-label='Running']");
			Assert.Contains("Add a link back to the project", running.TextContent);

			var upNextRows = cut.FindAll("section[aria-label='Up next'] .list-group-item")
				.Select(row => row.TextContent)
				.ToList();
			var row = Assert.Single(upNextRows);
			Assert.Contains("Waiting idea", row);
		});
	}

	[Fact]
	public void ProjectDetail_HidesUpNextWhenItsOnlyIdeaIsRunning()
	{
		var runningJob = CreateJob("Add a link back to the project");
		runningJob.Status = JobStatus.Processing;
		runningJob.StartedAt = DateTime.UtcNow;
		var jobService = new FakeJobService([runningJob]) { ActiveJob = runningJob };
		using var context = CreateContext(
			ideas: [new Idea { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Description = "Add a link back to the project", JobId = runningJob.Id, IsProcessing = true }],
			jobs: [],
			jobService: jobService);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));

		cut.WaitForAssertion(() =>
		{
			Assert.Single(cut.FindAll("section[aria-label='Running']"));
			Assert.Empty(cut.FindAll("section[aria-label='Up next']"));
		});
	}

	[Fact]
	public void ProjectDetail_HidesIdeasEmptyStateWhenUnifiedJobsTabHasNoIdeas()
	{
		using var context = CreateContext(
			ideas: [],
			jobs: [new JobSummary { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Title = "Existing job", GoalPrompt = "Existing job", Status = JobStatus.Completed, CreatedAt = DateTime.UtcNow }]);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));

		cut.WaitForAssertion(() =>
		{
			var markup = cut.Markup;
			Assert.Contains("Add an idea", markup);
			Assert.Contains("Existing job", markup);
			Assert.DoesNotContain("No ideas yet", markup);
		});
	}

	[Fact]
	public void ProjectDetail_KeepsJobsEmptyStateInUnifiedJobsTabWhenNoJobsExist()
	{
		using var context = CreateContext(
			ideas: [],
			jobs: []);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));

		cut.WaitForAssertion(() =>
		{
			var markup = cut.Markup;
			Assert.Contains("Add an idea", markup);
			Assert.Contains("No jobs yet", markup);
			Assert.DoesNotContain("No ideas yet", markup);
		});
	}

	[Fact]
	public void ProjectDetail_SetUpLocalEnvironment_QueuesSetupJobAndOpensIt()
	{
		var jobService = new FakeJobService([]);
		using var context = CreateContext(ideas: [], jobs: [], jobService);
		var navigation = context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("ul.nav button.nav-link")));
		cut.FindAll("ul.nav button.nav-link").Single(button => button.TextContent.Trim() == "Environments").Click();

		// Providers load after the tabs appear, and the row shows its subtitle only once they have.
		cut.WaitForAssertion(() =>
		{
			var setupRow = cut.FindAll("button.list-group-item").Single(button => button.TextContent.Contains("Set up local environment", StringComparison.Ordinal));
			Assert.Contains("so it runs on this machine", setupRow.TextContent);
		});
		cut.FindAll("button.list-group-item").Single(button => button.TextContent.Contains("Set up local environment", StringComparison.Ordinal)).Click();

		// The row only asks: confirming is what starts the job.
		cut.WaitForAssertion(() =>
		{
			var dialog = cut.Find("dialog");
			Assert.Contains("Start a job now to get VibeSwarm running on this machine?", dialog.TextContent);
			Assert.Contains("GitHub Copilot sets up config", dialog.TextContent);
		});
		Assert.Empty(jobService.CreatedJobs);
		cut.FindAll("dialog button").Single(button => button.TextContent.Trim() == "Start job").Click();

		cut.WaitForAssertion(() =>
		{
			var job = Assert.Single(jobService.CreatedJobs);
			Assert.Equal(TestProject.Id, job.ProjectId);
			// It names no provider: the server runs it on the project's Build profile.
			Assert.Equal(Guid.Empty, job.ProviderId);
			Assert.True(LocalEnvironmentSetup.IsSetupJob(job));
			Assert.EndsWith($"/jobs/view/{job.Id}", navigation.Uri);
		});
	}

	[Fact]
	public void ProjectDetail_SetUpLocalEnvironment_CancelLeavesNoJob()
	{
		var jobService = new FakeJobService([]);
		using var context = CreateContext(ideas: [], jobs: [], jobService);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("ul.nav button.nav-link")));
		cut.FindAll("ul.nav button.nav-link").Single(button => button.TextContent.Trim() == "Environments").Click();

		cut.WaitForAssertion(() =>
		{
			var setupRow = cut.FindAll("button.list-group-item").Single(button => button.TextContent.Contains("Set up local environment", StringComparison.Ordinal));
			Assert.Contains("so it runs on this machine", setupRow.TextContent);
		});
		cut.FindAll("button.list-group-item").Single(button => button.TextContent.Contains("Set up local environment", StringComparison.Ordinal)).Click();
		cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("dialog")));
		cut.FindAll("dialog button").Single(button => button.TextContent.Trim() == "Cancel").Click();

		cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("dialog")));
		Assert.Empty(jobService.CreatedJobs);
	}

	[Fact]
	public void ProjectDetail_ShowsGitInfoWhileJobsLoad_ThenCommitsBehindOriginSyncs()
	{
		var jobService = new FakeJobService([]) { JobsLoadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
		var versionControl = new FakeVersionControlService(
			isRepository: true,
			new GitRemoteSyncStatus { RemoteBranch = "origin/main", CommitsBehind = 3, IsRemoteReachable = true });
		using var context = CreateContext(ideas: [], jobs: [], jobService, versionControl);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));

		// Jobs never finish loading here, so the header can only fill in if git doesn't wait for them.
		cut.WaitForAssertion(() =>
		{
			Assert.DoesNotContain("Checking Git", cut.Markup);
			Assert.Contains("Current branch: main", cut.Markup);
			Assert.False(cut.FindAll("ul.nav button.nav-link").Single(button => button.TextContent.Trim() == "Changes").HasAttribute("disabled"));
			Assert.Contains("3 commits behind origin", cut.Markup);
		});
		Assert.False(jobService.JobsLoadGate.Task.IsCompleted);

		// Sync re-reads the project's jobs first, so let them load.
		jobService.JobsLoadGate.SetResult();
		cut.FindAll("button").Single(button => button.TextContent.Trim() == "Sync").Click();

		cut.WaitForAssertion(() => Assert.Equal(1, versionControl.SyncCount));
	}

	[Fact]
	public void ProjectDetail_SyncButton_DoesNotSyncWhileAJobUsesTheCheckout()
	{
		var versionControl = new FakeVersionControlService(
			isRepository: true,
			new GitRemoteSyncStatus { RemoteBranch = "origin/main", CommitsBehind = 3, IsRemoteReachable = true });
		var jobService = new FakeJobService([]);
		using var context = CreateContext(ideas: [], jobs: [], jobService, versionControl);
		var notifications = context.Services.GetRequiredService<NotificationService>();

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.Contains("3 commits behind origin", cut.Markup));

		// A job is queued after the page loaded its jobs, so only a fresh read at tap time sees it.
		jobService.Jobs.Add(new JobSummary { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Title = "Queued job", GoalPrompt = "Queued job", Status = JobStatus.New, CreatedAt = DateTime.UtcNow });
		cut.FindAll("button").Single(button => button.TextContent.Trim() == "Sync").Click();

		cut.WaitForAssertion(() => Assert.Contains(notifications.Notifications, toast => toast.Message.Contains("a job is using this checkout", StringComparison.Ordinal)));
		Assert.Equal(0, versionControl.SyncCount);
	}

	[Fact]
	public async Task ProjectDetail_ShowsTheLastVisitAtOnce_ThenTheFreshJobs()
	{
		var jobService = new FakeJobService([CreateJob("Older job")]);
		using var context = CreateContext(ideas: [], jobs: [], jobService: jobService);
		context.Services.AddSingleton<ViewSnapshotCache>();

		var first = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		first.WaitForAssertion(() => Assert.Contains("Older job", first.Markup));
		// Leaving the page disposes it, as navigating away does.
		await context.DisposeComponentsAsync();

		jobService.Jobs.Clear();
		jobService.Jobs.Add(CreateJob("Newer job"));
		jobService.JobsLoadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		// Back on the page: the last visit shows straight away, with no placeholders, while the reload is held.
		var second = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		second.WaitForAssertion(() => Assert.Contains("Older job", second.Markup));
		Assert.Empty(second.FindComponents<SkeletonLoader>());
		Assert.False(jobService.JobsLoadGate.Task.IsCompleted);

		jobService.JobsLoadGate.SetResult();
		second.WaitForAssertion(() =>
		{
			Assert.Contains("Newer job", second.Markup);
			Assert.DoesNotContain("Older job", second.Markup);
		});
	}

	[Fact]
	public void ProjectDetail_BranchSwitch_WithNothingAtStake_ShowsCheckingThenSwitchesWithoutTheDialog()
	{
		var versionControl = CreateBranchVersionControl();
		using var context = CreateContext(ideas: [], jobs: [], versionControlService: versionControl);
		var notifications = context.Services.GetRequiredService<NotificationService>();

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.NotNull(FindBranchMenuItem(cut, "feature")));

		versionControl.UncommittedChangesCheckGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		ClickBranchMenuItem(cut, "feature");

		// While the check runs, the picker says so and no dialog opens.
		cut.WaitForAssertion(() => Assert.Contains("Checking…", cut.Markup));
		Assert.Empty(cut.FindAll("dialog"));
		Assert.Empty(versionControl.CheckedOutBranches);

		versionControl.UncommittedChangesCheckGate.SetResult();

		cut.WaitForAssertion(() =>
		{
			Assert.Equal(["feature"], versionControl.CheckedOutBranches);
			Assert.DoesNotContain("Checking…", cut.Markup);
			Assert.Contains(notifications.Notifications, toast => toast.Message.Contains("feature", StringComparison.Ordinal));
		});
		Assert.Empty(cut.FindAll("dialog"));
	}

	[Fact]
	public async Task ProjectDetail_BranchSwitch_WithUncommittedChanges_OpensTheDialogAndSwitchesOnlyWhenConfirmed()
	{
		var versionControl = CreateBranchVersionControl();
		versionControl.HasUncommittedChanges = true;
		using var context = CreateContext(ideas: [], jobs: [], versionControlService: versionControl);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.NotNull(FindBranchMenuItem(cut, "feature")));

		ClickBranchMenuItem(cut, "feature");

		cut.WaitForAssertion(() =>
		{
			var dialog = cut.Find("dialog");
			Assert.Contains("Uncommitted changes detected", dialog.TextContent);
			Assert.DoesNotContain("Safe to switch", dialog.TextContent);
		});
		Assert.Empty(versionControl.CheckedOutBranches);

		await cut.InvokeAsync(() => cut.Find("dialog").QuerySelectorAll("button")
			.Single(button => button.TextContent.Contains("Switch branch", StringComparison.Ordinal))
			.Click());

		cut.WaitForAssertion(() => Assert.Equal(["feature"], versionControl.CheckedOutBranches));
	}

	[Fact]
	public void ProjectDetail_BranchSwitch_WhileAJobUsesTheCheckout_OpensTheDialogInstead()
	{
		var versionControl = CreateBranchVersionControl();
		var jobService = new FakeJobService([]);
		using var context = CreateContext(ideas: [], jobs: [], jobService, versionControl);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.NotNull(FindBranchMenuItem(cut, "feature")));

		// Queued after the page loaded its jobs, so only a fresh read at tap time sees it.
		jobService.Jobs.Add(new JobSummary { Id = Guid.NewGuid(), ProjectId = TestProject.Id, Title = "Queued job", GoalPrompt = "Queued job", Status = JobStatus.New, CreatedAt = DateTime.UtcNow });
		ClickBranchMenuItem(cut, "feature");

		cut.WaitForAssertion(() => Assert.Contains("A job is using this checkout", cut.Find("dialog").TextContent));
		Assert.Empty(versionControl.CheckedOutBranches);
	}

	[Fact]
	public void ProjectDetail_BranchSwitch_WhenTheCheckFails_OpensTheDialogInsteadOfSwitching()
	{
		var versionControl = CreateBranchVersionControl();
		using var context = CreateContext(ideas: [], jobs: [], versionControlService: versionControl);

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.NotNull(FindBranchMenuItem(cut, "feature")));

		versionControl.UncommittedChangesCheckGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		versionControl.UncommittedChangesCheckGate.SetException(new InvalidOperationException("git status failed"));
		ClickBranchMenuItem(cut, "feature");

		cut.WaitForAssertion(() => Assert.Contains("Couldn't check whether it's safe to switch", cut.Find("dialog").TextContent));
		Assert.Empty(versionControl.CheckedOutBranches);
	}

	[Fact]
	public void ProjectDetail_BranchSwitch_WhenTheSwitchFails_ToastsTheErrorWithoutTheDialog()
	{
		var versionControl = CreateBranchVersionControl();
		versionControl.CheckoutResult = new GitOperationResult { Success = false, Error = "checkout exploded" };
		using var context = CreateContext(ideas: [], jobs: [], versionControlService: versionControl);
		var notifications = context.Services.GetRequiredService<NotificationService>();

		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.NotNull(FindBranchMenuItem(cut, "feature")));

		ClickBranchMenuItem(cut, "feature");

		cut.WaitForAssertion(() =>
		{
			Assert.Contains(notifications.Notifications, toast => toast.Message.Contains("checkout exploded", StringComparison.Ordinal));
			Assert.DoesNotContain("Switching…", cut.Markup);
			Assert.False(cut.Find("button[title='Current branch']").HasAttribute("disabled"));
		});
		Assert.Empty(cut.FindAll("dialog"));
	}

	[Fact]
	public async Task ProjectDetail_ChangesTab_ShowsTheLastJobsDiffAsSoonAsTheJobsArrive()
	{
		var jobService = new FakeJobService([]) { ProjectJobsLoadGate = new TaskCompletionSource() };
		jobService.ProjectJobs.Add(new Job
		{
			Id = Guid.NewGuid(),
			ProjectId = TestProject.Id,
			Title = "Committed job",
			GoalPrompt = "Committed job",
			Status = JobStatus.Completed,
			CompletedAt = DateTime.UtcNow,
			GitCommitHash = "abc1234",
			GitDiff = "diff --git a/committed.txt b/committed.txt\n--- a/committed.txt\n+++ b/committed.txt\n@@ -1 +1 @@\n-old\n+new\n"
		});
		using var context = CreateContext(ideas: [], jobs: [], jobService, new FakeVersionControlService(isRepository: true));
		var cut = context.Render<ProjectDetail>(parameters => parameters.Add(component => component.ProjectId, TestProject.Id));
		cut.WaitForAssertion(() => Assert.False(FindChangesTab(cut).HasAttribute("disabled")));

		var opening = cut.InvokeAsync(() => FindChangesTab(cut).ClickAsync(new()));
		cut.WaitForAssertion(() => Assert.Contains("No project changes are available to show", cut.Markup));
		jobService.ProjectJobsLoadGate.SetResult();

		// Well inside the ten-second poll, which used to be what filled the tab in.
		cut.WaitForAssertion(() => Assert.Contains("committed.txt", cut.Markup), TimeSpan.FromSeconds(5));
		await opening;
	}

	private static AngleSharp.Dom.IElement FindChangesTab(IRenderedComponent<ProjectDetail> cut) =>
		cut.FindAll("ul.nav button.nav-link").Single(button => button.TextContent.Trim().StartsWith("Changes", StringComparison.Ordinal));

	private static FakeVersionControlService CreateBranchVersionControl() => new(isRepository: true)
	{
		Branches =
		[
			new GitBranchInfo { Name = "main", ShortName = "main" },
			new GitBranchInfo { Name = "feature", ShortName = "feature" }
		]
	};

	private static AngleSharp.Dom.IElement FindBranchMenuItem(IRenderedComponent<ProjectDetail> cut, string branch) =>
		cut.FindAll(".git-branch-dropdown button.menu-item").Single(item => item.TextContent.Trim() == branch);

	// Finds and clicks in one turn of the renderer: the page re-rendering in between (it is still
	// loading, and slower on a busy CPU) would leave the click on a handler that no longer exists.
	private static void ClickBranchMenuItem(IRenderedComponent<ProjectDetail> cut, string branch) =>
		cut.InvokeAsync(() => FindBranchMenuItem(cut, branch).Click()).GetAwaiter().GetResult();

	private static JobSummary CreateJob(string title) => new()
	{
		Id = Guid.NewGuid(),
		ProjectId = TestProject.Id,
		Title = title,
		GoalPrompt = title,
		Status = JobStatus.Completed,
		CreatedAt = DateTime.UtcNow
	};

	private static readonly Project TestProject = new()
	{
		Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
		Name = "VibeSwarm",
		WorkingPath = "/tmp/vibeswarm-tests"
	};

	private static BunitContext CreateContext(IReadOnlyList<Idea> ideas, IReadOnlyList<JobSummary> jobs, FakeJobService? jobService = null, FakeVersionControlService? versionControlService = null)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<IProjectService>(new FakeProjectService(TestProject));
		context.Services.AddSingleton<IJobService>(jobService ?? new FakeJobService(jobs));
		context.Services.AddSingleton<IProviderService>(new FakeProviderService());
		context.Services.AddSingleton<IJobTemplateService>(new FakeJobTemplateService());
		context.Services.AddSingleton<IVersionControlService>(versionControlService ?? new FakeVersionControlService());
		context.Services.AddSingleton<IIdeaService>(new FakeIdeaService(ideas));
		context.Services.AddSingleton<IInferenceService>(new FakeInferenceService());
		context.Services.AddSingleton<IInferenceProviderService>(new FakeInferenceProviderService());
		context.Services.AddSingleton<IAutoPilotService>(new FakeAutoPilotService());
		context.Services.AddSingleton<ILeadService>(new FakeLeadService());
		context.Services.AddSingleton<ISettingsService>(new FakeSettingsService());
		context.Services.AddSingleton<NotificationService>();
		context.Services.AddSingleton<QueuePanelStateService>();
		return context;
	}

	private sealed class FakeProjectService(Project project) : FakeProjectServiceBase
	{
		public override Task<IEnumerable<Project>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Project>>([project]);
		public override Task<IEnumerable<Project>> GetRecentAsync(int count, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Project>>([project]);
		public override Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(id == project.Id ? project : null);
		public override Task<Project?> GetByIdWithJobsAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<Project?>(null);
		public override Task<IEnumerable<ProjectWithStats>> GetAllWithStatsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<ProjectWithStats>>([]);
		public override Task<IEnumerable<DashboardProjectInfo>> GetRecentWithLatestJobAsync(int count, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<DashboardProjectInfo>>([]);
		public override Task<DashboardJobMetrics> GetDashboardJobMetricsAsync(int rangeDays, CancellationToken cancellationToken = default) => Task.FromResult(new DashboardJobMetrics { RangeDays = rangeDays, Buckets = [] });
		public override Task<IEnumerable<DashboardRunningJobInfo>> GetDashboardRunningJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<DashboardRunningJobInfo>>([]);
	}

	private sealed class FakeJobService(IReadOnlyList<JobSummary> initialJobs) : FakeJobServiceBase
	{
		private readonly List<JobSummary> jobs = initialJobs.ToList();

		public List<Job> CreatedJobs { get; } = [];
		public List<JobSummary> Jobs => jobs;
		public TaskCompletionSource? JobsLoadGate { get; set; }
		public List<Job> ProjectJobs { get; } = [];
		public TaskCompletionSource? ProjectJobsLoadGate { get; set; }
		public JobSummary? ActiveJob { get; set; }

		public override Task<Job> CreateAsync(Job job, CancellationToken cancellationToken = default)
		{
			job.Id = Guid.NewGuid();
			CreatedJobs.Add(job);
			return Task.FromResult(job);
		}

		public override Task<IEnumerable<Job>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Job>>([]);
		public override async Task<IEnumerable<Job>> GetByProjectIdAsync(Guid projectId, CancellationToken cancellationToken = default)
		{
			if (ProjectJobsLoadGate != null)
			{
				await ProjectJobsLoadGate.Task;
			}

			return ProjectJobs.ToList();
		}
		public override async Task<ProjectJobsListResult> GetPagedByProjectIdAsync(Guid projectId, int page = 1, int pageSize = 10, string? search = null, string statusFilter = "all", CancellationToken cancellationToken = default)
		{
			if (JobsLoadGate != null)
			{
				await JobsLoadGate.Task;
			}

			return new ProjectJobsListResult
			{
				Items = jobs.ToList(),
				PageNumber = page,
				PageSize = pageSize,
				TotalCount = jobs.Count,
				ActiveCount = jobs.Count(job => job.Status is JobStatus.New or JobStatus.Pending or JobStatus.Started or JobStatus.Planning or JobStatus.Processing or JobStatus.Paused or JobStatus.Stalled),
				CompletedCount = jobs.Count(job => job.Status == JobStatus.Completed),
				ActiveJobSummary = ActiveJob
			};
		}
		public override Task<IEnumerable<Job>> GetPendingJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Job>>([]);
		public override Task<IEnumerable<JobSummary>> GetActiveJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<JobSummary>>([]);
		public override Task<IEnumerable<Job>> GetPausedJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Job>>([]);
		public override Task<string?> GetLastUsedModelAsync(Guid projectId, Guid providerId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
	}

	private sealed class FakeIdeaService(IReadOnlyList<Idea> ideas) : FakeIdeaServiceBase
	{
		public override Task<IEnumerable<Idea>> GetByProjectIdAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Idea>>(ideas);
		public override Task<ProjectIdeasListResult> GetPagedByProjectIdAsync(Guid projectId, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default)
			=> Task.FromResult(new ProjectIdeasListResult
			{
				Items = ideas.ToList(),
				PageNumber = page,
				PageSize = pageSize,
				TotalCount = ideas.Count,
				UnprocessedCount = ideas.Count(idea => !idea.JobId.HasValue && !idea.IsProcessing)
			});
		public override Task<Idea?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(ideas.FirstOrDefault(idea => idea.Id == id));
		public override Task<bool> IsProcessingActiveAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(false);
	}

	private sealed class FakeProviderService : FakeProviderServiceBase
	{
		private readonly Provider _provider = new()
		{
			Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
			Name = "GitHub Copilot",
			Type = ProviderType.Copilot,
			IsEnabled = true
		};

		public override Task<IEnumerable<Provider>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Provider>>([_provider]);
		public override Task<Provider?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(id == _provider.Id ? _provider : null);
		public override Task<Provider?> GetDefaultAsync(CancellationToken cancellationToken = default) => Task.FromResult<Provider?>(_provider);
	}

	private sealed class FakeJobTemplateService : IJobTemplateService
	{
		public Task<IEnumerable<JobTemplate>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<JobTemplate>>([]);
		public Task<JobTemplate?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<JobTemplate?>(null);
		public Task<JobTemplate> CreateAsync(JobTemplate template, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<JobTemplate> UpdateAsync(JobTemplate template, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<JobTemplate> IncrementUseCountAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<IReadOnlyList<VibeSwarm.Shared.Models.JobTemplateProjectRun>> GetRunsAsync(Guid templateId, CancellationToken cancellationToken = default)
			=> Task.FromResult<IReadOnlyList<VibeSwarm.Shared.Models.JobTemplateProjectRun>>([]);
		public Task<VibeSwarm.Shared.Models.JobTemplateRunResult> RunAsync(Guid templateId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default)
			=> Task.FromResult(new VibeSwarm.Shared.Models.JobTemplateRunResult());
	}

	private sealed class FakeAutoPilotService : IAutoPilotService
	{
		public Task<IterationLoop> StartAsync(Guid projectId, AutoPilotConfig config, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task StopAsync(Guid projectId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task PauseAsync(Guid projectId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task ResumeAsync(Guid projectId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<IterationLoop?> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<IterationLoop?>(null);
		public Task<List<IterationLoop>> GetHistoryAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(new List<IterationLoop>());
		public Task<IterationLoop> UpdateConfigAsync(Guid projectId, AutoPilotConfig config, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	}

	private sealed class FakeInferenceService : IInferenceService
	{
		public Task<InferenceHealthResult> ProbeAsync(InferenceProbeRequest request, CancellationToken ct = default) => Task.FromResult(new InferenceHealthResult { IsAvailable = false });
		public Task<InferenceHealthResult> CheckHealthAsync(string? endpoint = null, InferenceProviderType? providerType = null, CancellationToken ct = default) => Task.FromResult(new InferenceHealthResult { IsAvailable = false });
		public Task<List<DiscoveredModel>> GetAvailableModelsAsync(string? endpoint = null, InferenceProviderType? providerType = null, CancellationToken ct = default) => Task.FromResult(new List<DiscoveredModel>());
		public Task<InferenceResponse> GenerateAsync(InferenceRequest request, CancellationToken ct = default) => throw new NotSupportedException();
		public Task<InferenceResponse> GenerateForTaskAsync(string taskType, string prompt, string? systemPrompt = null, CancellationToken ct = default) => throw new NotSupportedException();
	}

	private sealed class FakeInferenceProviderService : FakeInferenceProviderServiceBase
	{
		public override Task<IEnumerable<InferenceProvider>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IEnumerable<InferenceProvider>>([]);
		public override Task<InferenceProvider?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<InferenceProvider?>(null);
		public override Task<IEnumerable<InferenceProvider>> GetEnabledAsync(CancellationToken ct = default) => Task.FromResult<IEnumerable<InferenceProvider>>([]);
		public override Task<IEnumerable<InferenceModel>> GetModelsAsync(Guid providerId, CancellationToken ct = default) => Task.FromResult<IEnumerable<InferenceModel>>([]);
		public override Task<InferenceModel?> GetModelForTaskAsync(string taskType, CancellationToken ct = default) => Task.FromResult<InferenceModel?>(null);
	}

	private sealed class FakeSettingsService : ISettingsService
	{
		public Task<AppSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AppSettings());
		public Task<AppSettings> UpdateMaxConcurrentJobsAsync(int maxConcurrentJobs, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<AppSettings> UpdateTeamAsync(Guid? leadProfileId, Guid? reviewProfileId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<AppSettings> UpdateSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default) => Task.FromResult(settings);
		public Task<string?> GetDefaultProjectsDirectoryAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
	}

	private sealed class FakeVersionControlService(bool isRepository = false, GitRemoteSyncStatus? remoteSyncStatus = null) : FakeVersionControlServiceBase
	{
		public int SyncCount { get; private set; }
		public List<GitBranchInfo> Branches { get; init; } = [];
		public bool HasUncommittedChanges { get; set; }
		public TaskCompletionSource? UncommittedChangesCheckGate { get; set; }
		public GitOperationResult CheckoutResult { get; set; } = new() { Success = true, CommitHash = "abc1234" };
		public List<string> CheckedOutBranches { get; } = [];

		public override Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> IsGitRepositoryAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(isRepository);
		public override Task<string?> GetCurrentCommitHashAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(isRepository ? "main" : null);
		public override Task<GitRemoteSyncStatus> GetRemoteSyncStatusAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default) => Task.FromResult(remoteSyncStatus ?? new GitRemoteSyncStatus());
		public override Task<string?> GetRemoteUrlAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override async Task<bool> HasUncommittedChangesAsync(string workingDirectory, CancellationToken cancellationToken = default)
		{
			if (UncommittedChangesCheckGate != null)
			{
				await UncommittedChangesCheckGate.Task;
			}

			return HasUncommittedChanges;
		}
		public override Task<GitWorkingTreeStatus> GetWorkingTreeStatusAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(new GitWorkingTreeStatus());
		public override Task<IReadOnlyList<string>> GetChangedFilesAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
		public override Task<string?> GetWorkingDirectoryDiffAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetCommitRangeDiffAsync(string workingDirectory, string fromCommit, string? toCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<GitDiffSummary?> GetDiffSummaryAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<GitDiffSummary?>(null);
		public override Task<GitOperationResult> CommitAllChangesAsync(string workingDirectory, string commitMessage, CancellationToken cancellationToken = default, GitCommitOptions? commitOptions = null) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> PushAsync(string workingDirectory, string remoteName = "origin", string? branchName = null, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> CommitAndPushAsync(string workingDirectory, string commitMessage, string remoteName = "origin", Action<string>? progressCallback = null, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> CreatePullRequestAsync(string workingDirectory, string sourceBranch, string targetBranch, string title, string? body = null, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> PreviewMergeBranchAsync(string workingDirectory, string sourceBranch, string targetBranch, string remoteName = "origin", CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> MergeBranchAsync(string workingDirectory, string sourceBranch, string targetBranch, string remoteName = "origin", Action<string>? progressCallback = null, CancellationToken cancellationToken = default, bool pushAfterMerge = true, IReadOnlyList<MergeConflictResolution>? conflictResolutions = null, bool preferRemoteSource = false) => Task.FromResult(new GitOperationResult());
		public override Task<IReadOnlyList<GitBranchInfo>> GetBranchesAsync(string workingDirectory, bool includeRemote = true, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GitBranchInfo>>(Branches);
		public override Task<GitOperationResult> FetchAsync(string workingDirectory, string remoteName = "origin", bool prune = true, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> HardCheckoutBranchAsync(string workingDirectory, string branchName, string remoteName = "origin", Action<string>? progressCallback = null, CancellationToken cancellationToken = default)
		{
			CheckedOutBranches.Add(branchName);
			return Task.FromResult(CheckoutResult);
		}
		public override Task<GitOperationResult> SyncWithOriginAsync(string workingDirectory, string remoteName = "origin", Action<string>? progressCallback = null, CancellationToken cancellationToken = default)
		{
			SyncCount++;
			return Task.FromResult(new GitOperationResult());
		}
		public override Task<GitOperationResult> CloneRepositoryAsync(string repositoryUrl, string targetDirectory, string? branch = null, Action<string>? progressCallback = null, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override string GetGitHubCloneUrl(string ownerAndRepo, bool useSsh = true) => ownerAndRepo;
		public override string? ExtractGitHubRepository(string? remoteUrl) => null;
		public override Task<GitOperationResult> CreateBranchAsync(string workingDirectory, string branchName, bool switchToBranch = true, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> DiscardAllChangesAsync(string workingDirectory, bool includeUntracked = true, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> PreserveChangesAsync(string workingDirectory, string message, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<IReadOnlyList<string>> GetCommitLogAsync(string workingDirectory, string fromCommit, string? toCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
		public override Task<GitOperationResult> InitializeRepositoryAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<bool> IsGitHubCliAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> IsGitHubCliAuthenticatedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<GitHubRepositoryBrowserResult> BrowseGitHubRepositoriesAsync(CancellationToken cancellationToken = default) => Task.FromResult(new GitHubRepositoryBrowserResult());
		public override Task<GitOperationResult> CreateGitHubRepositoryAsync(string workingDirectory, string repositoryName, string? description = null, bool isPrivate = false, Action<string>? progressCallback = null, CancellationToken cancellationToken = default, string? gitignoreTemplate = null, string? licenseTemplate = null, bool initializeReadme = false) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> AddRemoteAsync(string workingDirectory, string remoteName, string remoteUrl, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<IReadOnlyDictionary<string, string>> GetRemotesAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
		public override Task<GitOperationResult> CloneWithGitHubCliAsync(string ownerRepo, string targetDirectory, Action<string>? progressCallback = null, CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
		public override Task<GitOperationResult> PruneRemoteBranchesAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default) => Task.FromResult(new GitOperationResult());
	}
}

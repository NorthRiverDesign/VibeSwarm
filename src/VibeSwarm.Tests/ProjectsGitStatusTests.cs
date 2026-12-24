using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Projects;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

/// <summary>The projects list's badges for a checkout behind origin and changes waiting to deploy, and its Deploy item.</summary>
public sealed class ProjectsGitStatusTests
{
	private const string BehindLabel = "2 commits behind origin";
	private const string ReadyLabel = "3 changes on develop ready to deploy to main";

	private readonly Project _api = new()
	{
		Id = Guid.NewGuid(),
		Name = "Api",
		WorkingPath = "/src/api",
		IsActive = true,
		DevelopmentBranch = "develop",
		ReleaseBranch = "main"
	};

	private readonly Project _web = new() { Id = Guid.NewGuid(), Name = "Web", WorkingPath = "/src/web", IsActive = true };

	[Fact]
	public void Rows_MarkACheckoutBehindOrigin_AndChangesReadyToDeploy()
	{
		var git = new FakeVersionControlService { Behind = { ["/src/api"] = 2, ["/src/web"] = 0 } };
		var release = new FakeReleaseService { Counts = { [_api.Id] = 3 } };
		using var context = CreateContext(git, release, Git(_api), Git(_web));

		var view = context.Render<ProjectsView>();

		view.WaitForAssertion(() => Assert.Single(view.FindAll($"[aria-label='{BehindLabel}']")));
		Assert.Single(view.FindAll($"[aria-label='{ReadyLabel}']"));
		Assert.Equal("2", view.Find($"[aria-label='{BehindLabel}']").TextContent.Trim());
		Assert.Equal(2, view.FindAll(".badge[role=img]").Count);
		Assert.Equal(["Sync with origin · 2 behind", "Deploy 3 changes to main", "Merge branch…"], MenuItems(view, "Api"));
		// Web is up to date and has no release branch: no badges, no Deploy.
		Assert.Equal(["Sync with origin", "Merge branch…"], MenuItems(view, "Web"));
	}

	[Fact]
	public void DeployItem_ConfirmsThenDeploysAndClearsTheBadge()
	{
		var git = new FakeVersionControlService();
		var release = new FakeReleaseService
		{
			Counts = { [_api.Id] = 3 },
			Result = new DeployResult { Outcome = DeployOutcome.Deployed, Message = "Deployed 'develop' to 'main'." }
		};
		using var context = CreateContext(git, release, Git(_api));

		var view = context.Render<ProjectsView>();
		view.WaitForAssertion(() => Assert.Single(view.FindAll($"[aria-label='{ReadyLabel}']")));

		MenuItem(view, "Api", "Deploy 3 changes to main").Click();

		view.WaitForAssertion(() => Assert.Contains("Merge 3 changes from develop into main and push it?", view.Find("dialog").TextContent));
		Assert.Empty(release.Deploys);
		release.Counts.Clear();
		view.FindAll("dialog button").Single(button => button.TextContent.Trim() == "Deploy").Click();

		view.WaitForAssertion(() => Assert.Empty(view.FindAll("dialog")));
		Assert.Equal([_api.Id], release.Deploys);
		var toast = Assert.Single(context.Services.GetRequiredService<NotificationService>().Notifications);
		Assert.Equal(NotificationType.Success, toast.Type);
		Assert.Equal("Deployed 'develop' to 'main'.", toast.Message);
		view.WaitForAssertion(() => Assert.Empty(view.FindAll($"[aria-label='{ReadyLabel}']")));
		Assert.DoesNotContain(MenuItems(view, "Api"), text => text.StartsWith("Deploy", StringComparison.Ordinal));
	}

	[Fact]
	public void DeployItem_WhenTheBranchesConflict_LinksTheResolvingJob()
	{
		var jobId = Guid.NewGuid();
		var release = new FakeReleaseService
		{
			Counts = { [_api.Id] = 3 },
			Result = new DeployResult { Outcome = DeployOutcome.ResolvingConflicts, Message = "A provider is resolving them.", JobId = jobId }
		};
		using var context = CreateContext(new FakeVersionControlService(), release, Git(_api));

		var view = context.Render<ProjectsView>();
		view.WaitForAssertion(() => Assert.Single(view.FindAll($"[aria-label='{ReadyLabel}']")));
		MenuItem(view, "Api", "Deploy 3 changes to main").Click();
		view.WaitForAssertion(() => view.Find("dialog"));
		view.FindAll("dialog button").Single(button => button.TextContent.Trim() == "Deploy").Click();

		view.WaitForAssertion(() => Assert.Single(context.Services.GetRequiredService<NotificationService>().Notifications));
		var toast = context.Services.GetRequiredService<NotificationService>().Notifications.Single();
		Assert.Equal(NotificationType.Warning, toast.Type);
		Assert.Equal($"/jobs/view/{jobId}", toast.ActionUrl);
	}

	[Fact]
	public void Sync_ChecksOriginAgain_SoTheBehindBadgeClears()
	{
		var git = new FakeVersionControlService { Behind = { ["/src/api"] = 2 } };
		using var context = CreateContext(git, new FakeReleaseService(), Git(_api));

		var view = context.Render<ProjectsView>();
		view.WaitForAssertion(() => Assert.Single(view.FindAll($"[aria-label='{BehindLabel}']")));

		MenuItem(view, "Api", "Sync with origin · 2 behind").Click();

		view.WaitForAssertion(() => Assert.Empty(view.FindAll($"[aria-label='{BehindLabel}']")));
		Assert.Equal(["/src/api"], git.Syncs);
		Assert.Equal(["Sync with origin", "Merge branch…"], MenuItems(view, "Api"));
	}

	private static List<string> MenuItems(IRenderedComponent<ProjectsView> view, string projectName)
		=> view.Find($"button[aria-label='{projectName} actions']").ParentElement!
			.QuerySelectorAll(".menu-item").Select(item => item.TextContent.Trim())
			.Where(text => text != "View on GitHub").ToList();

	private static AngleSharp.Dom.IElement MenuItem(IRenderedComponent<ProjectsView> view, string projectName, string text)
		=> view.Find($"button[aria-label='{projectName} actions']").ParentElement!
			.QuerySelectorAll("button.menu-item").Single(button => button.TextContent.Trim() == text);

	private static ProjectWithStats Git(Project project) => new() { Project = project, CurrentBranch = "develop" };

	private static BunitContext CreateContext(FakeVersionControlService git, FakeReleaseService release, params ProjectWithStats[] projects)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<IProjectService>(new FakeProjectService(projects));
		context.Services.AddSingleton<IJobService>(new FakeJobService());
		context.Services.AddSingleton<IVersionControlService>(git);
		context.Services.AddSingleton<IProjectReleaseService>(release);
		context.Services.AddSingleton<NotificationService>();
		// The import dialog is held by @ref, so it renders for real; it calls nothing until opened.
		context.Services.AddSingleton(DispatchProxy.Create<IFileSystemService, UnusedService>());
		context.Services.AddSingleton(DispatchProxy.Create<ISettingsService, UnusedService>());
		context.ComponentFactories.AddStub<ProjectModal>();
		return context;
	}

	private sealed class FakeProjectService(ProjectWithStats[] projects) : FakeProjectServiceBase
	{
		public override Task<IEnumerable<ProjectFolder>> GetFoldersAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<ProjectFolder>>([]);

		public override Task<IEnumerable<ProjectWithStats>> GetAllWithStatsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<ProjectWithStats>>(projects);
	}

	private sealed class FakeJobService : FakeJobServiceBase
	{
		public override Task<IEnumerable<JobSummary>> GetActiveJobsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<JobSummary>>([]);
	}

	private sealed class FakeVersionControlService : FakeVersionControlServiceBase
	{
		public Dictionary<string, int> Behind { get; } = [];
		public List<string> Syncs { get; } = [];

		public override Task<GitRemoteSyncStatus> GetRemoteSyncStatusAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default)
			=> Task.FromResult(new GitRemoteSyncStatus
			{
				RemoteBranch = "origin/develop",
				CommitsBehind = Behind.GetValueOrDefault(workingDirectory),
				IsRemoteReachable = true
			});

		public override Task<GitOperationResult> SyncWithOriginAsync(string workingDirectory, string remoteName = "origin", Action<string>? progressCallback = null, CancellationToken cancellationToken = default)
		{
			Syncs.Add(workingDirectory);
			Behind.Remove(workingDirectory);
			return Task.FromResult(GitOperationResult.Succeeded(branchName: "develop", remoteName: remoteName));
		}
	}

	private sealed class FakeReleaseService : IProjectReleaseService
	{
		public Dictionary<Guid, int> Counts { get; } = [];
		public DeployResult Result { get; init; } = new() { Outcome = DeployOutcome.NothingToDeploy };
		public List<Guid> Deploys { get; } = [];

		public Task<Dictionary<Guid, int>> GetPendingCountsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult(new Dictionary<Guid, int>(Counts));

		public Task<DeployResult> DeployAsync(Guid projectId, CancellationToken cancellationToken = default)
		{
			Deploys.Add(projectId);
			return Task.FromResult(Result);
		}

		public Task<ProjectReleaseStatus> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default)
			=> throw new NotSupportedException();

		public Task<List<ProjectDeployment>> GetDeploymentsAsync(CancellationToken cancellationToken = default)
			=> throw new NotSupportedException();

		public Task StartDeploysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default)
			=> throw new NotSupportedException();
	}

	public class UnusedService : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
			=> throw new NotSupportedException(targetMethod?.Name);
	}
}

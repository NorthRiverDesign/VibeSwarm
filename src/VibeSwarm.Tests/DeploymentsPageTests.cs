using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Pages;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

public sealed class DeploymentsPageTests
{
	private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

	[Fact]
	public void ListsWaitingProjects_WithHowEachDeploys()
	{
		using var context = CreateContext(
			Waiting("Api", 1),
			Waiting("Shop", 7, deployment => deployment.AutoDeploy = new AutoDeployStatus { Enabled = true, Trigger = AutoDeployTrigger.AfterJobs, WaitingForJobs = true }),
			Waiting("Web", 2, deployment => deployment.DeployError = "Origin is down"));

		var page = context.Render<Deployments>();

		page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".list-group-item").Count), WaitTimeout);
		Assert.Contains("1 change for main", page.Markup);
		Assert.Contains("7 changes · Deploys once its jobs finish", page.Markup);
		Assert.Contains("The last deploy didn't go out", page.Find(".list-group").TextContent);
	}

	[Fact]
	public void ShowsTheNewestCommitsUnderEachProject_AndAllListedOnesOnceOpen()
	{
		using var context = CreateContext(
			Waiting("Api", 1, deployment => deployment.LatestChanges = Commits("Fix the login")),
			Waiting("Shop", 7, deployment => deployment.LatestChanges = Commits("Fifth", "Fourth", "Third", "Second", "First")));
		var page = context.Render<Deployments>();
		page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".list-group-item").Count), WaitTimeout);

		Assert.Contains("Fix the login", page.FindAll(".list-group-item")[0].TextContent);
		var shop = page.FindAll(".list-group-item")[1];
		Assert.Equal(["7 changes for main", "Fifth", "Fourth", "Third"], shop.QuerySelectorAll(".small").Select(line => line.TextContent.Trim()));

		shop.Click();

		// Each commit is named once: in the panel, and no longer in the row above it.
		var items = page.FindAll(".list-group-item");
		Assert.Equal(3, items.Count);
		Assert.DoesNotContain("Fifth", items[1].TextContent);
		Assert.All(["Fifth", "Fourth", "Third", "Second", "First", "and 2 earlier changes"], text => Assert.Contains(text, items[2].TextContent));

		page.FindAll(".list-group-item")[1].Click();
		Assert.Contains("Fifth", page.FindAll(".list-group-item")[1].TextContent);
	}

	[Fact]
	public void DeployAll_StartsEveryDeployableProjectAndReportsTheOutcome()
	{
		var resolvingJob = Guid.NewGuid();
		var api = Waiting("Api", 1);
		var shop = Waiting("Shop", 7);
		var busy = Waiting("Busy", 3, deployment => deployment.ResolvingJobId = resolvingJob);
		using var context = CreateContext(api, busy, shop);
		var release = (FakeReleaseService)context.Services.GetRequiredService<IProjectReleaseService>();
		var page = context.Render<Deployments>();
		page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".list-group-item").Count), WaitTimeout);

		Button(page, "Deploy all").Click();
		Assert.Contains("2 projects? Api, Shop.", page.Find("dialog").TextContent);
		Assert.Empty(release.Started);
		// Api goes out; Shop is refused by origin.
		release.AfterStart = () =>
		{
			release.Deployments = [busy, Waiting("Shop", 7, deployment => (deployment.ProjectId, deployment.DeployError) = (shop.ProjectId, "Push was rejected"))];
		};
		page.FindAll("dialog button").Single(button => button.TextContent.Trim() == "Deploy all").Click();

		var notifications = context.Services.GetRequiredService<NotificationService>();
		page.WaitForAssertion(() => Assert.Equal(2, notifications.Notifications.Count()), WaitTimeout);
		Assert.Equal([api.ProjectId, shop.ProjectId], release.Started);
		Assert.Contains(notifications.Notifications, toast => toast.Type == NotificationType.Error && toast.Message == "Push was rejected");
		Assert.Contains(notifications.Notifications, toast => toast.Type == NotificationType.Success && toast.Message == "Deployed Api.");
	}

	[Fact]
	public void WithNothingWaiting_OffersNoDeploy()
	{
		using var context = CreateContext();

		var page = context.Render<Deployments>();

		page.WaitForAssertion(() => Assert.Contains("Nothing to deploy", page.Markup), WaitTimeout);
		Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent.Trim() == "Deploy all");
	}

	private static AngleSharp.Dom.IElement Button(IRenderedComponent<Deployments> page, string text)
		=> page.FindAll("button").First(button => button.TextContent.Trim() == text);

	private static ProjectDeployment Waiting(string name, int count, Action<ProjectDeployment>? configure = null)
	{
		var deployment = new ProjectDeployment { ProjectId = Guid.NewGuid(), ProjectName = name, DevelopmentBranch = "develop", ReleaseBranch = "main", PendingCount = count };
		configure?.Invoke(deployment);
		return deployment;
	}

	private static List<ReleaseChange> Commits(params string[] subjects)
		=> subjects.Select(subject => new ReleaseChange { Hash = $"hash-{subject}", Subject = subject }).ToList();

	private static BunitContext CreateContext(params ProjectDeployment[] deployments)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<IProjectReleaseService>(new FakeReleaseService { Deployments = [.. deployments] });
		context.Services.AddSingleton<NotificationService>();
		return context;
	}

	private sealed class FakeReleaseService : IProjectReleaseService
	{
		public List<ProjectDeployment> Deployments { get; set; } = [];
		public List<Guid> Started { get; } = [];
		public Action? AfterStart { get; set; }

		public Task<List<ProjectDeployment>> GetDeploymentsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Deployments.ToList());

		public Task StartDeploysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default)
		{
			Started.AddRange(projectIds);
			AfterStart?.Invoke();
			return Task.CompletedTask;
		}

		public Task<DeployResult> DeployAsync(Guid projectId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<Dictionary<Guid, int>> GetPendingCountsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<ProjectReleaseStatus> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	}
}

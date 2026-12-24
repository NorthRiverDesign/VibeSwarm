using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed partial class ProjectReleaseTests
{
	[Fact]
	public async Task AutoDeploy_AfterAJobFinishes_DeploysOnce()
	{
		await InitRepositoryAsync();
		await CommitAndPushAsync(_repo, "develop", "feature.txt", "new feature\n", "Add a feature");
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.AfterJobs);
		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow.AddHours(-2));

		// That one finished before auto-deploy was turned on.
		Assert.Equal(0, await RunAutoDeployAsync(service));
		Assert.False(await IsReleasedAsync());

		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow.AddSeconds(-5));
		Assert.Equal(1, await RunAutoDeployAsync(service));
		Assert.True(await IsReleasedAsync());
		Assert.Equal(0, await RunAutoDeployAsync(service));
	}

	[Theory]
	[InlineData(JobStatus.New)]
	[InlineData(JobStatus.Processing)]
	[InlineData(JobStatus.Paused)]
	public async Task AutoDeploy_AfterJobs_WaitsForTheRestOfTheBatch(JobStatus unfinished)
	{
		await InitRepositoryAsync();
		await CommitAndPushAsync(_repo, "develop", "feature.txt", "new feature\n", "Add a feature");
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.AfterJobs);
		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow.AddSeconds(-5));
		var other = await AddJobAsync(project, unfinished, null);

		Assert.Equal(0, await RunAutoDeployAsync(service));
		Assert.True(Assert.Single(await service.GetDeploymentsAsync()).AutoDeploy.WaitingForJobs);

		await UpdateAsync(db => db.Jobs.Where(job => job.Id == other).ExecuteUpdateAsync(update => update.SetProperty(job => job.Status, JobStatus.Failed)));
		Assert.Equal(1, await RunAutoDeployAsync(service));
		Assert.True(await IsReleasedAsync());
	}

	[Fact]
	public async Task AutoDeploy_AfterJobs_WaitsWhileStartAllIsBetweenIdeas()
	{
		await InitRepositoryAsync();
		await CommitAndPushAsync(_repo, "develop", "feature.txt", "new feature\n", "Add a feature");
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.AfterJobs, row => row.IdeasProcessingActive = true);
		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow.AddSeconds(-5));

		Assert.Equal(0, await RunAutoDeployAsync(service));
	}

	[Fact]
	public async Task AutoDeploy_OnASchedule_DeploysWhenDueAndMovesToTheNextTime()
	{
		await InitRepositoryAsync();
		await CommitAndPushAsync(_repo, "develop", "feature.txt", "new feature\n", "Add a feature");
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.Schedule, row => row.AutoDeployNextRunAtUtc = DateTime.UtcNow.AddHours(1));
		// A job still running holds back only deploys that wait for jobs.
		await AddJobAsync(project, JobStatus.Processing, null);

		Assert.Equal(0, await RunAutoDeployAsync(service));

		// Missed for days while VibeSwarm was off: it goes out once, not once per missed day.
		await UpdateAsync(db => db.Projects.ExecuteUpdateAsync(update => update.SetProperty(row => row.AutoDeployNextRunAtUtc, DateTime.UtcNow.AddDays(-3))));
		Assert.Equal(1, await RunAutoDeployAsync(service));
		Assert.True(await IsReleasedAsync());
		Assert.InRange((await ReadProjectAsync(project)).AutoDeployNextRunAtUtc!.Value, DateTime.UtcNow, DateTime.UtcNow.AddDays(1));
		Assert.Equal(0, await RunAutoDeployAsync(service));
	}

	[Fact]
	public async Task AutoDeploy_SwitchedOff_LeavesTheChangesWaiting()
	{
		await InitRepositoryAsync();
		await CommitAndPushAsync(_repo, "develop", "feature.txt", "new feature\n", "Add a feature");
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.AfterJobs, row => row.AutoDeployEnabled = false);
		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow);

		Assert.Equal(0, await RunAutoDeployAsync(service));
		Assert.False(Assert.Single(await service.GetDeploymentsAsync()).AutoDeploy.Enabled);
	}

	[Fact]
	public async Task AutoDeploy_WhenAConflictJobResolvesNothing_QueuesNoOther()
	{
		await InitRepositoryAsync();
		await CreateConflictAsync();
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.AfterJobs);
		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow.AddSeconds(-5));

		Assert.Equal(1, await RunAutoDeployAsync(service));
		var conflictJob = Assert.Single(_jobService.Created);
		Assert.Equal(conflictJob.Id, (await ReadProjectAsync(project)).DeployConflictJobId);

		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow, conflictJob.Id);
		Assert.Equal(1, await RunAutoDeployAsync(service));
		Assert.Single(_jobService.Created);
		Assert.Contains("still conflicts", Assert.Single(await service.GetDeploymentsAsync()).DeployError);
		// Nothing has changed since, so it isn't tried again until another job finishes.
		Assert.Equal(0, await RunAutoDeployAsync(service));

		// The user can still ask for another go.
		Assert.Equal(DeployOutcome.ResolvingConflicts, (await service.DeployAsync(project.Id)).Outcome);
		Assert.Equal(2, _jobService.Created.Count);
		Assert.Null((await ReadProjectAsync(project)).DeployError);
	}

	[Fact]
	public async Task AutoDeploy_OnASchedule_GoesOutAsSoonAsItsConflictsAreResolved()
	{
		await InitRepositoryAsync();
		await CreateConflictAsync();
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.Schedule, row => row.AutoDeployNextRunAtUtc = DateTime.UtcNow.AddMinutes(-1));

		Assert.Equal(1, await RunAutoDeployAsync(service));
		var conflictJob = Assert.Single(_jobService.Created);
		Assert.Equal(0, await RunAutoDeployAsync(service));

		await _releaseGit.StartMergeAsync(_repo, "main");
		await WriteAsync(_repo, "app.txt", "one\nhotfix and feature\nthree\n");
		await _versionControl.CommitAllChangesAsync(_repo, "Resolve conflicts with main");
		await GitAsync(_repo, "push -q origin develop");
		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow, conflictJob.Id);

		Assert.Equal(1, await RunAutoDeployAsync(service));
		Assert.True(await IsReleasedAsync());
		Assert.Null((await ReadProjectAsync(project)).DeployConflictJobId);
	}

	[Fact]
	public async Task AutoDeploy_WhenOriginCannotBeReached_KeepsTheErrorAndTriesAgainLater()
	{
		await InitRepositoryAsync();
		await CommitAndPushAsync(_repo, "develop", "feature.txt", "new feature\n", "Add a feature");
		var (service, project) = await CreateAutoDeployAsync(AutoDeployTrigger.AfterJobs);
		await AddJobAsync(project, JobStatus.Completed, DateTime.UtcNow.AddSeconds(-5));
		var origin = await GitAsync(_repo, "remote get-url origin");
		await GitAsync(_repo, $"remote set-url origin \"{Path.Combine(_root, "gone.git")}\"");

		Assert.Equal(1, await RunAutoDeployAsync(service));
		var failed = await ReadProjectAsync(project);
		Assert.False(string.IsNullOrWhiteSpace(failed.DeployError));
		Assert.InRange(failed.AutoDeployNextRunAtUtc!.Value, DateTime.UtcNow.AddMinutes(25), DateTime.UtcNow + AutoDeployProcessor.RetryDelay);
		Assert.Equal(0, await RunAutoDeployAsync(service));

		await GitAsync(_repo, $"remote set-url origin \"{origin}\"");
		await UpdateAsync(db => db.Projects.ExecuteUpdateAsync(update => update.SetProperty(row => row.AutoDeployNextRunAtUtc, DateTime.UtcNow.AddMinutes(-1))));
		Assert.Equal(1, await RunAutoDeployAsync(service));
		Assert.True(await IsReleasedAsync());
		var deployed = await ReadProjectAsync(project);
		Assert.Null(deployed.DeployError);
		Assert.Null(deployed.AutoDeployNextRunAtUtc);
	}

	[Fact]
	public async Task GetDeployments_ListsOnlyProjectsWithChangesWaiting()
	{
		await InitRepositoryAsync();
		var (service, project) = await CreateServiceAsync();

		Assert.Empty(await service.GetDeploymentsAsync());

		await CommitAndPushAsync(_repo, "develop", "a.txt", "a\n", "First change");
		await CommitAndPushAsync(_repo, "develop", "b.txt", "b\n", "Second change");
		var deployment = Assert.Single(await service.GetDeploymentsAsync());

		Assert.Equal((project.Id, "develop", "main", 2), (deployment.ProjectId, deployment.DevelopmentBranch, deployment.ReleaseBranch, deployment.PendingCount));
		Assert.Equal(["Second change", "First change"], deployment.LatestChanges.Select(change => change.Subject));
		Assert.True(deployment.CanDeploy);
	}

	[Fact]
	public async Task DeploymentRunner_DeploysInTheBackground()
	{
		await InitRepositoryAsync();
		await CommitAndPushAsync(_repo, "develop", "feature.txt", "new feature\n", "Add a feature");
		var (_, project) = await CreateServiceAsync();
		await using var services = new ServiceCollection()
			.AddScoped(_ => new ProjectReleaseService(CreateDbContext(), _versionControl, _releaseGit, _jobService, NullLogger<ProjectReleaseService>.Instance))
			.BuildServiceProvider();
		using var lifetime = new StubLifetime();
		var runner = new DeploymentRunner(services.GetRequiredService<IServiceScopeFactory>(), lifetime, NullLogger<DeploymentRunner>.Instance);

		// A project deleted meanwhile doesn't stop the rest.
		var run = runner.Start([Guid.NewGuid(), project.Id]);
		Assert.True(runner.IsWaiting(project.Id));
		Assert.True(runner.Start([project.Id]).IsCompleted);
		await run;

		Assert.False(runner.IsWaiting(project.Id));
		Assert.True(await IsReleasedAsync());
	}

	private async Task<(ProjectReleaseService Service, Project Project)> CreateAutoDeployAsync(AutoDeployTrigger trigger, Action<Project>? configure = null)
	{
		var (service, project) = await CreateServiceAsync();
		await using var dbContext = CreateDbContext();
		var row = await dbContext.Projects.SingleAsync(candidate => candidate.Id == project.Id);
		row.AutoDeployEnabled = true;
		row.AutoDeployTrigger = trigger;
		row.AutoDeployCheckedAtUtc = DateTime.UtcNow.AddHours(-1);
		configure?.Invoke(row);
		dbContext.Add(new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, IsEnabled = true });
		await dbContext.SaveChangesAsync();
		return (service, project);
	}

	private Task<int> RunAutoDeployAsync(ProjectReleaseService service) =>
		new AutoDeployProcessor(CreateDbContext(), service, NullLogger<AutoDeployProcessor>.Instance).DeployDueProjectsAsync();

	private async Task<Guid> AddJobAsync(Project project, JobStatus status, DateTime? completedAt, Guid? id = null)
	{
		await using var dbContext = CreateDbContext();
		var job = new Job
		{
			Id = id ?? Guid.NewGuid(),
			ProjectId = project.Id,
			ProviderId = await dbContext.Providers.Select(provider => provider.Id).FirstAsync(),
			GoalPrompt = "Work",
			Status = status,
			CompletedAt = completedAt
		};
		dbContext.Add(job);
		await dbContext.SaveChangesAsync();
		return job.Id;
	}

	private async Task UpdateAsync(Func<VibeSwarmDbContext, Task> update)
	{
		await using var dbContext = CreateDbContext();
		await update(dbContext);
	}

	private async Task<Project> ReadProjectAsync(Project project)
	{
		await using var dbContext = CreateDbContext();
		return await dbContext.Projects.AsNoTracking().SingleAsync(row => row.Id == project.Id);
	}

	private async Task<bool> IsReleasedAsync()
	{
		await GitAsync(_other, "fetch -q origin");
		return await IsAncestorAsync(_other, "origin/develop", "origin/main");
	}

	private sealed class StubLifetime : IHostApplicationLifetime, IDisposable
	{
		private readonly CancellationTokenSource _stopping = new();
		public CancellationToken ApplicationStarted => CancellationToken.None;
		public CancellationToken ApplicationStopping => _stopping.Token;
		public CancellationToken ApplicationStopped => CancellationToken.None;
		public void StopApplication() => _stopping.Cancel();
		public void Dispose() => _stopping.Dispose();
	}
}

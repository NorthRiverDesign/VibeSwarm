using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class JobActivityHeadlinesTests
{
	[Fact]
	public async Task DescribeAsync_RunningJob_ReadsItsLiveOutputAndPlan()
	{
		await using var dbContext = await CreateDbContextAsync();
		var running = await AddJobAsync(dbContext, JobStatus.Processing);
		var queued = await AddJobAsync(dbContext, JobStatus.New);
		var finished = await AddJobAsync(dbContext, JobStatus.Completed);
		dbContext.JobSteps.AddRange(
			new JobStep { JobId = running.Id, Order = 0, Title = "API", Status = JobStepStatus.Done },
			new JobStep { JobId = running.Id, Order = 1, Title = "UI", Status = JobStepStatus.Running },
			new JobStep { JobId = running.Id, Order = 2, Title = "Docs", Status = JobStepStatus.Waiting });
		await dbContext.SaveChangesAsync();

		var output = new JobLiveOutput
		{
			LatestSequence = 1,
			Lines = [new JobOutputLine { Sequence = 1, Content = "[Tool] bash: dotnet test", Timestamp = running.StartedAt!.Value.AddSeconds(5) }]
		};

		// Every job has output here, so only the status decides which get a headline.
		var headlines = await JobActivityHeadlines.DescribeAsync(dbContext, _ => output, [running.Id, queued.Id, finished.Id]);

		var headline = Assert.Single(headlines);
		Assert.Equal(running.Id, headline.Key);
		Assert.Equal("Running tests…", headline.Value.Text);
		Assert.Equal("Step 2 of 3", headline.Value.Progress);
	}

	[Fact]
	public async Task ApplyAsync_JobNotRunningInThisServer_KeepsItsSummaryAsItWas()
	{
		await using var dbContext = await CreateDbContextAsync();
		var running = await AddJobAsync(dbContext, JobStatus.Processing);
		var summaries = new List<JobSummary> { new() { Id = running.Id, Status = JobStatus.Processing } };

		await JobActivityHeadlines.ApplyAsync(dbContext, (JobProcessingService?)null, summaries);

		Assert.Null(summaries[0].ActivityHeadline);
		Assert.Null(summaries[0].ActivityProgress);
	}

	private static async Task<Job> AddJobAsync(VibeSwarmDbContext dbContext, JobStatus status)
	{
		var project = new Project { Id = Guid.NewGuid(), Name = $"Headline {status}", WorkingPath = $"/tmp/headline-{status}" };
		var provider = new Provider { Id = Guid.NewGuid(), Name = $"Claude {status}", Type = ProviderType.Claude, IsEnabled = true };
		var job = new Job
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ProviderId = provider.Id,
			GoalPrompt = "Build it",
			Status = status,
			StartedAt = DateTime.UtcNow.AddMinutes(-2),
			CurrentActivity = "Running tool: Bash",
			LastActivityAt = DateTime.UtcNow.AddMinutes(-2).AddSeconds(5)
		};
		dbContext.AddRange(project, provider, job);
		await dbContext.SaveChangesAsync();
		return job;
	}

	private static async Task<VibeSwarmDbContext> CreateDbContextAsync()
	{
		var connection = new SqliteConnection("Data Source=:memory:");
		connection.Open();
		var dbContext = new VibeSwarmDbContext(new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(connection).Options);
		await dbContext.Database.EnsureCreatedAsync();
		return dbContext;
	}
}

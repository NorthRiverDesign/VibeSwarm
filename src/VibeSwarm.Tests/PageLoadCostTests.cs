using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Web.Controllers;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>What opening a page costs the server: how much it reads and what it asks for again.</summary>
public sealed class PageLoadCostTests : IDisposable
{
	private readonly SqliteConnection _connection = new("Data Source=:memory:");
	private readonly SqlLog _sql = new();
	private readonly DbContextOptions<VibeSwarmDbContext> _options;
	private readonly string _checkout = Directory.CreateTempSubdirectory("vibeswarm-page-load-").FullName;
	private readonly Project _project;
	private readonly Provider _provider = new() { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, IsEnabled = true };

	public PageLoadCostTests()
	{
		_connection.Open();
		_options = new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).AddInterceptors(_sql).Options;
		_project = new Project { Id = Guid.NewGuid(), Name = "Api", WorkingPath = _checkout, IsActive = true };
		using var dbContext = new VibeSwarmDbContext(_options);
		dbContext.Database.EnsureCreated();
		dbContext.AddRange(_project, _provider);
		dbContext.SaveChanges();
	}

	public void Dispose()
	{
		_connection.Dispose();
		Directory.Delete(_checkout, recursive: true);
	}

	[Fact]
	public void ServerVersion_IsAskedForOnce()
	{
		var connectionString = $"Server=test-{Guid.NewGuid():N}";
		var asked = 0;
		ServerVersion Detect(string _) { asked++; return new MariaDbServerVersion(new Version(11, 8)); }

		var first = DataServiceExtensions.GetServerVersion(connectionString, Detect);
		var second = DataServiceExtensions.GetServerVersion(connectionString, Detect);

		Assert.Same(first, second);
		Assert.Equal(1, asked);
	}

	[Fact]
	public void ServerVersion_AFailedAttemptIsNotRemembered()
	{
		var connectionString = $"Server=test-{Guid.NewGuid():N}";

		Assert.Throws<TimeoutException>(() => DataServiceExtensions.GetServerVersion(connectionString, _ => throw new TimeoutException()));

		var version = DataServiceExtensions.GetServerVersion(connectionString, _ => new MariaDbServerVersion(new Version(11, 8)));
		Assert.Equal(new Version(11, 8), version.Version);
	}

	[Fact]
	public async Task ProjectJobsPage_AddsUpTokens_WithoutReadingAnyLogs()
	{
		await AddJobsAsync(
			CreateJob(1, job => (job.InputTokens, job.OutputTokens, job.TotalCostUsd) = (10, 200, 1.5m)),
			CreateJob(2, job => (job.InputTokens, job.OutputTokens, job.TotalCostUsd) = (5, 100, 0.25m)),
			CreateJob(3));

		// A fresh context: one that already tracks the statistics would hide a missing join.
		await using var dbContext = new VibeSwarmDbContext(_options);
		var page = await CreateJobService(dbContext).GetPagedByProjectIdAsync(_project.Id);

		Assert.Equal((15, 300, 1.75m), (page.TotalInputTokens, page.TotalOutputTokens, page.TotalCostUsd));
		Assert.Equal(3, page.Items.Count);
		AssertReadsNoLogs();
	}

	[Fact]
	public async Task ProjectJobsList_LeavesOutLogs_AndKeepsOnlyTheDiffsTheChangesTabCanShow()
	{
		var older = CreateJob(1, job => (job.GitCommitBefore, job.GitCommitHash) = ("aaa", "bbb"));
		var latest = CreateJob(2, job => (job.GitCommitBefore, job.GitCommitHash) = ("bbb", "ccc"));
		var sameCommit = CreateJob(3, job => (job.CompletedAt, job.GitCommitHash) = (older.CompletedAt, "ccc"));
		var uncommitted = CreateJob(0);
		await AddJobsAsync(older, latest, sameCommit, uncommitted);

		await using var dbContext = new VibeSwarmDbContext(_options);
		var jobs = (await CreateJobService(dbContext).GetByProjectIdAsync(_project.Id)).ToList();

		AssertReadsNoLogs();
		Assert.Equal([sameCommit.Id, latest.Id, older.Id, uncommitted.Id], jobs.Select(job => job.Id));
		Assert.Null(jobs.Single(job => job.Id == older.Id).GitDiff);
		Assert.All(jobs.Where(job => job.Id != older.Id), job => Assert.Equal($"diff of {job.Title}", job.GitDiff));

		// The tab decides what to show from these rows; it must decide as it would from full ones.
		var full = await dbContext.Jobs.AsNoTracking().ToListAsync();
		foreach (var hasUncommittedChanges in new[] { true, false })
		{
			var expected = ProjectChangesSectionResolver.Resolve(full, hasUncommittedChanges);
			var actual = ProjectChangesSectionResolver.Resolve(jobs, hasUncommittedChanges);
			Assert.Equal((expected.SourceType, expected.CommitHash, expected.BaseCommit, expected.PersistedDiff),
				(actual.SourceType, actual.CommitHash, actual.BaseCommit, actual.PersistedDiff));
			Assert.Equal(expected.LinkedJobs.Select(job => (job.Id, job.GitDiff)), actual.LinkedJobs.Select(job => (job.Id, job.GitDiff)));
		}
	}

	[Fact]
	public async Task ProjectJobsList_KeepsTheDiffOfTheLatestUncommittedJob()
	{
		await AddJobsAsync(
			CreateJob(1, job => job.GitCommitHash = "aaa"),
			CreateJob(2, job => job.Status = JobStatus.Failed));

		await using var dbContext = new VibeSwarmDbContext(_options);
		var selection = ProjectChangesSectionResolver.Resolve(
			(await CreateJobService(dbContext).GetByProjectIdAsync(_project.Id)).ToList(), hasUncommittedChanges: false);

		Assert.Equal(ProjectChangesSourceType.PersistedJobDiff, selection.SourceType);
		Assert.Equal("diff of Job 2", selection.PersistedDiff);
	}

	[Fact]
	public async Task ProjectsList_ReadsTheBranchFromTheCheckout_WithoutStartingGit()
	{
		WriteHead("ref: refs/heads/feature/fast-pages\n");
		var git = new CountingGit("from git");

		Assert.Equal("feature/fast-pages", await GetListedBranchAsync(git));
		Assert.Equal(0, git.Calls);

		// Nothing is remembered: a checkout that moved shows its new branch.
		WriteHead("ref: refs/heads/main\n");
		Assert.Equal("main", await GetListedBranchAsync(git));
	}

	[Theory]
	[InlineData("3f2c1d0b9a8e7f6d5c4b3a291807f6e5d4c3b2a1\n")]
	[InlineData("ref: refs/heads/.invalid\n")]
	[InlineData(null)]
	public async Task ProjectsList_AsksGit_WhenHeadDoesNotNameABranch(string? head)
	{
		if (head != null)
		{
			WriteHead(head);
		}

		Assert.Equal("from git", await GetListedBranchAsync(new CountingGit("from git")));
	}

	[Fact]
	public async Task GitHubCliChecks_RememberAYes_ButAskAgainAfterANo()
	{
		var git = new CountingGit(null);
		using var cache = new MemoryCache(new MemoryCacheOptions());
		GitController Controller() => new(git, cache);

		Assert.Equal(false, Value(await Controller().IsGitHubCliAuthenticated(default)));
		git.IsSignedIn = true;
		Assert.Equal(true, Value(await Controller().IsGitHubCliAuthenticated(default)));
		Assert.Equal(true, Value(await Controller().IsGitHubCliAuthenticated(default)));
		Assert.Equal(2, git.Calls);

		// Installed and signed in are separate answers.
		git.IsSignedIn = false;
		Assert.Equal(false, Value(await Controller().IsGitHubCliAvailable(default)));

		static object? Value(IActionResult result) => Assert.IsType<OkObjectResult>(result).Value;
	}

	[Fact]
	public async Task JobPage_IsNotSentTheRawOutputItNeverShows()
	{
		var job = CreateJob(1);
		await AddJobsAsync(job);
		await using var dbContext = new VibeSwarmDbContext(_options);

		var result = await new JobsController(CreateJobService(dbContext)).GetByIdWithMessages(job.Id, default);

		var sent = Assert.IsType<Job>(Assert.IsType<OkObjectResult>(result).Value);
		Assert.Null(sent.Output);
		Assert.Equal("console", sent.ConsoleOutput);
		// A failed response logs its error through the same context, which must not save the cleared output.
		await dbContext.SaveChangesAsync();
		await using var freshContext = new VibeSwarmDbContext(_options);
		Assert.Equal("output", (await freshContext.Jobs.SingleAsync()).Output);
	}

	[Fact]
	public void Project_IsSentWithoutItsRepoMap()
	{
		var json = JsonSerializer.Serialize(new Project { Name = "Api", RepoMap = "src/App.cs", Memory = "Use tabs" });

		Assert.DoesNotContain("src/App.cs", json);
		Assert.Contains("Use tabs", json);
	}

	private void WriteHead(string content)
	{
		Directory.CreateDirectory(Path.Combine(_checkout, ".git"));
		File.WriteAllText(Path.Combine(_checkout, ".git", "HEAD"), content);
	}

	private async Task<string?> GetListedBranchAsync(CountingGit git)
	{
		await using var dbContext = new VibeSwarmDbContext(_options);
		var service = new ProjectService(dbContext, new ProjectEnvironmentCredentialServiceStub(), git);
		return Assert.Single(await service.GetAllWithStatsAsync()).CurrentBranch;
	}

	private Job CreateJob(int hour, Action<Job>? configure = null)
	{
		var createdAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(hour);
		var job = new Job
		{
			Id = Guid.NewGuid(),
			ProjectId = _project.Id,
			ProviderId = _provider.Id,
			Title = $"Job {hour}",
			GoalPrompt = "Do it",
			Status = JobStatus.Completed,
			CreatedAt = createdAt,
			CompletedAt = createdAt.AddMinutes(30),
			Output = "output",
			ConsoleOutput = "console",
			GitDiff = $"diff of Job {hour}"
		};
		configure?.Invoke(job);
		return job;
	}

	private async Task AddJobsAsync(params Job[] jobs)
	{
		await using var dbContext = new VibeSwarmDbContext(_options);
		dbContext.Jobs.AddRange(jobs);
		await dbContext.SaveChangesAsync();
		_sql.Reads.Clear();
	}

	private static JobService CreateJobService(VibeSwarmDbContext dbContext) => new(dbContext, new ServiceCollection().BuildServiceProvider());

	private void AssertReadsNoLogs()
	{
		Assert.NotEmpty(_sql.Reads);
		Assert.DoesNotContain(_sql.Reads, sql => sql.Contains(".\"ConsoleOutput\"") || sql.Contains(".\"Output\""));
	}

	private sealed class SqlLog : DbCommandInterceptor
	{
		public List<string> Reads { get; } = [];

		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
			InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			Reads.Add(command.CommandText);
			return ValueTask.FromResult(result);
		}
	}

	private sealed class CountingGit(string? branch) : FakeVersionControlServiceBase
	{
		public int Calls { get; private set; }

		public bool IsSignedIn { get; set; }

		public override Task<bool> IsGitRepositoryAsync(string workingDirectory, CancellationToken cancellationToken = default) => Count(true);
		public override Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken cancellationToken = default) => Count(branch);
		public override Task<bool> IsGitHubCliAvailableAsync(CancellationToken cancellationToken = default) => Count(IsSignedIn);
		public override Task<bool> IsGitHubCliAuthenticatedAsync(CancellationToken cancellationToken = default) => Count(IsSignedIn);

		private Task<TResult> Count<TResult>(TResult result)
		{
			Calls++;
			return Task.FromResult(result);
		}
	}

	private sealed class ProjectEnvironmentCredentialServiceStub : IProjectEnvironmentCredentialService
	{
		public void PrepareForStorage(Project project, IReadOnlyCollection<ProjectEnvironment>? existingEnvironments = null) { }
		public void PopulateForEditing(Project? project) { }
		public void PopulateForExecution(Project? project) { }
		public Dictionary<string, string>? BuildJobEnvironmentVariables(Project? project) => null;
	}
}

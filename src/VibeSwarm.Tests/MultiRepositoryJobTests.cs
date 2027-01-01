using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Web.Safety;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>
/// Runs whole jobs against real repositories, each with its own origin, with a scripted agent in
/// place of a CLI: where a job starts, and what becomes of its work in each repository.
/// </summary>
public sealed class MultiRepositoryJobTests : IDisposable
{
	private readonly GitCommandExecutor _git = new();
	private readonly string _root = Path.Combine(Path.GetTempPath(), "vibeswarm-tests", Guid.NewGuid().ToString("N"));
	private readonly DbContextOptions<VibeSwarmDbContext> _dbOptions;
	private readonly Guid _projectId = Guid.NewGuid();
	private readonly Guid _webId = Guid.NewGuid();
	private readonly Guid _docsId = Guid.NewGuid();
	private readonly Guid _jobId = Guid.NewGuid();

	public MultiRepositoryJobTests()
	{
		Directory.CreateDirectory(_root);
		// A file rather than one shared connection: the processor's heartbeats write from another thread.
		_dbOptions = new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite($"Data Source={Path.Combine(_root, "test.db")};Pooling=False").Options;
		using var db = new VibeSwarmDbContext(_dbOptions);
		db.Database.EnsureCreated();
	}

	private string ProjectFolder => ProjectFiles.GetFolder(_projectId);

	[Fact]
	public async Task AJobInSeveralRepositories_StartsInAFolderHoldingThem_AndCommitsAndPushesEach()
	{
		await SeedAsync(configureJob: job => job.RepositoryIds = [_projectId, _webId]);
		var docsBefore = await OriginHeadAsync("docs");
		List<string> linked = [];
		var agent = new ScriptedAgent(async folder =>
		{
			linked = Directory.EnumerateDirectories(folder).Select(path => Path.GetFileName(path)).Order().ToList();
			await File.WriteAllTextAsync(Path.Combine(folder, "api", "app.txt"), "changed\n");
			await File.WriteAllTextAsync(Path.Combine(folder, "web", "page.txt"), "new\n");
		});

		await RunAsync(agent);

		Assert.Equal(ProjectFolder, Assert.Single(agent.Folders));
		Assert.Equal([".vibeswarm", "api", "web"], linked);
		Assert.Contains("REPOSITORIES", agent.Rules[0]);
		Assert.Contains(Repo("web"), agent.Rules[0]);
		Assert.Contains($"change nothing there: docs ({Repo("docs")})", agent.Rules[0]);

		var job = await LoadJobAsync();
		Assert.Equal(JobStatus.Completed, job.Status);
		Assert.Null(job.ErrorMessage);
		Assert.Equal([("api", "main", 1), ("web", "main", 1)], job.Repositories!.Select(repository => (repository.Name, repository.Branch!, repository.ChangedFilesCount!.Value)));
		Assert.Equal(["app.txt", "page.txt"], [await ChangedInLastCommitAsync("api"), await ChangedInLastCommitAsync("web")]);
		Assert.Equal(await OriginHeadAsync("api"), job.Repositories![0].GitCommitHash);
		Assert.Equal(await OriginHeadAsync("web"), job.Repositories![1].GitCommitHash);
		Assert.Equal(docsBefore, await OriginHeadAsync("docs"));

		// The job's own fields sum the repositories up.
		Assert.Equal(job.Repositories[0].GitCommitHash, job.GitCommitHash);
		Assert.Equal(2, job.ChangedFilesCount);
		Assert.Equal(["api/app.txt", "web/page.txt"], GitDiffParser.ParseDiff(job.GitDiff!).Select(file => file.FileName).Order());
	}

	[Fact]
	public async Task AJobThatNamesNone_WorksInAllOfThem_AndOnesItLeavesAloneAreNotCommitted()
	{
		await SeedAsync();
		var apiBefore = await OriginHeadAsync("api");
		var agent = new ScriptedAgent(folder => File.WriteAllTextAsync(Path.Combine(folder, "docs", "guide.txt"), "new\n"));

		await RunAsync(agent);

		var job = await LoadJobAsync();
		Assert.Equal([_projectId, _webId, _docsId], job.RepositoryIds);
		Assert.Equal([0, 0, 1], job.Repositories!.Select(repository => repository.ChangedFilesCount));
		Assert.Equal(await OriginHeadAsync("docs"), job.GitCommitHash);
		Assert.Equal(apiBefore, await OriginHeadAsync("api"));
	}

	[Fact]
	public async Task AJobOfAProjectWithOneRepository_StartsInIt_AndStillDoesOnceTheProjectHasMore()
	{
		await SeedAsync(configureProject: project => project.AdditionalRepositories.Clear());
		var agent = new ScriptedAgent(folder => File.WriteAllTextAsync(Path.Combine(folder, "app.txt"), $"{Guid.NewGuid()}\n"));

		await RunAsync(agent);

		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			db.ProjectRepositories.Add(new ProjectRepository { Id = _webId, ProjectId = _projectId, Name = "web", Path = Repo("web"), Branch = "main" });
			await db.SaveChangesAsync();
			Assert.True(await CreateJobService(db).ContinueJobAsync(_jobId, "One more thing."));
		}

		await RunAsync(agent);

		Assert.Equal([Repo("api"), Repo("api")], agent.Folders);
		var job = await LoadJobAsync();
		Assert.Empty(job.RepositoryIds!);
		Assert.Null(job.Repositories);
		Assert.Equal(await OriginHeadAsync("api"), job.GitCommitHash);
		Assert.Equal(["app.txt"], GitDiffParser.ParseDiff(job.GitDiff!).Select(file => file.FileName));
	}

	[Fact]
	public async Task AFailedBuildInOne_HoldsTheWorkInAll_AndAFollowUpBuildsOnIt()
	{
		await SeedAsync(
			project =>
			{
				project.BuildVerificationEnabled = true;
				project.BuildCommand = "true";
				project.AdditionalRepositories.Single(repository => repository.Id == _webId).BuildCommand = "test -f fixed.txt";
			},
			job => job.RepositoryIds = [_projectId, _webId]);
		var before = (Api: await OriginHeadAsync("api"), Web: await OriginHeadAsync("web"));

		await RunAsync(new ScriptedAgent(async folder =>
		{
			await File.WriteAllTextAsync(Path.Combine(folder, "api", "app.txt"), "changed\n");
			await File.WriteAllTextAsync(Path.Combine(folder, "web", "page.txt"), "new\n");
		}));

		var held = await LoadJobAsync();
		Assert.Equal(before, (await OriginHeadAsync("api"), await OriginHeadAsync("web")));
		Assert.Null(held.GitCommitHash);
		Assert.False(held.BuildVerified);
		Assert.Contains("=== web ===", held.BuildOutput);
		Assert.Null(held.Repositories![0].Problem);
		Assert.NotNull(held.Repositories[1].Problem);
		Assert.All(held.Repositories, repository => Assert.NotNull(repository.WorkSnapshotCommit));

		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			Assert.True(await CreateJobService(db).ContinueJobAsync(_jobId, "Fix the build."));
		}

		var found = (Api: string.Empty, Web: false);
		await RunAsync(new ScriptedAgent(async folder =>
		{
			found = (await File.ReadAllTextAsync(Path.Combine(folder, "api", "app.txt")), File.Exists(Path.Combine(folder, "web", "page.txt")));
			await File.WriteAllTextAsync(Path.Combine(folder, "web", "fixed.txt"), "fixed\n");
		}));

		Assert.Equal(("changed\n", true), found);
		var delivered = await LoadJobAsync();
		Assert.Equal(JobStatus.Completed, delivered.Status);
		Assert.Null(delivered.ErrorMessage);
		Assert.All(delivered.Repositories!, repository => Assert.Null(repository.Problem));
		Assert.Equal("app.txt", await ChangedInLastCommitAsync("api"));
		Assert.Equal("fixed.txt\npage.txt", await ChangedInLastCommitAsync("web"));
	}

	[Fact]
	public async Task UncommittedWorkInOne_IsMovedToARecoveryBranchThere()
	{
		await SeedAsync(configureJob: job => job.RepositoryIds = [_projectId, _webId]);
		await File.WriteAllTextAsync(Path.Combine(Repo("web"), "app.txt"), "mine\n");

		await RunAsync(new ScriptedAgent(folder => File.WriteAllTextAsync(Path.Combine(folder, "api", "app.txt"), "changed\n")));

		var job = await LoadJobAsync();
		Assert.Null(job.Repositories![0].RecoveryBranch);
		Assert.StartsWith("vibeswarm/recovery/", job.Repositories[1].RecoveryBranch);
		Assert.Equal("mine", await GitAsync(Repo("web"), $"show {job.Repositories[1].RecoveryBranch}:app.txt"));
		Assert.Equal("", await GitAsync(Repo("web"), "status --porcelain"));
	}

	[Fact]
	public async Task AJobOnABranchOfItsOwn_WorksOnThatBranchInEach()
	{
		await SeedAsync(configureJob: job =>
		{
			job.RepositoryIds = [_projectId, _webId];
			job.Branch = "feature/menu";
		});

		await RunAsync(new ScriptedAgent(async folder =>
		{
			await File.WriteAllTextAsync(Path.Combine(folder, "api", "app.txt"), "changed\n");
			await File.WriteAllTextAsync(Path.Combine(folder, "web", "app.txt"), "changed\n");
		}));

		var job = await LoadJobAsync();
		Assert.Null(job.ErrorMessage);
		Assert.Equal(["feature/menu", "feature/menu"], job.Repositories!.Select(repository => repository.Branch));
		Assert.Equal(job.Repositories![1].GitCommitHash, await GitAsync(Path.Combine(_root, "web.git"), "rev-parse feature/menu"));
		Assert.Equal(job.Repositories![1].GitCommitBefore, await OriginHeadAsync("web"));
	}

	[Fact]
	public async Task ACommitMadeByHand_IsRecordedOnItsRepository_AndTheJobIsCommittedOnceAllAre()
	{
		await SeedAsync(
			project => project.AutoCommitMode = AutoCommitMode.Off,
			job => job.RepositoryIds = [_projectId, _webId]);
		await RunAsync(new ScriptedAgent(async folder =>
		{
			await File.WriteAllTextAsync(Path.Combine(folder, "api", "app.txt"), "changed\n");
			await File.WriteAllTextAsync(Path.Combine(folder, "web", "page.txt"), "new\n");
		}));
		await using var db = new VibeSwarmDbContext(_dbOptions);
		var jobService = CreateJobService(db);

		Assert.True(await jobService.UpdateGitCommitHashAsync(_jobId, "bbbbbbb", _webId));
		Assert.Null((await LoadJobAsync()).GitCommitHash);
		Assert.True(await jobService.UpdateGitCommitHashAsync(_jobId, "aaaaaaa", _projectId));
		Assert.Equal("aaaaaaa", (await LoadJobAsync()).GitCommitHash);
		Assert.False(await jobService.UpdateGitCommitHashAsync(_jobId, "ccccccc", _docsId));

		// Discarding one repository's changes leaves the other's on the job.
		Assert.True(await jobService.UpdateGitDiffAsync(_jobId, null, _webId));
		var job = await LoadJobAsync();
		Assert.Equal(["api/app.txt"], GitDiffParser.ParseDiff(job.GitDiff!).Select(file => file.FileName));
		Assert.Equal([1, 0], job.Repositories!.Select(repository => repository.ChangedFilesCount));
		Assert.Equal(1, job.ChangedFilesCount);
	}

	private string Repo(string name) => Path.Combine(_root, name);

	private async Task SeedAsync(Action<Project>? configureProject = null, Action<Job>? configureJob = null)
	{
		foreach (var name in new[] { "api", "web", "docs" })
		{
			await GitAsync(_root, $"init -q --bare -b main {name}.git");
			await GitAsync(_root, $"clone -q {name}.git {name}");
			await GitAsync(Repo(name), "config user.email tests@example.com");
			await GitAsync(Repo(name), "config user.name Tests");
			await GitAsync(Repo(name), "config commit.gpgsign false");
			await File.WriteAllTextAsync(Path.Combine(Repo(name), "app.txt"), "base\n");
			await GitAsync(Repo(name), "add -A");
			await GitAsync(Repo(name), "commit -qm base");
			await GitAsync(Repo(name), "push -q -u origin main");
		}

		var project = new Project
		{
			Id = _projectId,
			Name = "Shop",
			WorkingPath = Repo("api"),
			Trust = ProjectTrust.Trusted,
			AutoCommitMode = AutoCommitMode.CommitAndPush,
			AdditionalRepositories =
			[
				new ProjectRepository { Id = _webId, Name = "web", Path = Repo("web"), Branch = "main", SortOrder = 0 },
				new ProjectRepository { Id = _docsId, Name = "docs", Path = Repo("docs"), Branch = "main", SortOrder = 1 }
			]
		};
		configureProject?.Invoke(project);
		var provider = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, IsEnabled = true };
		var job = new Job { Id = _jobId, ProjectId = _projectId, ProviderId = provider.Id, GoalPrompt = "Add a menu", Status = JobStatus.New };
		configureJob?.Invoke(job);
		await using var db = new VibeSwarmDbContext(_dbOptions);
		db.AddRange(project, provider, job);
		await db.SaveChangesAsync();
	}

	private async Task RunAsync(ScriptedAgent agent)
	{
		var services = new ServiceCollection();
		services.AddScoped(_ => new VibeSwarmDbContext(_dbOptions));
		services.AddProjectSafety();
		services.AddLogging();
		services.AddSingleton<IGitCommandExecutor>(_git);
		services.AddScoped<IProjectMemoryService, ProjectMemoryService>();
		services.AddScoped<IJobService>(scope => CreateJobService(scope.GetRequiredService<VibeSwarmDbContext>()));
		services.AddSingleton<IProviderService>(new StubProviderService());
		await using var provider = services.BuildServiceProvider();
		var processor = new JobProcessingService(
			provider.GetRequiredService<IServiceScopeFactory>(),
			NullLogger<JobProcessingService>.Instance,
			new VersionControlService(_git, NullLogger<VersionControlService>.Instance),
			interactionResponseService: new InMemoryInteractionResponseService(),
			projectEnvironmentCredentialService: new NoOpProjectEnvironmentCredentialService(),
			workSnapshots: new JobWorkSnapshotService(_git, NullLogger<JobWorkSnapshotService>.Instance))
		{
			ProviderFactoryOverride = _ => agent,
			FetchRetryDelays = []
		};

		await using var db = new VibeSwarmDbContext(_dbOptions);
		var job = await db.Jobs.Include(j => j.Project).ThenInclude(project => project!.AdditionalRepositories).Include(j => j.Provider).SingleAsync(j => j.Id == _jobId);
		var contextType = typeof(JobProcessingService).GetNestedType("JobExecutionContext", BindingFlags.NonPublic)!;
		var context = Activator.CreateInstance(contextType)!;
		using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(1));
		contextType.GetProperty("CancellationTokenSource")!.SetValue(context, cancellation);
		var process = typeof(JobProcessingService).GetMethod("ProcessJobAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
		await (Task)process.Invoke(processor,
			[job, CreateJobService(db), new StubProviderService(), db, new SkillStorageService(db, NullLogger<SkillStorageService>.Instance), context, cancellation.Token])!;
	}

	private static JobService CreateJobService(VibeSwarmDbContext db) => new(db, new ServiceCollection().BuildServiceProvider());

	private async Task<Job> LoadJobAsync()
	{
		await using var db = new VibeSwarmDbContext(_dbOptions);
		return await db.Jobs.AsNoTracking().SingleAsync(job => job.Id == _jobId);
	}

	private Task<string> OriginHeadAsync(string name) => GitAsync(Path.Combine(_root, $"{name}.git"), "rev-parse main");

	private async Task<string> ChangedInLastCommitAsync(string name) =>
		string.Join("\n", (await GitAsync(Path.Combine(_root, $"{name}.git"), "show --format= --name-only main")).Split('\n').Order());

	private async Task<string> GitAsync(string workingDirectory, string arguments)
	{
		var result = await _git.ExecuteAsync(arguments, workingDirectory);
		Assert.True(result.Success, $"git {arguments} failed: {result.Error}");
		return result.Output.Trim();
	}

	public void Dispose()
	{
		ProjectFiles.Delete(_projectId);
		try
		{
			Directory.Delete(_root, recursive: true);
		}
		catch (IOException)
		{
		}
	}

	private sealed class ScriptedAgent(Func<string, Task> work) : SdkProviderBase(new Provider { Name = "Claude", Type = ProviderType.Claude })
	{
		public List<string> Folders { get; } = [];
		public List<string> Rules { get; } = [];

		public override ProviderType Type => ProviderType.Claude;
		public override Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
		public override Task<string> ExecuteAsync(string prompt, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);

		public override async Task<ExecutionResult> ExecuteWithSessionAsync(
			string prompt,
			string? sessionId = null,
			string? workingDirectory = null,
			IProgress<ExecutionProgress>? progress = null,
			CancellationToken cancellationToken = default)
		{
			Folders.Add(workingDirectory!);
			Rules.Add(CurrentAppendSystemPrompt ?? string.Empty);
			await work(workingDirectory!);
			return new ExecutionResult { Success = true, SessionId = "session-1", Output = "Done." };
		}

		public override Task<ProviderInfo> GetProviderInfoAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderInfo());
		public override Task<UsageLimits> GetUsageLimitsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new UsageLimits());
		public override Task<SessionSummary> GetSessionSummaryAsync(string? sessionId, string? workingDirectory = null, string? fallbackOutput = null, CancellationToken cancellationToken = default) => Task.FromResult(new SessionSummary());
		public override Task<PromptResponse> GetPromptResponseAsync(string prompt, string? workingDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult(PromptResponse.Fail("not used"));
		public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
	}

	private sealed class StubProviderService : FakeProviderServiceBase;

	private sealed class NoOpProjectEnvironmentCredentialService : IProjectEnvironmentCredentialService
	{
		public void PrepareForStorage(Project project, IReadOnlyCollection<ProjectEnvironment>? existingEnvironments = null) { }
		public void PopulateForEditing(Project? project) { }
		public void PopulateForExecution(Project? project) { }
		public Dictionary<string, string>? BuildJobEnvironmentVariables(Project? project) => null;
	}
}

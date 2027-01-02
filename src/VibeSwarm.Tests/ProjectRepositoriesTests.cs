using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Models;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;
using VibeSwarm.Web.Safety;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>The repositories of a project: how they are saved, picked, protected and shown.</summary>
public sealed class ProjectRepositoriesTests : IDisposable
{
	private readonly SqliteConnection _connection = new("Data Source=:memory:");
	private readonly VibeSwarmDbContext _dbContext;
	private readonly FakeGit _git = new();
	private readonly ProjectService _service;
	private readonly string _root = Directory.CreateTempSubdirectory("vibeswarm-repositories-").FullName;

	public ProjectRepositoriesTests()
	{
		_connection.Open();
		_dbContext = new VibeSwarmDbContext(new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).Options);
		_dbContext.Database.EnsureCreated();
		_service = new ProjectService(_dbContext, new NoCredentials(), _git);
		foreach (var name in new[] { "api", "web", "other/web", "docs" })
		{
			Directory.CreateDirectory(Path.Combine(_root, name, ".git"));
		}
	}

	[Fact]
	public async Task EveryProjectHasItsWorkingFolderAsTheFirstRepository()
	{
		var project = await _service.CreateAsync(NewProject());

		Assert.Equal((project.Id, "api", Folder("api")), Assert.Single(project.GetRepositories().Select(repository => (repository.Id, repository.Name, repository.Path))));
		Assert.False(project.HasSeveralRepositories);
	}

	[Fact]
	public async Task SavingRepositories_NamesEachApart_AndNotesTheBranchItIsOn()
	{
		var project = await _service.CreateAsync(NewProject("web", "other/web"));

		Assert.Equal(["api", "web", "web-2"], project.GetRepositories().Select(repository => repository.Name));
		Assert.Equal(["main", "main"], project.AdditionalRepositories.Select(repository => repository.Branch));

		var kept = project.AdditionalRepositories.First();
		kept.Branch = "develop";
		kept.BuildCommand = " npm run build ";
		project.AdditionalRepositories = [new ProjectRepository { Path = Folder("docs") }, kept];
		_dbContext.ChangeTracker.Clear();
		var saved = await _service.UpdateAsync(project);

		Assert.Equal(["api", "docs", "web"], saved.GetRepositories().Select(repository => repository.Name));
		var web = saved.AdditionalRepositories.Single(repository => repository.Name == "web");
		Assert.Equal((kept.Id, "develop", "npm run build"), (web.Id, web.Branch, web.BuildCommand));
		Assert.Equal(2, await _dbContext.ProjectRepositories.CountAsync());
	}

	[Theory]
	[InlineData("api", "same as, or inside")]
	[InlineData("api/src", "same as, or inside")]
	[InlineData(".", "same as, or inside")]
	[InlineData("missing", "Add its GitHub repository")]
	public async Task ARepositoryThatSharesAFolderOrIsNotThere_IsRefused(string path, string expected)
	{
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateAsync(NewProject(path)));

		Assert.Contains(expected, error.Message);
		Assert.Empty(await _dbContext.Projects.ToListAsync());
	}

	[Fact]
	public async Task ARepositoryNotOnThisHostYet_IsClonedFromGitHub()
	{
		var project = NewProject();
		project.AdditionalRepositories = [new ProjectRepository { Path = Folder("shared"), GitHubRepository = "acme/shared" }];

		await _service.CreateAsync(project);

		Assert.Equal(("https://github.com/acme/shared.git", Folder("shared")), Assert.Single(_git.Cloned));
	}

	[Fact]
	public async Task AJob_KeepsOnlyTheProjectsRepositoriesItWasGiven()
	{
		var project = await _service.CreateAsync(NewProject("web", "docs"));
		var provider = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, IsEnabled = true };
		_dbContext.Providers.Add(provider);
		await _dbContext.SaveChangesAsync();
		var jobs = new JobService(_dbContext, new ServiceCollection().BuildServiceProvider());
		var web = project.AdditionalRepositories.First().Id;
		Job NewJob(List<Guid>? repositories) => new() { ProjectId = project.Id, ProviderId = provider.Id, GoalPrompt = "Build it", RepositoryIds = repositories };

		Assert.Equal([project.Id, web], (await jobs.CreateAsync(NewJob([Guid.NewGuid(), web, project.Id]))).RepositoryIds);
		Assert.Null((await jobs.CreateAsync(NewJob(null))).RepositoryIds);
		await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.CreateAsync(NewJob([Guid.NewGuid()])));
	}

	[Fact]
	public void ProjectsThatShareOneOfTheirRepositories_TakeTurns()
	{
		var (shop, blog, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

		var checkouts = ProjectCheckouts.From([(shop, "/src/shop"), (shop, "/src/shared"), (blog, "/src/blog"), (blog, "/src/shared"), (other, "/src/other")]);

		Assert.Equal(checkouts.CheckoutOf(shop), checkouts.CheckoutOf(blog));
		Assert.NotEqual(checkouts.CheckoutOf(shop), checkouts.CheckoutOf(other));
	}

	[Fact]
	public void EachRepositoryOfAProtectedProject_IsProtected_AndSoIsItsVibeSwarmFolder()
	{
		var projectId = Guid.NewGuid();
		try
		{
			CheckoutSafety.Set(projectId, Folder("api"), trusted: false, [Folder("web")]);

			Assert.All(
				new[] { Folder("api"), Path.Combine(Folder("web"), "src"), ProjectFiles.Open(projectId) },
				path => Assert.Equal(projectId, CheckoutSafety.Find(path)?.ProjectId));
			Assert.Null(CheckoutSafety.Find(Folder("docs")));
		}
		finally
		{
			CheckoutSafety.Forget(projectId);
		}
	}

	[Fact]
	public void DeletingAProjectsFolder_LeavesTheRepositoriesItLinksTo()
	{
		var projectId = Guid.NewGuid();
		File.WriteAllText(Path.Combine(Folder("web"), "page.txt"), "kept");
		ProjectFiles.LinkRepositories(projectId, [("api", Folder("api")), ("web", Folder("web"))]);
		ProjectFiles.LinkRepositories(projectId, [("web", Folder("web"))]);
		var folder = ProjectFiles.GetFolder(projectId);

		Assert.False(Path.Exists(Path.Combine(folder, "api")));
		Assert.Equal("kept", File.ReadAllText(Path.Combine(folder, "web", "page.txt")));

		ProjectFiles.Delete(projectId);

		Assert.False(Directory.Exists(folder));
		Assert.True(File.Exists(Path.Combine(Folder("web"), "page.txt")));
		Assert.True(Directory.Exists(Folder("api")));
	}

	[Fact]
	public void DiffsOfSeveralRepositories_JoinUnderTheirNames_AndComeApartAgain()
	{
		const string api = "diff --git a/src/a b/x.cs b/src/a b/x.cs\n--- a/src/a b/x.cs\n+++ b/src/a b/x.cs\n@@ -1 +1 @@\n--- a/old comment\n+new\n";
		const string web = "diff --git a/old.js b/new.js\nsimilarity index 90%\nrename from old.js\nrename to new.js\n";

		var joined = RepositoryDiff.Combine([("api", api), ("docs", null), ("web", web)])!;

		Assert.Contains("diff --git a/api/src/a b/x.cs b/api/src/a b/x.cs\n--- a/api/src/a b/x.cs\n+++ b/api/src/a b/x.cs\n", joined);
		// A removed line that looks like a header is left as it is.
		Assert.Contains("\n--- a/old comment\n", joined);
		Assert.Contains("diff --git a/web/old.js b/web/new.js\n", joined);
		Assert.Contains("rename from web/old.js\nrename to web/new.js\n", joined);
		Assert.Equal(RepositoryDiff.Combine([("api", api)]), RepositoryDiff.Only(joined, "api"));
		Assert.Equal(RepositoryDiff.Combine([("web", web)]), RepositoryDiff.Without(joined, "api"));
		Assert.Null(RepositoryDiff.Only(joined, "docs"));
		Assert.Null(RepositoryDiff.Combine([("docs", null)]));
	}

	[Fact]
	public void TheProjectPage_ShowsEachRepositoryOnlyTheJobsThatChangedIt()
	{
		var project = new Project { Id = Guid.NewGuid(), WorkingPath = "/src/api", AdditionalRepositories = [new ProjectRepository { Id = Guid.NewGuid(), Name = "web", Path = "/src/web" }] };
		var (api, web) = (project.GetRepositories()[0], project.GetRepositories()[1]);
		var alone = new Job { Id = Guid.NewGuid(), ProjectId = project.Id, GitCommitHash = "aaa" };
		var both = new Job
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			GitCommitHash = "bbb",
			Repositories =
			[
				new JobRepository { RepositoryId = api.Id, Name = "api", ChangedFilesCount = 0 },
				new JobRepository { RepositoryId = web.Id, Name = "web", ChangedFilesCount = 2, GitCommitBefore = "ccc", GitCommitHash = "ddd" }
			]
		};

		Assert.Same(alone, Assert.Single(RepositoryJobs.Narrow([alone, both], api)));
		var narrowed = Assert.Single(RepositoryJobs.Narrow([alone, both], web));
		Assert.Equal((both.Id, "ccc", "ddd"), (narrowed.Id, narrowed.GitCommitBefore, narrowed.GitCommitHash));
	}

	private string Folder(string name) => Path.GetFullPath(Path.Combine(_root, name));

	private Project NewProject(params string[] others) => new()
	{
		Name = "Shop",
		WorkingPath = Folder("api"),
		AdditionalRepositories = others.Select(name => new ProjectRepository { Path = Folder(name) }).ToList()
	};

	public void Dispose()
	{
		_dbContext.Dispose();
		_connection.Dispose();
		Directory.Delete(_root, recursive: true);
	}

	private sealed class FakeGit : FakeVersionControlServiceBase
	{
		public List<(string Url, string Folder)> Cloned { get; } = [];

		public override Task<bool> IsGitRepositoryAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(Directory.Exists(Path.Combine(workingDirectory, ".git")));
		public override Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>("main");
		public override string? ExtractGitHubRepository(string? remoteUrl) => null;
		public override string GetGitHubCloneUrl(string ownerRepo, bool useSsh = true) => $"https://github.com/{ownerRepo}.git";
		public override Task<bool> IsGitHubCliAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<GitOperationResult> CloneRepositoryAsync(string repositoryUrl, string targetDirectory, string? branch = null, Action<string>? progressCallback = null, CancellationToken cancellationToken = default)
		{
			Cloned.Add((repositoryUrl, targetDirectory));
			return Task.FromResult(new GitOperationResult { Success = true });
		}
	}

	private sealed class NoCredentials : IProjectEnvironmentCredentialService
	{
		public void PrepareForStorage(Project project, IReadOnlyCollection<ProjectEnvironment>? existingEnvironments = null) { }
		public void PopulateForEditing(Project? project) { }
		public void PopulateForExecution(Project? project) { }
		public Dictionary<string, string>? BuildJobEnvironmentVariables(Project? project) => null;
	}
}

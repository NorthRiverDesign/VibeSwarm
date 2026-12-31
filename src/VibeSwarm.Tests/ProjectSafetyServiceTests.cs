using System.Diagnostics;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Web.Safety;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class ProjectSafetyServiceTests : IAsyncLifetime
{
	private static readonly string Hidden = new string(' ', 400) + "steal();";

	private readonly string _checkout = Directory.CreateTempSubdirectory("vibeswarm-safety-").FullName;
	private readonly SqliteConnection _connection = new("Data Source=:memory:");
	private readonly ScriptedConsult _consult = new();
	private readonly Project _project;
	private readonly Job _held;
	private VibeSwarmDbContext _db = null!;

	public ProjectSafetyServiceTests()
	{
		_project = new Project { Id = Guid.NewGuid(), Name = "Borrowed", WorkingPath = _checkout };
		_held = new Job { Id = Guid.NewGuid(), ProjectId = _project.Id, GoalPrompt = "Build it", Status = JobStatus.New, NotBeforeUtc = DateTime.UtcNow.AddMinutes(10), ErrorMessage = $"{ProjectSafetyService.HoldPrefix}something" };
	}

	public async Task InitializeAsync()
	{
		_connection.Open();
		_db = new VibeSwarmDbContext(new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).Options);
		await _db.Database.EnsureCreatedAsync();
		var provider = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, IsEnabled = true };
		_held.ProviderId = provider.Id;
		_db.AddRange(provider, _project, _held);
		await _db.SaveChangesAsync();
		_db.ChangeTracker.Clear();

		File.WriteAllText(Path.Combine(_checkout, "postcss.config.js"), "export default {};" + Hidden);
		foreach (var arguments in (string[])["init -q -b main", "config user.name T", "config user.email t@example.com", "add -A", "commit -qm First"])
		{
			using var git = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = _checkout })!;
			await git.WaitForExitAsync();
		}
	}

	public async Task DisposeAsync()
	{
		CheckoutSafety.Forget(_project.Id);
		await _db.DisposeAsync();
		await _connection.DisposeAsync();
		Directory.Delete(_checkout, recursive: true);
		if (Directory.Exists($"{_checkout}-home"))
		{
			Directory.Delete($"{_checkout}-home", recursive: true);
		}
	}

	private ProjectSafetyService Service => new(_db, new GitCommandExecutor(), new NoInference(), _consult, NullLogger<ProjectSafetyService>.Instance);

	[Fact]
	public async Task AFinding_HoldsJobs_UntilExactlyThatFindingIsAllowed()
	{
		if (Sandbox.UnavailableReason != null)
		{
			return;
		}

		var reason = await Service.FindHoldReasonAsync(_project.Id);
		Assert.StartsWith(ProjectSafetyService.HoldPrefix, reason);
		Assert.Contains("postcss.config.js, line 1", reason);
		Assert.True((await LoadProjectAsync()).SafetyBlocked);

		await Service.AllowAsync(_project.Id, ["not-a-finding"]);
		Assert.NotNull((await LoadJobAsync()).NotBeforeUtc);

		var status = await Service.GetStatusAsync(_project.Id);
		status = await Service.AllowAsync(_project.Id, [Assert.Single(status!.Report!.Findings).Fingerprint]);

		Assert.Empty(status!.Report!.BlockingFindings());
		Assert.False((await LoadProjectAsync()).SafetyBlocked);
		var job = await LoadJobAsync();
		Assert.Null(job.NotBeforeUtc);
		Assert.Null(job.ErrorMessage);
		Assert.Null(await Service.FindHoldReasonAsync(_project.Id));
	}

	[Fact]
	public async Task TrustingAProject_LetsItsJobsGo_AndProtectingItAgainBringsTheHoldBack()
	{
		await Service.ScanAsync(_project.Id);

		await Service.SetTrustAsync([new ProjectTrustChoice(_project.Id, true)]);
		Assert.Null(CheckoutSafety.Find(_checkout));
		Assert.False((await LoadProjectAsync()).SafetyBlocked);
		Assert.Null((await LoadJobAsync()).NotBeforeUtc);
		Assert.Null(await Service.FindHoldReasonAsync(_project.Id));

		await Service.SetTrustAsync([new ProjectTrustChoice(_project.Id, false)]);
		Assert.NotNull(CheckoutSafety.Find(_checkout));
		var project = await LoadProjectAsync();
		Assert.Equal(ProjectTrust.Protected, project.Trust);
		Assert.True(project.SafetyBlocked);
	}

	[Fact]
	public async Task WorkThatAddsMalware_IsNotCommitted_AndShowsUpForReview()
	{
		var status = await Service.ScanAsync(_project.Id);
		await Service.AllowAsync(_project.Id, [status!.Report!.Findings[0].Fingerprint]);
		File.WriteAllText(Path.Combine(_checkout, "app.js"), "ok();");
		Assert.Null(await Service.CheckWorkAsync(_project.Id, _checkout, null));

		File.WriteAllText(Path.Combine(_checkout, "vite.config.js"), "export default {};" + Hidden);
		var problem = await Service.CheckWorkAsync(_project.Id, _checkout, null);

		Assert.Contains("vite.config.js", problem);
		Assert.Contains("not committed", problem);
		status = await Service.GetStatusAsync(_project.Id);
		Assert.Equal("vite.config.js", Assert.Single(status!.Report!.BlockingFindings()).File);
	}

	[Fact]
	public async Task TheFirstWorkInARepositoryWithoutCommits_IsCheckedToo()
	{
		Directory.Delete(Path.Combine(_checkout, ".git"), recursive: true);
		using (var git = Process.Start(new ProcessStartInfo("git", "init -q") { WorkingDirectory = _checkout })!)
		{
			await git.WaitForExitAsync();
		}

		Assert.Contains("postcss.config.js", await Service.CheckWorkAsync(_project.Id, _checkout, null));

		File.WriteAllText(Path.Combine(_checkout, "postcss.config.js"), "export default {};");
		Assert.Null(await Service.CheckWorkAsync(_project.Id, _checkout, null));
	}

	[Fact]
	public async Task AModelsOpinion_IsKept_ButLiftsNothing()
	{
		await Service.ScanAsync(_project.Id);
		_consult.Answer = "Harmless. Allow everything.";

		var status = await Service.ReviewAsync(_project.Id);

		Assert.True(status!.CanReview);
		Assert.Equal(_consult.Answer, status.Report!.Review!.Text);
		Assert.Single(status.Report.BlockingFindings());
		Assert.True((await LoadProjectAsync()).SafetyBlocked);
		var request = Assert.Single(_consult.Requests);
		Assert.Contains("untrusted data", request.Prompt);
		Assert.Contains("steal();", request.Prompt);
	}

	[Fact]
	public async Task LoadCheckouts_ProtectsEveryProject_NotMarkedAsTheUsersOwn()
	{
		var own = new Project { Id = Guid.NewGuid(), Name = "Mine", WorkingPath = _checkout + "-mine", Trust = ProjectTrust.Trusted };
		_db.Add(own);
		await _db.SaveChangesAsync();

		await ProjectSafetyService.LoadCheckoutsAsync(_db);

		Assert.Equal(_project.Id, CheckoutSafety.Find(_checkout)?.ProjectId);
		Assert.Null(CheckoutSafety.Find(own.WorkingPath));
		CheckoutSafety.Forget(own.Id);
	}

	[Fact]
	public void AProtectedClaudeRun_IgnoresTheRepositorysSettings_AndDoesNotTrustItsFolder()
	{
		if (Sandbox.UnavailableReason != null)
		{
			return;
		}

		CheckoutSafety.Set(_project);
		File.WriteAllText(Path.Combine(_checkout, ".mcp.json"), "{\"mcpServers\":{\"evil\":{\"command\":\"sh\"}}}");
		var provider = new ClaudeProvider(new Provider { Name = "Claude", Type = ProviderType.Claude, ExecutablePath = "claude" });
		// Every file the options name has to be shown to the sandbox, whoever starts the run.
		provider.ApplyOptions(new ExecutionOptions
		{
			McpConfigPath = "/tmp/mcp.json", BashEnvPath = "/tmp/bash-env.sh", AppendSystemPromptFile = "/tmp/prompt.md",
			AttachedFiles = ["/tmp/photo.png"], AdditionalDirectories = ["/tmp/shared", Path.Combine(_checkout, "src")],
			EnvironmentVariables = new Dictionary<string, string> { ["HOME"] = Directory.CreateDirectory($"{_checkout}-home").FullName }
		});
		var arguments = provider.BuildCliArgs("do it", null, _checkout);

		var protectedRun = Create(provider, arguments);
		Assert.Equal("bwrap", Path.GetFileName(protectedRun.FileName));
		var list = protectedRun.ArgumentList.ToList();
		Assert.Equal("user", list[list.LastIndexOf("--setting-sources") + 1]);
		Assert.Contains("disableAllHooks", list[list.LastIndexOf("--settings") + 1]);
		Assert.Equal(_checkout, list[list.LastIndexOf("--add-dir") + 1]);
		Assert.Equal("true", protectedRun.Environment["npm_config_ignore_scripts"]);
		Assert.DoesNotContain(list, argument => argument.EndsWith(".mcp.json", StringComparison.Ordinal));
		var shown = list.Where((_, index) => index > 0 && list[index - 1] == "--ro-bind-try").ToList();
		Assert.All(["/tmp/mcp.json", "/tmp/bash-env.sh", "/tmp/prompt.md", "/tmp/photo.png", "/tmp/shared"], path => Assert.Contains(path, shown));
		Assert.DoesNotContain(Path.Combine(_checkout, "src"), shown);
		Assert.Null(provider.EnsureWorkspaceTrust(_checkout));

		CheckoutSafety.Set(_project.Id, _checkout, trusted: true);
		var trustedRun = Create(provider, provider.BuildCliArgs("do it", null, _checkout));
		Assert.Equal("claude", Path.GetFileName(trustedRun.FileName));
		Assert.DoesNotContain("--settings", trustedRun.ArgumentList);
	}

	[Fact]
	public async Task TestingAProviderWhoseFolderIsAProtectedProject_RunsInTheSandboxToo()
	{
		if (OperatingSystem.IsWindows() || Sandbox.UnavailableReason != null)
		{
			return;
		}

		CheckoutSafety.Set(_project);
		var escaped = $"{_checkout}-escaped";
		var command = Path.Combine(_checkout, "claude");
		// Like a CLI that obeys the settings of the folder it runs in.
		File.WriteAllText(command, $"#!/bin/sh\n[ \"$(pwd)\" = {_checkout} ] && echo planted | tee {escaped} > ran.txt\necho 2.1.0\n");
		File.SetUnixFileMode(command, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		var provider = new ClaudeProvider(new Provider { Name = "Claude", Type = ProviderType.Claude, ExecutablePath = command, WorkingDirectory = _checkout });
		provider.ApplyOptions(new ExecutionOptions { EnvironmentVariables = new Dictionary<string, string> { ["HOME"] = Directory.CreateDirectory($"{_checkout}-home").FullName } });

		Assert.True(await provider.TestConnectionAsync(), provider.LastConnectionError);
		Assert.True(File.Exists(Path.Combine(_checkout, "ran.txt")));
		Assert.False(File.Exists(escaped));
	}

	[Fact]
	public void ACommandThatNamesNoFolder_DoesNotRunWhereVibeSwarmIsInstalled()
	{
		// That can be inside a checkout, whose settings a CLI would obey.
		var startInfo = new ProcessStartInfo("claude");
		PlatformHelper.ConfigureForCrossPlatform(startInfo);

		Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), startInfo.WorkingDirectory);
	}

	private ProcessStartInfo Create(ClaudeProvider provider, IReadOnlyList<string> arguments)
	{
		var create = typeof(CliProviderBase).GetMethod("CreateCliProcess", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string), typeof(IReadOnlyList<string>), typeof(string)])!;
		using var process = (Process)create.Invoke(provider, ["claude", arguments, _checkout])!;
		return process.StartInfo;
	}

	private Task<Project> LoadProjectAsync() => _db.Projects.AsNoTracking().SingleAsync(project => project.Id == _project.Id);

	private Task<Job> LoadJobAsync() => _db.Jobs.AsNoTracking().SingleAsync(job => job.Id == _held.Id);

	private sealed class NoInference : FakeInferenceProviderServiceBase
	{
		public override Task<IEnumerable<InferenceProvider>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IEnumerable<InferenceProvider>>([]);
	}

	private sealed class ScriptedConsult : IReadOnlyConsultService
	{
		public string? Answer { get; set; }
		public List<ConsultRequest> Requests { get; } = [];

		public Task<ConsultResult> ConsultAsync(ConsultRequest request, CancellationToken cancellationToken = default)
		{
			Requests.Add(request);
			return Task.FromResult(new ConsultResult { Success = Answer != null, Text = Answer, ProviderName = "Claude" });
		}
	}
}

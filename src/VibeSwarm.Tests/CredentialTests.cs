using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Client.Components.Credentials;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>
/// Saved credentials for outside services: encrypted at rest, write-only from the editor, given to
/// a project's jobs or a single job, and handed to a run as variables and browser secrets without
/// a password or token ever appearing in the prompt.
/// </summary>
public sealed class CredentialTests : IDisposable
{
	private const string TotpKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

	private readonly SqliteConnection _connection;
	private readonly DbContextOptions<VibeSwarmDbContext> _dbOptions;
	private readonly string _dataProtectionDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-credential-tests-{Guid.NewGuid():N}");

	public CredentialTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		_dbOptions = new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).Options;
		Directory.CreateDirectory(_dataProtectionDirectory);
		using var dbContext = new VibeSwarmDbContext(_dbOptions);
		dbContext.Database.EnsureCreated();
	}

	[Fact]
	public async Task Save_EncryptsSecrets_ReadsOnlySayTheyAreSaved()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var service = CreateService(dbContext);

		var created = await service.CreateAsync(Forge());

		var stored = await dbContext.Credentials.AsNoTracking().SingleAsync();
		foreach (var (ciphertext, secret) in new[]
		{
			(stored.UsernameCiphertext, "me@example.com"),
			(stored.PasswordCiphertext, "hunter2"),
			(stored.TotpSecretCiphertext, TotpKey),
			(stored.ApiTokenCiphertext, "forge-token")
		})
		{
			Assert.False(string.IsNullOrEmpty(ciphertext));
			Assert.DoesNotContain(secret, ciphertext);
		}

		var listed = Assert.Single(await service.GetAllAsync());
		Assert.Equal(created.Id, listed.Id);
		Assert.Equal("me@example.com", listed.Username);
		Assert.Equal((true, true, true), (listed.HasPassword, listed.HasTotpSecret, listed.HasApiToken));
		Assert.Equal((null, null, null), (listed.Password, listed.TotpSecret, listed.ApiToken));

		var json = JsonSerializer.Serialize(listed);
		Assert.DoesNotContain("Ciphertext", json);
		Assert.DoesNotContain("hunter2", json);
	}

	[Fact]
	public async Task Update_KeepsABlankSecret_ReplacesATypedOne_AndClearsOnRequest()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var service = CreateService(dbContext);
		var created = await service.CreateAsync(Forge());
		var saved = await dbContext.Credentials.AsNoTracking().SingleAsync();

		// The editor sends back what it read: no secrets, so every one is kept.
		var listed = Assert.Single(await service.GetAllAsync());
		listed.Notes = "Production sites";
		await service.UpdateAsync(listed);
		var kept = await dbContext.Credentials.AsNoTracking().SingleAsync();
		Assert.Equal((saved.PasswordCiphertext, saved.TotpSecretCiphertext, saved.ApiTokenCiphertext), (kept.PasswordCiphertext, kept.TotpSecretCiphertext, kept.ApiTokenCiphertext));
		Assert.Equal("Production sites", kept.Notes);

		listed.Password = "new-password";
		listed.ClearTotpSecret = true;
		listed.ClearApiToken = true;
		var updated = await service.UpdateAsync(listed);

		Assert.Equal((true, false, false), (updated.HasPassword, updated.HasTotpSecret, updated.HasApiToken));
		var run = Assert.Single(await CreateService(dbContext).GetForRunAsync(new Job { Id = Guid.NewGuid(), CredentialIds = [created.Id] }));
		Assert.Equal("new-password", run.Password);
		Assert.Null(run.TotpSecret);
		Assert.Null(run.ApiToken);
	}

	[Theory]
	[InlineData("not a key", null, "isn't an authenticator key")]
	[InlineData(null, "ftp://forge.example.com", "http:// or https://")]
	public async Task Save_RefusesABadKeyOrAddress(string? totpSecret, string? url, string message)
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var credential = Forge();
		credential.TotpSecret = totpSecret;
		credential.Url = url;

		var error = await Assert.ThrowsAsync<ValidationException>(() => CreateService(dbContext).CreateAsync(credential));

		Assert.Contains(message, error.Message);
		Assert.Empty(dbContext.Credentials);
	}

	[Theory]
	[InlineData("laravel forge", "already exists")]
	[InlineData("Laravel-Forge!", "share the variable prefix CRED_LARAVEL_FORGE")]
	public async Task Save_RefusesANameThatWouldShareAnotherOnesVariables(string name, string message)
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var service = CreateService(dbContext);
		await service.CreateAsync(Forge());
		var other = new Credential { Name = name };

		var error = await Assert.ThrowsAsync<ValidationException>(() => service.CreateAsync(other));

		Assert.Contains(message, error.Message);
	}

	[Fact]
	public async Task Run_GetsItsProjectsCredentials_OrExactlyTheOnesItNames()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var (shop, blog) = (AddProject(dbContext, "Shop"), AddProject(dbContext, "Blog"));
		await dbContext.SaveChangesAsync();
		var service = CreateService(dbContext);
		var forge = Forge();
		forge.ProjectIds = [shop.Id, Guid.NewGuid()];
		forge = await service.CreateAsync(forge);
		var dns = await service.CreateAsync(new Credential { Name = "DNS", ApiToken = "dns-token" });
		var off = await service.CreateAsync(new Credential { Name = "Old panel", Password = "x", IsEnabled = false, ProjectIds = [shop.Id] });

		// A project that doesn't exist isn't linked.
		Assert.Equal([shop.Id], forge.ProjectIds);
		Assert.Equal([shop.Id], off.ProjectIds);

		var projectDefaults = await service.GetForRunAsync(new Job { Id = Guid.NewGuid(), ProjectId = shop.Id });
		var named = await service.GetForRunAsync(new Job { Id = Guid.NewGuid(), ProjectId = shop.Id, CredentialIds = [dns.Id, off.Id] });
		var none = await service.GetForRunAsync(new Job { Id = Guid.NewGuid(), ProjectId = shop.Id, CredentialIds = [] });
		var otherProject = await service.GetForRunAsync(new Job { Id = Guid.NewGuid(), ProjectId = blog.Id });

		var given = Assert.Single(projectDefaults);
		Assert.Equal(("Laravel Forge", "me@example.com", "hunter2", TotpKey, "forge-token"), (given.Name, given.Username, given.Password, given.TotpSecret, given.ApiToken));
		// A switched-off credential goes to no job, even one that names it.
		Assert.Equal("DNS", Assert.Single(named).Name);
		Assert.Empty(none);
		Assert.Empty(otherProject);
	}

	[Fact]
	public async Task Run_RecordsWhichJobLastUsedACredential()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var service = CreateService(dbContext);
		var forge = await service.CreateAsync(Forge());
		var jobId = Guid.NewGuid();

		await service.GetForRunAsync(new Job { Id = jobId, CredentialIds = [forge.Id, Guid.NewGuid()] });

		var listed = Assert.Single(await service.GetAllAsync());
		Assert.Equal(jobId, listed.LastUsedJobId);
		Assert.NotNull(listed.LastUsedAt);
	}

	[Fact]
	public async Task Unlinking_AndDeleting_DropTheProjectLinks()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var shop = AddProject(dbContext, "Shop");
		await dbContext.SaveChangesAsync();
		var service = CreateService(dbContext);
		var forge = Forge();
		forge.ProjectIds = [shop.Id];
		forge = await service.CreateAsync(forge);
		Assert.Single(dbContext.CredentialProjects);

		forge.ProjectIds = [];
		await service.UpdateAsync(forge);
		Assert.Empty(dbContext.CredentialProjects);

		forge.ProjectIds = [shop.Id];
		await service.UpdateAsync(forge);
		await service.DeleteAsync(forge.Id);
		Assert.Empty(dbContext.Credentials);
		Assert.Empty(dbContext.CredentialProjects);
	}

	[Fact]
	public async Task JobCredentialIds_KeepNullApartFromAnEmptyPick()
	{
		var projectId = Guid.NewGuid();
		var (defaults, none, picked) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
		var pick = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
		await using (var dbContext = new VibeSwarmDbContext(_dbOptions))
		{
			dbContext.Projects.Add(new Project { Id = projectId, Name = "Shop", WorkingPath = "/tmp/shop" });
			dbContext.Providers.Add(new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude });
			await dbContext.SaveChangesAsync();
			var providerId = await dbContext.Providers.Select(provider => provider.Id).SingleAsync();
			dbContext.Jobs.AddRange(
				new Job { Id = defaults, ProjectId = projectId, ProviderId = providerId, GoalPrompt = "a" },
				new Job { Id = none, ProjectId = projectId, ProviderId = providerId, GoalPrompt = "b", CredentialIds = [] },
				new Job { Id = picked, ProjectId = projectId, ProviderId = providerId, GoalPrompt = "c", CredentialIds = pick });
			await dbContext.SaveChangesAsync();
		}

		await using var reader = new VibeSwarmDbContext(_dbOptions);
		var jobs = await reader.Jobs.AsNoTracking().ToDictionaryAsync(job => job.Id);
		Assert.Null(jobs[defaults].CredentialIds);
		Assert.Equal([], jobs[none].CredentialIds!);
		Assert.Equal(pick, jobs[picked].CredentialIds!);

		// Changing the list in place is seen as a change.
		var tracked = await reader.Jobs.SingleAsync(job => job.Id == picked);
		tracked.CredentialIds!.RemoveAt(0);
		await reader.SaveChangesAsync();
		Assert.Equal(pick.Skip(1), (await new VibeSwarmDbContext(_dbOptions).Jobs.AsNoTracking().SingleAsync(job => job.Id == picked)).CredentialIds!);
	}

	[Fact]
	public void Variables_NameEveryPart_AndCarryTheCodeCommand_NeverTheKey()
	{
		var credential = RunCredential();

		var variables = CredentialVariables.Build([credential])!;

		Assert.Equal(
			["CRED_LARAVEL_FORGE_URL", "CRED_LARAVEL_FORGE_USERNAME", "CRED_LARAVEL_FORGE_PASSWORD", "CRED_LARAVEL_FORGE_TOKEN", "CRED_LARAVEL_FORGE_TOTP"],
			CredentialVariables.GetVariables(credential).Select(variable => variable.Key));
		Assert.Equal("hunter2", variables["CRED_LARAVEL_FORGE_PASSWORD"]);
		Assert.Equal("/tmp/vibeswarm/helpers/x/totp-y", variables["CRED_LARAVEL_FORGE_TOTP"]);
		Assert.DoesNotContain(variables.Values, value => value.Contains(TotpKey));
		Assert.Null(CredentialVariables.Build([]));
	}

	[Fact]
	public void Prompt_NamesTheCredentials_NeverTheirPasswordsOrTokens()
	{
		var credential = RunCredential();
		credential.BrowserSecretNames = ["CRED_LARAVEL_FORGE_PASSWORD"];
		credential.Notes = "Hosts the shop. Redeploy only when asked.";
		var job = new Job
		{
			GoalPrompt = "Check why the shop's last deploy failed.",
			Project = new Project { Name = "Shop" },
			RunCredentials = [credential]
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		Assert.Contains("<credentials>", prompt);
		Assert.Contains("  - Laravel Forge | URL: https://forge.laravel.com | Username: me@example.com | Env: CRED_LARAVEL_FORGE_URL, CRED_LARAVEL_FORGE_USERNAME, CRED_LARAVEL_FORGE_PASSWORD, CRED_LARAVEL_FORGE_TOKEN, CRED_LARAVEL_FORGE_TOTP | Browser: CRED_LARAVEL_FORGE_PASSWORD | Notes: Hosts the shop. Redeploy only when asked.", prompt);
		Assert.Contains("type an entry's Browser secret by name as the text (e.g. CRED_LARAVEL_FORGE_PASSWORD)", prompt);
		Assert.Contains("prints that login's current 2FA code: \"$CRED_LARAVEL_FORGE_TOTP\"", prompt);
		Assert.Contains("act there only as far as the task asks", prompt);
		Assert.DoesNotContain("hunter2", prompt);
		Assert.DoesNotContain("forge-token", prompt);
		Assert.DoesNotContain(TotpKey, prompt);
	}

	[Fact]
	public void Prompt_ExplainsTwoFactorCodesOnce_AndSaysNothingWithoutCredentials()
	{
		var admin = new ProjectEnvironment { Name = "Admin", Url = "https://shop.example.com/admin", Type = EnvironmentType.Web, IsEnabled = true, TotpCommand = "/tmp/totp-admin" };
		var job = new Job
		{
			GoalPrompt = "Check the admin dashboard.",
			Project = new Project { Name = "Shop", Environments = [admin] },
			RunCredentials = [RunCredential()]
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		Assert.Single(System.Text.RegularExpressions.Regex.Matches(prompt, "prints that login's current 2FA code"));
		Assert.Contains("CRED_LARAVEL_FORGE_TOTP", prompt);
		// No browser secrets were written, so the agent isn't told to type any.
		Assert.DoesNotContain("Browser secret", prompt);

		job.RunCredentials = [];
		Assert.DoesNotContain("<credentials>", PromptBuilder.BuildStructuredPrompt(job, true));
	}

	[Theory]
	[InlineData("plain", "NAME='plain'")]
	[InlineData("it's $HOME #1", "NAME=`it's $HOME #1`")]
	[InlineData("it's`tick", "NAME=\"it's`tick\"")]
	[InlineData("ends\\", "NAME='ends\\'")]
	[InlineData(" spaced ", "NAME=' spaced '")]
	[InlineData("'`\"", null)]
	[InlineData("it's`a\\nb", null)]
	[InlineData("two\nlines", null)]
	public void BrowserSecrets_QuoteSoTheValueReadsBackExactly_OrLeaveItOut(string value, string? expected)
	{
		// Round-tripped through Playwright's own dotenv parser while building this; see JobBrowserSecrets.
		Assert.Equal(expected, JobBrowserSecrets.FormatLine("NAME", value));
	}

	[Fact]
	public void BrowserSecrets_WriteThePasswordAndToken_ReadableOnlyByTheirOwner_AndGoWithTheRun()
	{
		var jobId = Guid.NewGuid();
		var credential = RunCredential();
		var unquotable = new Credential { Id = Guid.NewGuid(), Name = "Odd", Password = "'`\"" };

		try
		{
			var path = JobBrowserSecrets.Write(jobId, [credential, unquotable]);

			Assert.Equal(JobBrowserSecrets.GetFilePath(jobId), path);
			Assert.Equal("CRED_LARAVEL_FORGE_PASSWORD='hunter2'\nCRED_LARAVEL_FORGE_TOKEN='forge-token'\n", File.ReadAllText(path!));
			Assert.Equal(["CRED_LARAVEL_FORGE_PASSWORD", "CRED_LARAVEL_FORGE_TOKEN"], credential.BrowserSecretNames);
			Assert.Empty(unquotable.BrowserSecretNames);
			if (!OperatingSystem.IsWindows())
			{
				Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path!));
			}

			Assert.Equal(path, JobBrowserSecrets.FindAll()[jobId]);
			JobHelperCommand.DeleteScript(jobId);
			Assert.False(File.Exists(path));
			Assert.False(JobBrowserSecrets.FindAll().ContainsKey(jobId));
			Assert.Null(JobBrowserSecrets.Write(jobId, [new Credential { Name = "Username only", Username = "me" }]));
		}
		finally
		{
			JobHelperCommand.DeleteScript(jobId);
		}
	}

	[Theory]
	[InlineData(ProviderType.Claude)]
	[InlineData(ProviderType.Copilot)]
	[InlineData(ProviderType.OpenCode)]
	public async Task Playwright_GetsTheRunsSecretsFile(ProviderType providerType)
	{
		var service = new McpConfigService();
		var workingDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-credential-mcp-{Guid.NewGuid():N}");
		Directory.CreateDirectory(workingDirectory);
		McpExecutionResources? resources = null;
		try
		{
			resources = await service.GenerateExecutionResourcesAsync(
				providerType,
				new Project { Name = "Shop", WorkingPath = workingDirectory },
				workingDirectory,
				browserExecutablePath: "/usr/bin/chromium",
				browserSecretsFilePath: "/tmp/vibeswarm/helpers/x/browser-secrets.env");

			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resources!.ConfigFilePath!));
			var command = providerType == ProviderType.OpenCode
				? document.RootElement.GetProperty("mcp").GetProperty("playwright").GetProperty("command").EnumerateArray().Select(value => value.GetString()).ToList()
				: document.RootElement.GetProperty("mcpServers").GetProperty("playwright").GetProperty("args").EnumerateArray().Select(value => value.GetString()).ToList();
			Assert.Equal(["--secrets", "/tmp/vibeswarm/helpers/x/browser-secrets.env"], command.TakeLast(2));
		}
		finally
		{
			service.CleanupExecutionResources(resources);
			Directory.Delete(workingDirectory, recursive: true);
		}
	}

	[Fact]
	public void RunVariables_AddTheCredentialsToTheEnvironments()
	{
		var environments = new Dictionary<string, string> { ["APP_URL"] = "https://shop.example.com" };

		var merged = JobProcessingService.MergeEnvironmentVariables(environments, CredentialVariables.Build([RunCredential()]))!;

		Assert.Equal("https://shop.example.com", merged["APP_URL"]);
		Assert.Equal("hunter2", merged["CRED_LARAVEL_FORGE_PASSWORD"]);
		Assert.Same(environments, JobProcessingService.MergeEnvironmentVariables(environments, null));
		Assert.Null(JobProcessingService.MergeEnvironmentVariables(null, null));
		Assert.Equal("Laravel Forge, DNS", JobProcessingService.DescribeRunCredentials([RunCredential(), new Credential { Name = "DNS" }]));
		Assert.Null(JobProcessingService.DescribeRunCredentials([]));
	}

	[Fact]
	public void Editor_KeepsSavedSecretsUnlessRetyped_AndSavesTheTickedProjects()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupModule(ModalDialog.InteropModulePath).Mode = JSRuntimeMode.Loose;
		var saved = new List<Credential>();
		context.Services.AddSingleton<ICredentialService>(new SavingCredentialService(saved));
		var (shop, blog) = (new Project { Id = Guid.NewGuid(), Name = "Shop" }, new Project { Id = Guid.NewGuid(), Name = "Blog" });
		var existing = new Credential { Id = Guid.NewGuid(), Name = "Laravel Forge", Username = "me@example.com", HasPassword = true, HasTotpSecret = true, ProjectIds = [shop.Id] };
		var closed = false;
		var cut = context.Render<CredentialModal>(parameters => parameters
			.Add(modal => modal.IsVisible, true)
			.Add(modal => modal.EditCredential, existing)
			.Add(modal => modal.Projects, [shop, blog])
			.Add(modal => modal.IsVisibleChanged, visible => closed = !visible));

		Assert.Equal("Leave blank to keep the saved password", cut.Find("#credential-password").GetAttribute("placeholder"));
		Assert.Equal("Leave blank to keep the saved key", cut.Find("#credential-totp").GetAttribute("placeholder"));
		Assert.NotNull(cut.Find("#credential-clear-totp"));
		Assert.Empty(cut.FindAll("#credential-clear-token"));
		Assert.Contains("CRED_LARAVEL_FORGE_*", cut.Markup);
		Assert.True(cut.Find($"#credential-project-{shop.Id:N}").HasAttribute("checked"));

		cut.Find("#credential-totp").Change("not a key");
		Assert.Contains("Not an authenticator key", cut.Markup);
		cut.Find("#credential-totp").Change(string.Empty);
		cut.Find($"#credential-project-{blog.Id:N}").Change(true);
		cut.Find("#credential-clear-totp").Change(true);
		cut.Find("form").Submit();

		var update = Assert.Single(saved);
		Assert.Equal(existing.Id, update.Id);
		Assert.Null(update.Password);
		Assert.True(update.ClearTotpSecret);
		Assert.Equal([shop.Id, blog.Id], update.ProjectIds);
		Assert.True(closed);
		// The listed credential isn't changed until the save comes back.
		Assert.Equal([shop.Id], existing.ProjectIds);
	}

	private static Credential Forge() => new()
	{
		Name = "Laravel Forge",
		Url = "https://forge.laravel.com",
		Username = "me@example.com",
		Password = "hunter2",
		TotpSecret = TotpKey,
		ApiToken = "forge-token"
	};

	/// <summary>A credential as a starting run holds it: decrypted, with its 2FA code command.</summary>
	private static Credential RunCredential() => new()
	{
		Id = Guid.NewGuid(),
		Name = "Laravel Forge",
		Url = "https://forge.laravel.com",
		Username = "me@example.com",
		Password = "hunter2",
		ApiToken = "forge-token",
		TotpCommand = "/tmp/vibeswarm/helpers/x/totp-y"
	};

	private static Project AddProject(VibeSwarmDbContext dbContext, string name)
	{
		var project = new Project { Id = Guid.NewGuid(), Name = name, WorkingPath = $"/tmp/{name}" };
		dbContext.Projects.Add(project);
		return project;
	}

	private CredentialService CreateService(VibeSwarmDbContext dbContext)
		=> new(dbContext, DataProtectionProvider.Create(new DirectoryInfo(_dataProtectionDirectory)), NullLogger<CredentialService>.Instance);

	public void Dispose()
	{
		_connection.Dispose();
		try
		{
			Directory.Delete(_dataProtectionDirectory, recursive: true);
		}
		catch (IOException)
		{
		}
	}

	private sealed class SavingCredentialService(List<Credential> saved) : ICredentialService
	{
		public Task<List<Credential>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(new List<Credential>());
		public Task<Credential?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<Credential?>(null);
		public Task<Credential> CreateAsync(Credential credential, CancellationToken cancellationToken = default) { saved.Add(credential); return Task.FromResult(credential); }
		public Task<Credential> UpdateAsync(Credential credential, CancellationToken cancellationToken = default) { saved.Add(credential); return Task.FromResult(credential); }
		public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => Task.CompletedTask;
	}
}

using System.Text;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Client.Components.Projects;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Controllers;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>
/// 2FA keys on environment logins: stored encrypted, never shown to a job, which instead gets a
/// command that asks VibeSwarm for the current code.
/// </summary>
public sealed class EnvironmentTotpTests : IDisposable
{
	// RFC 6238 appendix B: the ASCII seeds, and Base32 of the SHA-1 one.
	private const string Sha1Seed = "12345678901234567890";
	private const string Sha1SeedBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
	private const string Sha256Seed = "12345678901234567890123456789012";
	private const string Sha512Seed = "1234567890123456789012345678901234567890123456789012345678901234";

	private readonly SqliteConnection _connection;
	private readonly DbContextOptions<VibeSwarmDbContext> _dbOptions;
	private readonly string _dataProtectionDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-totp-tests-{Guid.NewGuid():N}");

	public EnvironmentTotpTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		_dbOptions = new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).Options;
		Directory.CreateDirectory(_dataProtectionDirectory);
		using var dbContext = new VibeSwarmDbContext(_dbOptions);
		dbContext.Database.EnsureCreated();
	}

	[Theory]
	[InlineData(59L, "SHA1", "94287082")]
	[InlineData(1111111109L, "SHA1", "07081804")]
	[InlineData(1234567890L, "SHA1", "89005924")]
	[InlineData(20000000000L, "SHA1", "65353130")]
	[InlineData(59L, "SHA256", "46119246")]
	[InlineData(1111111111L, "SHA256", "67062674")]
	[InlineData(2000000000L, "SHA256", "90698825")]
	[InlineData(59L, "SHA512", "90693936")]
	[InlineData(1111111111L, "SHA512", "99943326")]
	[InlineData(20000000000L, "SHA512", "47863826")]
	public void Generate_MatchesTheRfc6238Vectors(long unixSeconds, string algorithm, string expected)
	{
		var seed = algorithm switch { "SHA256" => Sha256Seed, "SHA512" => Sha512Seed, _ => Sha1Seed };
		var key = new TotpKey(Encoding.ASCII.GetBytes(seed), Digits: 8, Algorithm: algorithm);

		Assert.Equal(expected, TotpCode.Generate(key, DateTimeOffset.FromUnixTimeSeconds(unixSeconds)));
	}

	[Theory]
	[InlineData(Sha1SeedBase32)]
	[InlineData("gezd gnbv gy3t qojq gezd gnbv gy3t qojq")]
	[InlineData("GEZD-GNBV-GY3T-QOJQ-GEZD-GNBV-GY3T-QOJQ")]
	[InlineData("  " + Sha1SeedBase32 + "====  ")]
	public void Parse_ReadsASetupKeyAsAppsShowIt(string input)
	{
		Assert.True(TotpCode.TryParse(input, out var key));

		Assert.Equal(Encoding.ASCII.GetBytes(Sha1Seed), key.Secret);
		Assert.Equal((6, 30, "SHA1"), (key.Digits, key.PeriodSeconds, key.Algorithm));
		// Six digits: the RFC's 8-digit 94287082, cut to its last six.
		Assert.Equal("287082", TotpCode.Generate(key, DateTimeOffset.FromUnixTimeSeconds(59)));
	}

	[Fact]
	public void Parse_ReadsAnOtpauthLink_WithItsSettings()
	{
		Assert.True(TotpCode.TryParse($"otpauth://totp/Shop:admin%40shop.example.com?secret={Sha1SeedBase32}&issuer=Shop&algorithm=sha256&digits=8&period=60", out var key));

		Assert.Equal(Encoding.ASCII.GetBytes(Sha1Seed), key.Secret);
		Assert.Equal((8, 60, "SHA256"), (key.Digits, key.PeriodSeconds, key.Algorithm));
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("not a key!")]
	[InlineData("GEZDGNBV")] // too short for an authenticator key
	[InlineData("GEZDGNBVGY3TQOJ1GEZDGNBVGY3TQOJQ")] // 1 isn't Base32
	[InlineData("otpauth://hotp/Shop?secret=" + Sha1SeedBase32 + "&counter=1")]
	[InlineData("otpauth://totp/Shop?issuer=Shop")]
	[InlineData("otpauth://totp/Shop?secret=" + Sha1SeedBase32 + "&digits=4")]
	[InlineData("otpauth://totp/Shop?secret=" + Sha1SeedBase32 + "&algorithm=MD5")]
	public void Parse_RefusesWhatIsNoAuthenticatorKey(string input)
	{
		Assert.False(TotpCode.TryParse(input, out _));
	}

	[Theory]
	[InlineData(5, 0)]
	[InlineData(20, 0)]
	[InlineData(21, 9)]
	[InlineData(29, 1)]
	public void FreshCode_WaitsForTheNextStep_WhenTheCurrentOneIsNearlyUp(int secondsIntoStep, int expectedWait)
	{
		var key = new TotpKey(Encoding.ASCII.GetBytes(Sha1Seed));

		Assert.Equal(TimeSpan.FromSeconds(expectedWait), TotpCode.GetWaitForFreshCode(key, DateTimeOffset.FromUnixTimeSeconds(30 * 1000 + secondsIntoStep)));
	}

	[Fact]
	public async Task Save_EncryptsTheKey_KeepsItWhenBlank_AndClearsItOnRequest()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Shop",
			WorkingPath = "/tmp/shop",
			Environments = [Admin(totpSecret: Sha1SeedBase32)]
		});

		var stored = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		Assert.False(string.IsNullOrEmpty(stored.TotpSecretCiphertext));
		Assert.DoesNotContain(Sha1SeedBase32, stored.TotpSecretCiphertext);
		var environment = Assert.Single(created.Environments);
		Assert.True(environment.HasTotpSecret);
		Assert.Null(environment.TotpSecret);

		var loaded = (await service.GetByIdAsync(created.Id))!;
		var forEditing = Assert.Single(loaded.Environments);
		Assert.True(forEditing.HasTotpSecret);
		Assert.Null(forEditing.TotpSecret);

		forEditing.TotpSecret = null;
		forEditing.ClearTotpSecret = false;
		await service.UpdateAsync(loaded);
		Assert.Equal(stored.TotpSecretCiphertext, (await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync()).TotpSecretCiphertext);

		var credentials = CreateCredentialService();
		var forRun = await dbContext.Projects.AsNoTracking().Include(project => project.Environments).SingleAsync();
		credentials.PopulateForExecution(forRun);
		Assert.Equal(Sha1SeedBase32, Assert.Single(forRun.Environments).TotpSecret);

		forEditing.ClearTotpSecret = true;
		var cleared = await service.UpdateAsync(loaded);
		Assert.Null((await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync()).TotpSecretCiphertext);
		Assert.False(Assert.Single(cleared.Environments).HasTotpSecret);
	}

	[Fact]
	public async Task Save_RefusesAKeyThatIsNoAuthenticatorKey()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var service = CreateProjectService(dbContext);

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(new Project
		{
			Name = "Shop",
			WorkingPath = "/tmp/shop",
			Environments = [Admin(totpSecret: "my password")]
		}));

		Assert.Contains("2FA key", error.Message);
		Assert.False(await dbContext.ProjectEnvironments.AnyAsync());
	}

	[Fact]
	public void Storage_DropsTheKey_FromAKindWithoutALogin()
	{
		var environment = Admin(totpSecret: Sha1SeedBase32);
		environment.Type = EnvironmentType.Release;
		environment.TotpSecretCiphertext = "saved";

		CreateCredentialService().PrepareForStorage(new Project { Environments = [environment] });

		Assert.Null(environment.TotpSecretCiphertext);
		Assert.False(environment.HasTotpSecret);
	}

	[Fact]
	public void Job_GetsTheCodeCommand_NeverTheKey()
	{
		var admin = Admin(totpSecret: Sha1SeedBase32);
		admin.Username = "admin@shop.example.com";
		admin.Password = "hunter2";
		admin.TotpCommand = "/tmp/vibeswarm/helpers/x/totp-y";
		var job = new Job { GoalPrompt = "Check the admin dashboard.", Project = new Project { Name = "Shop", Environments = [admin] } };

		var variables = ProjectEnvironmentVariables.Build(job.Project)!;
		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		Assert.Equal("/tmp/vibeswarm/helpers/x/totp-y", variables["APP_ADMIN_TOTP"]);
		Assert.DoesNotContain(variables.Values, value => value.Contains(Sha1SeedBase32));
		Assert.Contains("| Env: APP_ADMIN_URL, APP_ADMIN_USERNAME, APP_ADMIN_PASSWORD, APP_ADMIN_TOTP", prompt);
		Assert.Contains("prints that login's current 2FA code: \"$APP_ADMIN_TOTP\"", prompt);
		Assert.DoesNotContain(Sha1SeedBase32, prompt);
	}

	[Fact]
	public void Job_WithoutACodeCommand_HearsNothingOf2Fa()
	{
		// A key the run couldn't make a command for (no loopback address, no curl) stays unmentioned.
		var job = new Job { GoalPrompt = "Check the admin dashboard.", Project = new Project { Name = "Shop", Environments = [Admin(totpSecret: Sha1SeedBase32)] } };

		Assert.False(ProjectEnvironmentVariables.Build(job.Project)!.ContainsKey("APP_ADMIN_TOTP"));
		Assert.DoesNotContain("_TOTP", PromptBuilder.BuildStructuredPrompt(job, true));
	}

	[Fact]
	public async Task Endpoint_GivesTheCurrentCode_OnlyWithTheRunsToken()
	{
		var jobId = Guid.NewGuid();
		var environmentId = Guid.NewGuid();
		var key = new TotpKey(Encoding.ASCII.GetBytes(Sha1Seed));
		var sessions = new JobTotpSessions();
		sessions.Register(new JobTotpSession { JobId = jobId, Token = "run-token", Keys = new Dictionary<Guid, TotpKey> { [environmentId] = key } });
		// 5 seconds into a step: the current code has long enough left to be handed out at once.
		var now = DateTimeOffset.FromUnixTimeSeconds(30 * 56789 + 5);

		var reply = await GetCodeAsync(sessions, now, jobId, environmentId, "run-token");
		Assert.Equal(StatusCodes.Status200OK, reply.StatusCode);
		Assert.Equal(TotpCode.Generate(key, now), reply.Content);
		Assert.Matches("^[0-9]{6}$", reply.Content);

		Assert.Equal(StatusCodes.Status401Unauthorized, (await GetCodeAsync(sessions, now, jobId, environmentId, "guess")).StatusCode);
		Assert.Equal(StatusCodes.Status404NotFound, (await GetCodeAsync(sessions, now, jobId, Guid.NewGuid(), "run-token")).StatusCode);

		sessions.Remove(jobId);
		Assert.Equal(StatusCodes.Status401Unauthorized, (await GetCodeAsync(sessions, now, jobId, environmentId, "run-token")).StatusCode);
	}

	[Fact]
	public void WrittenCommand_IsValidShell_ReadableOnlyByItsOwner_AndGoesWithTheRun()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		var jobId = Guid.NewGuid();
		var environmentId = Guid.NewGuid();
		var path = JobTotpCommand.WriteScript(jobId, environmentId, "http://127.0.0.1:5000", "run-token");
		try
		{
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));
			using var check = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sh", ["-n", path]) { RedirectStandardError = true })!;
			var errors = check.StandardError.ReadToEnd();
			check.WaitForExit();
			Assert.True(check.ExitCode == 0, errors);
			var script = File.ReadAllText(path);
			Assert.Contains($"'http://127.0.0.1:5000/api/jobs/{jobId}/environments/{environmentId}/totp'", script);
			Assert.Contains("X-VibeSwarm-Token: run-token", script);
		}
		finally
		{
			JobHelperCommand.DeleteScript(jobId);
		}

		Assert.False(File.Exists(path));
	}

	[Fact]
	public void Editor_TakesAKey_SaysWhenItIsNone_AndOffersToClearASavedOne()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var environment = Admin(totpSecret: null);
		environment.HasTotpSecret = true;

		var cut = RenderEditor(context, environment);
		cut.Find("button[aria-expanded]").Click();

		var input = cut.Find($"#env-totp-{environment.Id}");
		Assert.Equal("password", input.GetAttribute("type"));
		Assert.Equal("Leave blank to keep the saved key", input.GetAttribute("placeholder"));
		Assert.Contains("Jobs get the current code, never the key.", cut.Markup);

		cut.Find($"#env-clear-totp-{environment.Id}").Change(true);
		Assert.True(environment.ClearTotpSecret);

		cut.Find($"#env-totp-{environment.Id}").Change("my password");
		Assert.Contains("Not an authenticator key.", cut.Markup);

		cut.Find($"#env-totp-{environment.Id}").Change(Sha1SeedBase32);
		Assert.DoesNotContain("Not an authenticator key.", cut.Markup);
		Assert.Equal(Sha1SeedBase32, environment.TotpSecret);
	}

	private static async Task<ContentResult> GetCodeAsync(JobTotpSessions sessions, DateTimeOffset now, Guid jobId, Guid environmentId, string token)
	{
		var controller = new JobTotpController(sessions, new FixedTimeProvider(now))
		{
			ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
		};
		controller.Request.Headers[JobHelperCommand.TokenHeader] = token;
		return Assert.IsType<ContentResult>(await controller.Get(jobId, environmentId, CancellationToken.None));
	}

	private static ProjectEnvironment Admin(string? totpSecret) => new()
	{
		Id = Guid.NewGuid(),
		Name = "Admin",
		Type = EnvironmentType.Web,
		Stage = EnvironmentStage.Production,
		Url = "https://admin.shop.example.com",
		IsEnabled = true,
		IsPrimary = true,
		TotpSecret = totpSecret
	};

	private static IRenderedComponent<EditForm> RenderEditor(BunitContext context, ProjectEnvironment environment)
	{
		var project = new Project { Name = "Shop", Environments = [environment] };
		return context.Render<EditForm>(parameters => parameters
			.Add(form => form.Model, project)
			.Add<ProjectEnvironmentsEditor, EditContext>(form => form.ChildContent, _ => editor => editor.Add(e => e.Project, project)));
	}

	private ProjectEnvironmentCredentialService CreateCredentialService()
		=> new(DataProtectionProvider.Create(new DirectoryInfo(_dataProtectionDirectory)));

	private ProjectService CreateProjectService(VibeSwarmDbContext dbContext)
		=> new(dbContext, CreateCredentialService(), new NoOpVersionControlService());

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

	private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;
	}

	private sealed class NoOpVersionControlService : FakeVersionControlServiceBase
	{
		public override Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> IsGitRepositoryAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<string?> GetCurrentCommitHashAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetRemoteUrlAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
	}
}

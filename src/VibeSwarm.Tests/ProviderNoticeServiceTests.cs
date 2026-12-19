using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class ProviderNoticeServiceTests : IDisposable
{
	private readonly SqliteConnection _connection;
	private readonly DbContextOptions<VibeSwarmDbContext> _dbOptions;
	private readonly string _scratch = Path.Combine(Path.GetTempPath(), $"vs-notices-{Guid.NewGuid():N}");

	public ProviderNoticeServiceTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		_dbOptions = new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).Options;

		using var dbContext = new VibeSwarmDbContext(_dbOptions);
		dbContext.Database.EnsureCreated();
		Directory.CreateDirectory(_scratch);
		ProviderNoticeService.ResetClaudeSyncState();
	}

	[Fact]
	public async Task RecordAsync_SameNoticeTwice_KeepsOneRowAndCountsIt()
	{
		var firstJob = Guid.NewGuid();
		var secondJob = Guid.NewGuid();
		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			var added = await CreateService(db).RecordAsync(ProviderType.Claude, [Deprecation("Advisor is deprecated and turns off on 2027-01-05.")], "2.1.353", firstJob);
			Assert.Equal(1, added);
		}

		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			var added = await CreateService(db).RecordAsync(ProviderType.Claude, [Deprecation("Advisor is deprecated and turns off on 2027-01-12.")], "2.1.354", secondJob);
			Assert.Equal(0, added);
		}

		await using var check = new VibeSwarmDbContext(_dbOptions);
		var notice = Assert.Single(await check.ProviderNotices.ToListAsync());
		Assert.Equal(2, notice.SeenCount);
		Assert.Equal("2.1.354", notice.CliVersion);
		Assert.Equal(secondJob, notice.LastJobId);
		Assert.Equal("Advisor is deprecated and turns off on 2027-01-05.", notice.Message);
	}

	[Fact]
	public async Task RecordAsync_SameTextFromAnotherCli_IsItsOwnNotice()
	{
		await using var db = new VibeSwarmDbContext(_dbOptions);
		var service = CreateService(db);

		await service.RecordAsync(ProviderType.Claude, [Deprecation("--foo is deprecated")], null, null);
		await service.RecordAsync(ProviderType.Copilot, [Deprecation("--foo is deprecated")], null, null);

		Assert.Equal(2, await db.ProviderNotices.CountAsync());
	}

	[Fact]
	public async Task DismissAsync_HidesTheNotice_AndItStaysHiddenWhenSeenAgain()
	{
		Guid id;
		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			var service = CreateService(db);
			await service.RecordAsync(ProviderType.Claude, [new HarnessNotice(ProviderNoticeKind.RejectedOption, "error: unknown option '--advisor'", "stderr")], "2.1.360", Guid.NewGuid());
			id = Assert.Single(await service.GetActiveAsync()).Id;

			await service.DismissAsync(id);
			Assert.Empty(await service.GetActiveAsync());
		}

		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			var service = CreateService(db);
			await service.RecordAsync(ProviderType.Claude, [new HarnessNotice(ProviderNoticeKind.RejectedOption, "error: unknown option '--advisor'", "stderr")], "2.1.361", Guid.NewGuid());
			Assert.Empty(await service.GetActiveAsync());
		}
	}

	[Fact]
	public async Task GetActiveAsync_FilesClaudesShownRetirementNotices_OnceWithoutCountingRereads()
	{
		var configPath = Path.Combine(_scratch, ".claude.json");
		await File.WriteAllTextAsync(configPath, """{"seenNotifications":{"rc-active-badge":4,"advisor-deprecated-2027-01-05-unattended":1}}""");

		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			var notice = Assert.Single(await CreateService(db, configPath).GetActiveAsync());
			Assert.Equal(ProviderType.Claude, notice.ProviderType);
			Assert.Equal("Claude Code notice: advisor deprecated (2027-01-05)", notice.Message);
			Assert.Null(notice.LastJobId);
		}

		// The CLI rewrites the file all the time; reading it again must not count the notice again.
		await File.WriteAllTextAsync(configPath, """{"numStartups":2,"seenNotifications":{"rc-active-badge":5,"advisor-deprecated-2027-01-05-unattended":1}}""");
		await using (var db = new VibeSwarmDbContext(_dbOptions))
		{
			var notice = Assert.Single(await CreateService(db, configPath).GetActiveAsync());
			Assert.Equal(1, notice.SeenCount);
		}
	}

	[Fact]
	public async Task GetActiveAsync_NoClaudeConfig_ListsJobNoticesOnly()
	{
		await using var db = new VibeSwarmDbContext(_dbOptions);
		var service = CreateService(db, Path.Combine(_scratch, "missing.json"));
		await service.RecordAsync(ProviderType.OpenCode, [Deprecation("--variant is no longer supported")], "2.5.1", null);

		var notice = Assert.Single(await service.GetActiveAsync());
		Assert.Equal(ProviderType.OpenCode, notice.ProviderType);
	}

	public void Dispose()
	{
		ProviderNoticeService.ResetClaudeSyncState();
		_connection.Dispose();
		try
		{
			Directory.Delete(_scratch, recursive: true);
		}
		catch (IOException)
		{
		}
	}

	private ProviderNoticeService CreateService(VibeSwarmDbContext db, string? claudeConfigPath = null)
		=> new(db, NullLogger<ProviderNoticeService>.Instance, () => claudeConfigPath ?? Path.Combine(_scratch, "none.json"));

	private static HarnessNotice Deprecation(string message) => new(ProviderNoticeKind.Deprecation, message, "stderr");
}

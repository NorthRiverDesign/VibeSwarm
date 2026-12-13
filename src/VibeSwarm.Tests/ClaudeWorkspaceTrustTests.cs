using System.Text.Json.Nodes;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Providers.Claude;

namespace VibeSwarm.Tests;

/// <summary>
/// Claude Code 2.1.346 in -p mode ignores committed .claude settings in a folder nobody trusted
/// ("set projects[&lt;path&gt;].hasTrustDialogAccepted: true in ~/.claude.json"). Every test works
/// on a config file in a temp folder; none may touch the real ~/.claude.json.
/// </summary>
public sealed class ClaudeWorkspaceTrustTests : IDisposable
{
	private readonly string _root = Directory.CreateTempSubdirectory("vs-claude-trust-").FullName;

	public void Dispose()
	{
		try
		{
			Directory.Delete(_root, recursive: true);
		}
		catch (IOException)
		{
		}
	}

	[Fact]
	public void EnsureTrusted_AddsTheRecordAndKeepsEverythingElse()
	{
		var repo = CreateRepository("repo");
		var config = WriteConfig("""
			{
			  "numStartups": 1797127553096,
			  "oauthAccount": { "emailAddress": "someone@example.com", "displayName": "Zoë <dev>" },
			  "projects": {
			    "/elsewhere": { "hasTrustDialogAccepted": true, "allowedTools": [] }
			  }
			}
			""");

		var result = ClaudeWorkspaceTrust.EnsureTrusted(config, repo);

		Assert.Equal(ClaudeWorkspaceTrust.Outcome.Trusted, result.Outcome);
		Assert.Equal(repo, result.TrustKey);
		var text = File.ReadAllText(config);
		var root = JsonNode.Parse(text)!.AsObject();
		Assert.True(root["projects"]![repo]![ClaudeWorkspaceTrust.TrustPropertyName]!.GetValue<bool>());
		Assert.True(root["projects"]!["/elsewhere"]![ClaudeWorkspaceTrust.TrustPropertyName]!.GetValue<bool>());
		Assert.Equal(1797127553096, root["numStartups"]!.GetValue<long>());
		// Written as Claude writes it: no \u escapes for text JSON doesn't require escaping.
		Assert.Contains("\"Zoë <dev>\"", text);
		Assert.False(Directory.Exists(config + ".lock"));
		Assert.Single(Directory.GetFiles(_root, ".claude.json*"));
	}

	[Fact]
	public void EnsureTrusted_TurnsAnUntrustedEntryOnAndKeepsItsFields()
	{
		var repo = CreateRepository("repo");
		var config = WriteConfig($$"""
			{ "projects": { "{{repo}}": { "hasTrustDialogAccepted": false, "localSettingsFromGit": true, "allowedTools": ["Bash"] } } }
			""");

		var result = ClaudeWorkspaceTrust.EnsureTrusted(config, repo);

		Assert.Equal(ClaudeWorkspaceTrust.Outcome.Trusted, result.Outcome);
		var project = JsonNode.Parse(File.ReadAllText(config))!["projects"]![repo]!;
		Assert.True(project["hasTrustDialogAccepted"]!.GetValue<bool>());
		Assert.True(project["localSettingsFromGit"]!.GetValue<bool>());
		Assert.Equal("Bash", project["allowedTools"]![0]!.GetValue<string>());
	}

	[Fact]
	public void EnsureTrusted_LeavesTheFileAloneWhenAlreadyTrusted()
	{
		var repo = CreateRepository("repo");
		var original = "{\"projects\":{\"" + repo + "\":{\"hasTrustDialogAccepted\":true}}}";
		var config = WriteConfig(original);
		var writtenAt = File.GetLastWriteTimeUtc(config);

		var result = ClaudeWorkspaceTrust.EnsureTrusted(config, repo);

		Assert.Equal(ClaudeWorkspaceTrust.Outcome.AlreadyTrusted, result.Outcome);
		Assert.Equal(original, File.ReadAllText(config));
		Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(config));
	}

	[Fact]
	public void EnsureTrusted_NeverCreatesAConfigFile()
	{
		var repo = CreateRepository("repo");
		var config = Path.Combine(_root, ClaudeWorkspaceTrust.ConfigFileName);

		var result = ClaudeWorkspaceTrust.EnsureTrusted(config, repo);

		Assert.Equal(ClaudeWorkspaceTrust.Outcome.Skipped, result.Outcome);
		Assert.False(File.Exists(config));
	}

	[Theory]
	[InlineData("{ not json")]
	[InlineData("[]")]
	[InlineData("""{ "projects": [] }""")]
	public void EnsureTrusted_LeavesAFileItCannotReadUntouched(string content)
	{
		var repo = CreateRepository("repo");
		var config = WriteConfig(content);

		var result = ClaudeWorkspaceTrust.EnsureTrusted(config, repo);

		Assert.Equal(ClaudeWorkspaceTrust.Outcome.Failed, result.Outcome);
		Assert.Equal(content, File.ReadAllText(config));
	}

	[Fact]
	public void EnsureTrusted_WaitsOnClaudesLockAndNeverTakesItOver()
	{
		var repo = CreateRepository("repo");
		var original = """{"projects":{}}""";
		var config = WriteConfig(original);
		var lockPath = config + ".lock";
		Directory.CreateDirectory(lockPath);

		var result = ClaudeWorkspaceTrust.EnsureTrusted(config, repo, TimeSpan.FromMilliseconds(250));

		Assert.Equal(ClaudeWorkspaceTrust.Outcome.LockBusy, result.Outcome);
		Assert.Equal(original, File.ReadAllText(config));
		Assert.True(Directory.Exists(lockPath));
	}

	[Fact]
	public void EnsureTrusted_KeepsTheConfigFilePrivate()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		var repo = CreateRepository("repo");
		var config = WriteConfig("{}");
		File.SetUnixFileMode(config, UnixFileMode.UserRead | UnixFileMode.UserWrite);

		ClaudeWorkspaceTrust.EnsureTrusted(config, repo);

		Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(config));
	}

	[Fact]
	public void ResolveTrustKey_UsesTheRepositoryRootForASubdirectory()
	{
		var repo = CreateRepository("repo");
		var subdirectory = Directory.CreateDirectory(Path.Combine(repo, "src", "app")).FullName;

		Assert.Equal(repo, ClaudeWorkspaceTrust.ResolveTrustKey(subdirectory));
		Assert.Equal(repo, ClaudeWorkspaceTrust.ResolveTrustKey(repo + Path.DirectorySeparatorChar));
	}

	[Fact]
	public void ResolveTrustKey_UsesTheMainCheckoutForALinkedWorktree()
	{
		var repo = CreateRepository("repo");
		// The layout `git worktree add ../member` leaves behind.
		var adminDirectory = Directory.CreateDirectory(Path.Combine(repo, ".git", "worktrees", "member")).FullName;
		File.WriteAllText(Path.Combine(adminDirectory, "commondir"), "../..\n");
		var worktree = Directory.CreateDirectory(Path.Combine(_root, "member")).FullName;
		File.WriteAllText(Path.Combine(worktree, ".git"), $"gitdir: {adminDirectory}\n");

		Assert.Equal(repo, ClaudeWorkspaceTrust.ResolveTrustKey(worktree));
	}

	[Fact]
	public void ResolveTrustKey_TreatsASubmoduleAsItsOwnRoot()
	{
		var superproject = CreateRepository("super");
		var moduleGitDirectory = Directory.CreateDirectory(Path.Combine(superproject, ".git", "modules", "lib")).FullName;
		var submodule = Directory.CreateDirectory(Path.Combine(superproject, "lib")).FullName;
		File.WriteAllText(Path.Combine(submodule, ".git"), "gitdir: ../.git/modules/lib\n");

		Assert.True(Directory.Exists(moduleGitDirectory));
		Assert.Equal(submodule, ClaudeWorkspaceTrust.ResolveTrustKey(submodule));
	}

	[Fact]
	public void ResolveTrustKey_ResolvesSymbolicLinks()
	{
		var repo = CreateRepository("repo");
		var link = Path.Combine(_root, "link");
		Directory.CreateSymbolicLink(link, repo);

		Assert.Equal(repo, ClaudeWorkspaceTrust.ResolveTrustKey(link));
	}

	[Fact]
	public void ResolveTrustKey_UsesTheFolderItselfOutsideGit()
	{
		var folder = Directory.CreateDirectory(Path.Combine(_root, "plain")).FullName;

		// _root sits in the temp folder, which is not inside a repository.
		Assert.Equal(folder, ClaudeWorkspaceTrust.ResolveTrustKey(folder));
	}

	[Fact]
	public void ResolveConfigFilePath_PrefersTheChildsClaudeConfigDir()
	{
		var fromConfigDirectory = ClaudeWorkspaceTrust.ResolveConfigFilePath(new Dictionary<string, string>
		{
			["CLAUDE_CONFIG_DIR"] = "/srv/claude",
			["HOME"] = "/home/someone",
		});
		var fromHome = ClaudeWorkspaceTrust.ResolveConfigFilePath(new Dictionary<string, string>
		{
			["CLAUDE_CONFIG_DIR"] = "",
			["HOME"] = "/home/someone",
		});

		Assert.Equal(Path.Combine("/srv/claude", ".claude.json"), fromConfigDirectory);
		Assert.Equal(Path.Combine("/home/someone", ".claude.json"), fromHome);
	}

	[Fact]
	public void ClaudeProvider_TrustsTheCheckoutInTheConfigItsProcessReads()
	{
		var repo = CreateRepository("repo");
		var config = WriteConfig("{}");
		var provider = CreateProvider();
		provider.ApplyOptions(new ExecutionOptions
		{
			EnvironmentVariables = new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = _root },
		});

		var result = provider.EnsureWorkspaceTrust(repo);

		Assert.Equal(ClaudeWorkspaceTrust.Outcome.Trusted, result?.Outcome);
		Assert.Equal(config, result?.ConfigFilePath);
		Assert.True(JsonNode.Parse(File.ReadAllText(config))!["projects"]![repo]!["hasTrustDialogAccepted"]!.GetValue<bool>());
	}

	[Fact]
	public void ClaudeProvider_LeavesTrustAloneWhenToolsNeedApproval()
	{
		var repo = CreateRepository("repo");
		var config = WriteConfig("{}");
		var provider = CreateProvider();
		provider.ApplyOptions(new ExecutionOptions
		{
			EnvironmentVariables = new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = _root },
			PermissionMode = "default",
		});

		Assert.Null(provider.EnsureWorkspaceTrust(repo));
		Assert.Equal("{}", File.ReadAllText(config));
	}

	private string CreateRepository(string name)
	{
		var repo = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
		Directory.CreateDirectory(Path.Combine(repo, ".git"));
		return repo;
	}

	private string WriteConfig(string content)
	{
		var config = Path.Combine(_root, ClaudeWorkspaceTrust.ConfigFileName);
		File.WriteAllText(config, content);
		return config;
	}

	private static ClaudeProvider CreateProvider() => new(new Provider
	{
		Id = Guid.NewGuid(),
		Name = "Test Claude",
		Type = ProviderType.Claude,
		ConnectionMode = ProviderConnectionMode.CLI,
		ExecutablePath = "claude",
	});
}

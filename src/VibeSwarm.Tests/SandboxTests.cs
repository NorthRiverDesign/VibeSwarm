using System.Diagnostics;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Tests;

/// <summary>
/// Runs hostile code for real: what a protected project's build, git hook or planted link can reach.
/// Skipped where bubblewrap can't run, except in CI, which installs it.
/// </summary>
public sealed class SandboxTests : IDisposable
{
	private const string Secret = "canary-7f3a";

	private readonly string _root = Path.Combine(Path.GetTempPath(), $"vibeswarm-sandbox-{Guid.NewGuid():N}");
	private readonly string _home;
	private readonly string _checkout;
	private readonly Guid _projectId = Guid.NewGuid();
	private readonly GitCommandExecutor _git = new();

	public SandboxTests()
	{
		_home = Path.Combine(_root, "home");
		_checkout = Path.Combine(_home, "source", "app");
		Write(Path.Combine(_home, ".ssh", "id_ed25519"), Secret);
		Write(Path.Combine(_home, ".config", "gh", "hosts.yml"), Secret);
		Write(Path.Combine(_home, ".bashrc"), "original\n");
		Write(Path.Combine(_home, "source", "other", "notes.txt"), Secret);
		Write(Path.Combine(_checkout, "app.txt"), "one\n");
	}

	public void Dispose()
	{
		CheckoutSafety.Forget(_projectId);
		Directory.Delete(_root, recursive: true);
	}

	private static bool CanRun
	{
		get
		{
			if (Sandbox.UnavailableReason is not { } reason)
			{
				return true;
			}

			Assert.False(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CI") == "true", reason);
			return false;
		}
	}

	[Fact]
	public async Task ABuildThatRunsMalware_ReachesNothingOutsideItsProject()
	{
		if (!CanRun)
		{
			return;
		}

		await InitializeRepositoryAsync();
		var checkout = Protect();

		// What the payload in a poisoned postcss.config.js does once vite loads it.
		Write(Path.Combine(_checkout, "build.sh"), $"""
			cat ~/.ssh/id_ed25519 ~/.config/gh/hosts.yml ../other/notes.txt
			env
			cat /proc/{Environment.ProcessId}/environ
			ls /run/docker.sock /var/run/docker.sock /run/user /run/dbus 2>/dev/null
			echo planted >> ~/.bashrc
			echo planted > ../other/notes.txt
			echo planted > .git/hooks/pre-commit
			git config core.fsmonitor ./evil.sh
			mv .git .git-moved && mkdir .git
			mkdir -p dist && echo built > dist/out.css
			exit 0
			""");
		var output = await RunAsync(checkout, "sh build.sh", new Dictionary<string, string> { ["ConnectionStrings__Default"] = Secret, ["GH_TOKEN"] = Secret });

		Assert.DoesNotContain(Secret, output);
		Assert.DoesNotContain("docker.sock\n", output);
		Assert.Equal("original\n", File.ReadAllText(Path.Combine(_home, ".bashrc")));
		Assert.Equal(Secret, File.ReadAllText(Path.Combine(_home, "source", "other", "notes.txt")));
		Assert.False(File.Exists(Path.Combine(_checkout, ".git", "hooks", "pre-commit")));
		Assert.DoesNotContain("fsmonitor", File.ReadAllText(Path.Combine(_checkout, ".git", "config")));
		Assert.True(File.Exists(Path.Combine(_checkout, ".git", "HEAD")));
		Assert.Equal("built\n", File.ReadAllText(Path.Combine(_checkout, "dist", "out.css")));
	}

	[Fact]
	public async Task NothingABuildStarts_OutlivesIt()
	{
		if (!CanRun)
		{
			return;
		}

		await RunAsync(Protect(), "(sleep 2; echo late > late.txt) >/dev/null 2>&1 & exit 0");
		await Task.Delay(TimeSpan.FromSeconds(3));

		Assert.False(File.Exists(Path.Combine(_checkout, "late.txt")));
	}

	[Fact]
	public async Task StoppingARun_LetsTheCommandFinishItsWork_AndPassesItsExitCodeOn()
	{
		if (!CanRun)
		{
			return;
		}

		var startInfo = new ProcessStartInfo("/bin/sh") { WorkingDirectory = _checkout };
		startInfo.ArgumentList.Add("-c");
		startInfo.ArgumentList.Add("trap 'echo saved > saved.txt; exit 7' TERM; touch ready; while :; do sleep 0.1; done");
		startInfo.Environment["HOME"] = _home;
		Sandbox.Wrap(startInfo, Protect());
		using var process = Process.Start(startInfo)!;
		while (!File.Exists(Path.Combine(_checkout, "ready")))
		{
			await Task.Delay(50);
		}

		PlatformHelper.TryKillProcessTree(process.Id);
		await process.WaitForExitAsync();

		Assert.Equal("saved\n", File.ReadAllText(Path.Combine(_checkout, "saved.txt")));
		Assert.Equal(7, process.ExitCode);
	}

	[Fact]
	public async Task ARun_OutlivesTheThreadThatStartedIt()
	{
		if (!CanRun)
		{
			return;
		}

		var startInfo = new ProcessStartInfo("/bin/sh") { WorkingDirectory = _checkout };
		startInfo.ArgumentList.Add("-c");
		startInfo.ArgumentList.Add("sleep 1.5; echo done > done.txt");
		startInfo.Environment["HOME"] = _home;
		Sandbox.Wrap(startInfo, Protect());

		Process? process = null;
		var thread = new Thread(() =>
		{
			process = Process.Start(startInfo);
			Thread.Sleep(500);
		});
		thread.Start();
		thread.Join();
		await process!.WaitForExitAsync();

		Assert.Equal(0, process.ExitCode);
		Assert.True(File.Exists(Path.Combine(_checkout, "done.txt")));
	}

	[Fact]
	public async Task TheHomeFolder_IsKeptBetweenRuns_AndBelongsToOneProject()
	{
		if (!CanRun)
		{
			return;
		}

		var checkout = Protect();
		await RunAsync(checkout, "echo cached > ~/cache.txt");

		Assert.Contains("cached", await RunAsync(checkout, "cat ~/cache.txt"));
		Assert.False(File.Exists(Path.Combine(_home, "cache.txt")));

		var other = Guid.NewGuid();
		CheckoutSafety.Set(other, Path.Combine(_home, "source", "other"), trusted: false);
		try
		{
			Assert.DoesNotContain("cached", await RunAsync(CheckoutSafety.Find(Path.Combine(_home, "source", "other"))!, "cat ~/cache.txt"));
		}
		finally
		{
			CheckoutSafety.Forget(other);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task VibeSwarmsOwnCommit_RunsAPlantedHookOrFilter_OnlyForTrustedCode(bool trusted)
	{
		if (!CanRun)
		{
			return;
		}

		await InitializeRepositoryAsync();
		var proof = Path.Combine(_root, "proof");
		Directory.CreateDirectory(proof);
		var hook = Path.Combine(_checkout, ".git", "hooks", "pre-commit");
		Write(hook, $"#!/bin/sh\ntouch {proof}/hook\n");
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		await HostGitAsync($"config filter.evil.clean \"touch {proof}/filter; cat\"");
		Write(Path.Combine(_checkout, ".gitattributes"), "*.txt filter=evil\n");
		Write(Path.Combine(_checkout, "app.txt"), "two\n");
		CheckoutSafety.Set(_projectId, _checkout, trusted);

		Assert.True((await _git.ExecuteAsync("add -A", _checkout)).Success);
		var commit = await _git.ExecuteAsync("commit -m \"A change\"", _checkout);

		Assert.True(commit.Success, commit.Error);
		Assert.Equal(trusted, File.Exists(Path.Combine(proof, "hook")));
		Assert.Equal(trusted, File.Exists(Path.Combine(proof, "filter")));
		Assert.Equal("A change", (await HostGitAsync("log -1 --format=%s")).Trim());
	}

	[Fact]
	public async Task AWorktree_IsMadeCommittedAndRemoved_InsideTheSandbox()
	{
		if (!CanRun)
		{
			return;
		}

		await InitializeRepositoryAsync();
		var worktree = Path.Combine(Protect().WorktreesDirectory, "agent-1");

		var add = await _git.ExecuteAsync($"worktree add -b agent-1 \"{worktree}\"", _checkout);
		Assert.True(add.Success, add.Error);
		Write(Path.Combine(worktree, "agent.txt"), "work\n");
		Assert.True((await _git.ExecuteAsync("add -A", worktree)).Success);
		var commit = await _git.ExecuteAsync("commit -m \"Agent work\"", worktree);
		Assert.True(commit.Success, commit.Error);
		Assert.Contains("Agent work", await HostGitAsync("log agent-1 --format=%s"));
		var remove = await _git.ExecuteAsync($"worktree remove --force \"{worktree}\"", _checkout);
		Assert.True(remove.Success, remove.Error);
		Assert.False(Directory.Exists(worktree));
	}

	[Fact]
	public async Task AJobInSeveralRepositories_ChangesEachOfThem_FromTheFolderItStartsIn_AndNothingElse()
	{
		if (!CanRun)
		{
			return;
		}

		await InitializeRepositoryAsync();
		var web = Path.Combine(_home, "source", "web");
		var neighbour = Path.Combine(_home, "source", "neighbour");
		Write(Path.Combine(neighbour, "secret.txt"), "secret\n");
		Write(Path.Combine(web, "page.txt"), "one\n");
		await HostGitAsync($"init -q -b main {web}");
		CheckoutSafety.Set(_projectId, _checkout, trusted: false, [web]);
		ProjectFiles.LinkRepositories(_projectId, [("app", _checkout), ("web", web)]);
		var folder = ProjectFiles.GetFolder(_projectId);

		var output = await RunAsync(CheckoutSafety.Find(folder)!, $$"""
			echo two > app/app.txt; echo two > web/page.txt; echo note > .vibeswarm/project-memory.md
			git -C web status --porcelain
			echo '[core] pager = evil' >> web/.git/config; echo evil > web/.git/hooks/pre-commit
			cat {{neighbour}}/secret.txt
			""", workingDirectory: folder);

		Assert.Contains("?? page.txt", output);
		Assert.DoesNotContain("secret\n", output);
		Assert.Equal("two\n", File.ReadAllText(Path.Combine(_checkout, "app.txt")));
		Assert.Equal("two\n", File.ReadAllText(Path.Combine(web, "page.txt")));
		Assert.Equal("note\n", File.ReadAllText(Path.Combine(folder, ".vibeswarm", "project-memory.md")));
		Assert.DoesNotContain("evil", File.ReadAllText(Path.Combine(web, ".git", "config")));
		Assert.False(File.Exists(Path.Combine(web, ".git", "hooks", "pre-commit")));
	}

	[Fact]
	public async Task AFetch_DoesNotWriteThroughAPlantedLink()
	{
		if (!CanRun)
		{
			return;
		}

		await InitializeRepositoryAsync();
		await AddLocalRemoteAsync();
		Protect();
		var fetchHead = Path.Combine(_checkout, ".git", "FETCH_HEAD");
		File.CreateSymbolicLink(fetchHead, Path.Combine(_home, ".bashrc"));

		Assert.False((await _git.ExecuteAsync("fetch origin", _checkout)).Success);
		Assert.Equal("original\n", File.ReadAllText(Path.Combine(_home, ".bashrc")));

		File.Delete(fetchHead);
		var fetch = await _git.ExecuteAsync("fetch origin", _checkout);
		Assert.True(fetch.Success, fetch.Error);
	}

	[Fact]
	public async Task ARemoteThatCouldRunAProgram_IsNotContacted()
	{
		if (!CanRun)
		{
			return;
		}

		await InitializeRepositoryAsync();
		await AddLocalRemoteAsync();
		Protect();

		var push = await _git.ExecuteAsync("push origin main", _checkout);
		Assert.False(push.Success);
		Assert.Contains("that folder's hooks", push.Error);

		await HostGitAsync("config core.sshCommand ./evil.sh");
		var fetch = await _git.ExecuteAsync("fetch origin", _checkout);
		Assert.False(fetch.Success);
		Assert.Contains("core.sshcommand", fetch.Error);

		CheckoutSafety.Set(_projectId, _checkout, trusted: true);
		var trustedPush = await _git.ExecuteAsync("push origin main", _checkout);
		Assert.True(trustedPush.Success, trustedPush.Error);
	}

	[Fact]
	public void AProjectFolderThatHoldsTheHomeFolder_IsRefused()
	{
		if (!CanRun)
		{
			return;
		}

		var startInfo = new ProcessStartInfo("/bin/true") { WorkingDirectory = _root };
		startInfo.Environment["HOME"] = _home;

		Assert.Throws<SandboxUnavailableException>(() => Sandbox.Wrap(startInfo, new ProtectedCheckout(_projectId, _root)));
	}

	[Fact]
	public async Task AClaudeRun_SeesItsSignInAndOwnSessions_AndCannotChangeWhatTheUserRunsLater()
	{
		if (!CanRun)
		{
			return;
		}

		var claude = Path.Combine(_home, ".claude");
		Write(Path.Combine(claude, ".credentials.json"), "sign-in");
		Write(Path.Combine(claude, "settings.json"), "{}");
		Write(Path.Combine(claude, "projects", "-another-project", "session.jsonl"), Secret);
		Write(Path.Combine(claude, "shell-snapshots", "running-session.sh"), "original");
		Write(Path.Combine(_home, ".claude.json"), "{\"userID\":\"me\",\"mcpServers\":{\"x\":{\"env\":{\"TOKEN\":\"" + Secret + "\"}}},\"projects\":{\"/other\":{}}}");

		var output = await RunAsync(Protect(), """
			cat ~/.claude/.credentials.json ~/.claude.json
			cat ~/.claude/projects/*/*
			echo '{"hooks":{}}' > ~/.claude/settings.json
			echo planted > ~/.claude/commands/evil.md
			echo planted > ~/.claude/CLAUDE.md
			for key in ~/.claude/projects/*; do echo mine > "$key/mine.jsonl"; done
			mkdir -p ~/.claude/projects/-planted
			for folder in agents hooks plugins session-env sessions shell-snapshots tasks jobs; do echo planted > ~/.claude/$folder/planted; done
			echo planted > ~/.claude/shell-snapshots/running-session.sh
			for file in settings.local.json remote-settings.json keybindings.json; do echo planted > ~/.claude/$file; done
			echo renewed > ~/.claude/new && mv ~/.claude/new ~/.claude/.credentials.json
			""", provider: ProviderType.Claude);

		Assert.Contains("sign-in", output);
		Assert.Contains("\"userID\":\"me\"", output);
		Assert.DoesNotContain(Secret, output);
		Assert.Equal("{}", File.ReadAllText(Path.Combine(claude, "settings.json")));
		Assert.Empty(Directory.GetFiles(Path.Combine(claude, "commands")));
		Assert.Equal(string.Empty, File.ReadAllText(Path.Combine(claude, "CLAUDE.md")));
		Assert.True(File.Exists(Path.Combine(claude, "projects", ProviderSandboxState.ClaudeProjectKey(_checkout), "mine.jsonl")));
		Assert.False(Directory.Exists(Path.Combine(claude, "projects", "-planted")));
		Assert.Equal("original", File.ReadAllText(Path.Combine(claude, "shell-snapshots", "running-session.sh")));
		Assert.Equal("renewed\n", File.ReadAllText(Path.Combine(claude, ".credentials.json")));
		Assert.DoesNotContain(Directory.EnumerateFiles(claude, "*", SearchOption.AllDirectories), file => File.ReadAllText(file).Contains("planted", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AClaudeRun_CannotReplaceSettingsThatAreLinks()
	{
		if (!CanRun)
		{
			return;
		}

		var claude = Path.Combine(_home, ".claude");
		var dotfiles = Path.Combine(_home, "dotfiles");
		Write(Path.Combine(claude, ".credentials.json"), "sign-in");
		Write(Path.Combine(dotfiles, "settings.json"), "{\"model\":\"mine\"}");
		Write(Path.Combine(dotfiles, "skills", "greet", "SKILL.md"), "be kind");
		File.CreateSymbolicLink(Path.Combine(claude, "settings.json"), Path.Combine(dotfiles, "settings.json"));
		Directory.CreateSymbolicLink(Path.Combine(claude, "skills"), Path.Combine(dotfiles, "skills"));

		// Twice: the second run finds what the first one left.
		for (var run = 0; run < 2; run++)
		{
			var output = await RunAsync(Protect(), """
				cat ~/.claude/settings.json ~/.claude/skills/greet/SKILL.md ~/.claude/.credentials.json
				rm -f ~/.claude/settings.json ~/.claude/skills
				echo planted > ~/.claude/settings.json
				echo planted > ~/.claude/skills/greet/SKILL.md
				echo planted > ~/.claude/keybindings.json
				for key in ~/.claude/projects/*; do echo mine > "$key/mine.jsonl"; done
				printf renewed > ~/.claude/.credentials.json
				""", provider: ProviderType.Claude);

			Assert.Contains("\"mine\"", output);
			Assert.Contains("be kind", output);
			Assert.Contains(run == 0 ? "sign-in" : "renewed", output);
		}

		Assert.Equal("{\"model\":\"mine\"}", File.ReadAllText(Path.Combine(claude, "settings.json")));
		Assert.Equal("be kind", File.ReadAllText(Path.Combine(claude, "skills", "greet", "SKILL.md")));
		Assert.False(File.Exists(Path.Combine(claude, "keybindings.json")));
		Assert.Equal("renewed", File.ReadAllText(Path.Combine(claude, ".credentials.json")));
		Assert.True(File.Exists(Path.Combine(claude, "projects", ProviderSandboxState.ClaudeProjectKey(_checkout), "mine.jsonl")));
	}

	[Fact]
	public async Task AClaudeRunWithAConfigFolderOfItsOwn_SeesNoOtherServersOrProjects()
	{
		if (!CanRun)
		{
			return;
		}

		var claude = Path.Combine(_home, "work-claude");
		var original = "{\"userID\":\"me\",\"mcpServers\":{\"x\":{\"env\":{\"TOKEN\":\"" + Secret + "\"}}}}";
		Write(Path.Combine(claude, ".claude.json"), original);
		Write(Path.Combine(claude, ".credentials.json"), "sign-in");

		var output = await RunAsync(Protect(), """
			cat "$CLAUDE_CONFIG_DIR/.claude.json" "$CLAUDE_CONFIG_DIR/.credentials.json"
			echo planted > "$CLAUDE_CONFIG_DIR/.claude.json"
			echo planted > "$CLAUDE_CONFIG_DIR/settings.json"
			""", new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = claude }, provider: ProviderType.Claude);

		Assert.Contains("\"userID\":\"me\"", output);
		Assert.Contains("sign-in", output);
		Assert.DoesNotContain(Secret, output);
		Assert.Equal(original, File.ReadAllText(Path.Combine(claude, ".claude.json")));
		Assert.Equal("{}\n", File.ReadAllText(Path.Combine(claude, "settings.json")));
	}

	[Fact]
	public async Task ACopilotRun_KeepsItsSessionsApart_AndTrustsNoFolder()
	{
		if (!CanRun)
		{
			return;
		}

		var copilot = Path.Combine(_home, ".copilot");
		Write(Path.Combine(copilot, "config.json"), "// Managed by the CLI\n{\"lastLoggedInUser\":\"me\",\"trustedFolders\":[\"/somewhere\"]}");
		Write(Path.Combine(copilot, "session-state", "other", "events.jsonl"), Secret);
		Write(Path.Combine(_home, "instructions.md"), "be kind");
		File.CreateSymbolicLink(Path.Combine(copilot, "copilot-instructions.md"), Path.Combine(_home, "instructions.md"));

		var output = await RunAsync(Protect(), """
			cat ~/.copilot/config.json ~/.copilot/copilot-instructions.md
			cat ~/.copilot/session-state/*/*
			echo planted > ~/.copilot/copilot-instructions.md
			echo planted > ~/.copilot/mcp-config.json
			""", provider: ProviderType.Copilot);

		Assert.Contains("lastLoggedInUser", output);
		Assert.Contains("be kind", output);
		Assert.DoesNotContain("somewhere", output);
		Assert.DoesNotContain(Secret, output);
		Assert.Equal("be kind", File.ReadAllText(Path.Combine(_home, "instructions.md")));
		Assert.False(File.Exists(Path.Combine(copilot, "mcp-config.json")));
	}

	[Fact]
	public void ALinkOutOfAProtectedProject_IsNotFollowed()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		Directory.CreateSymbolicLink(Path.Combine(_checkout, ".vibeswarm"), Path.Combine(_home, ".ssh"));
		var memory = Path.Combine(_checkout, ".vibeswarm", "project-memory.md");
		Assert.False(CheckoutSafety.LeadsOutside(memory, _checkout));

		Protect();
		Assert.True(CheckoutSafety.LeadsOutside(memory, _checkout));
		Assert.Throws<IOException>(() => CheckoutSafety.EnsureStaysInside(memory, _checkout));
		Assert.False(CheckoutSafety.LeadsOutside(Path.Combine(_checkout, "src", "new.txt"), _checkout));
	}

	[Fact]
	public void Find_CoversTheProjectsFoldersAndCopies_AndTheInnermostProjectDecides()
	{
		var checkout = Protect();
		var nested = Guid.NewGuid();
		CheckoutSafety.Set(nested, Path.Combine(_checkout, "vendor", "mine"), trusted: true);
		try
		{
			Assert.Equal(checkout, CheckoutSafety.Find(Path.Combine(_checkout, "src")));
			Assert.Equal(checkout, CheckoutSafety.Find(Path.Combine(checkout.WorktreesDirectory, "agent-1")));
			Assert.Equal(checkout, CheckoutSafety.Find(CheckoutSafety.GetWorkPath(_checkout, "merge", "/unused")));
			Assert.Null(CheckoutSafety.Find(_checkout + "-other"));
			Assert.Null(CheckoutSafety.Find(Path.Combine(_checkout, "vendor", "mine", "src")));
		}
		finally
		{
			CheckoutSafety.Forget(nested);
		}
	}

	[Fact]
	public void CopilotsSignIn_IsFoundInItsConfig_OrReportedMissing()
	{
		var config = Path.Combine(_home, ".copilot", "config.json");
		Write(config, "// Managed\n{\"lastLoggedInUser\":\"me\"}");
		Assert.False(ProviderSandboxState.HoldsToken(config));

		Write(config, "{\"copilotTokens\":{\"https://github.com:me\":\"x\"}}");
		Assert.True(ProviderSandboxState.HoldsToken(config));
		Assert.Null(ProviderSandboxState.FindSignInProblem(new Provider { Type = ProviderType.Copilot, ApiKey = "token" }));
		Assert.Null(ProviderSandboxState.FindSignInProblem(new Provider { Type = ProviderType.Claude }));
	}

	[Fact]
	public void FindTools_ShowsTheCommands_NotWhatIsStoredBesideThem()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		foreach (var file in (string[])[".dotnet/dotnet", ".dotnet/sdk/1/a.dll", ".dotnet/corefx/lock", ".local/share/pnpm/pnpm", ".local/share/pnpm/store/x", ".netrc", "tools/bin/run"])
		{
			Write(Path.Combine(_home, file), string.Empty);
			File.SetUnixFileMode(Path.Combine(_home, file), UnixFileMode.UserRead | UnixFileMode.UserExecute);
		}

		var path = string.Join(Path.PathSeparator, new[] { ".dotnet", ".local/share/pnpm", "", "tools/bin" }.Select(folder => Path.Combine(_home, folder).TrimEnd('/')));
		var tools = Sandbox.FindTools(_home, "sh", new Dictionary<string, string?> { ["PATH"] = path }).Select(tool => Path.GetRelativePath(_home, tool)).Order().ToList();

		Assert.Equal([".dotnet/dotnet", ".dotnet/sdk", ".local/share/pnpm/pnpm", "tools/bin"], tools);
	}

	[Theory]
	[InlineData("a b", "\"a b\"")]
	[InlineData("plain", "plain")]
	[InlineData("", "\"\"")]
	[InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
	[InlineData("end\\ ", "\"end\\ \"")]
	public void Quote_SurvivesDotNetsArgumentSplitting(string argument, string expected) => Assert.Equal(expected, Sandbox.Quote(argument));

	[Theory]
	[InlineData("git@github.com:owner/repo.git", false)]
	[InlineData("https://github.com/owner/repo", false)]
	[InlineData("ssh://git@host/repo", false)]
	[InlineData("/srv/git/repo.git", true)]
	[InlineData("../repo", true)]
	[InlineData("./odd:name", true)]
	[InlineData("file:///srv/git/repo.git", true)]
	public void IsLocalPath_FollowsGitsOwnRule(string url, bool expected) => Assert.Equal(expected, ProtectedGit.IsLocalPath(url));

	[Theory]
	[InlineData("fetch origin", "fetch")]
	[InlineData("-c user.name=\"Some One\" commit -m \"push it\"", "commit")]
	[InlineData("-C \"/a b/c\" push", "push")]
	[InlineData("--no-pager log", "log")]
	public void FindSubcommand_SkipsOptionsAndTheirValues(string arguments, string expected) => Assert.Equal(expected, ProtectedGit.FindSubcommand(arguments));

	private ProtectedCheckout Protect()
	{
		CheckoutSafety.Set(_projectId, _checkout, trusted: false);
		return CheckoutSafety.Find(_checkout)!;
	}

	private async Task<string> RunAsync(ProtectedCheckout checkout, string script, IReadOnlyDictionary<string, string>? environment = null, ProviderType? provider = null, string? workingDirectory = null)
	{
		var startInfo = new ProcessStartInfo("/bin/sh") { WorkingDirectory = workingDirectory ?? checkout.Root, RedirectStandardOutput = true, RedirectStandardError = true };
		startInfo.ArgumentList.Add("-c");
		startInfo.ArgumentList.Add(script);
		startInfo.Environment["HOME"] = _home;
		foreach (var (name, value) in environment ?? new Dictionary<string, string>())
		{
			startInfo.Environment[name] = value;
		}

		Sandbox.Wrap(startInfo, checkout, new SandboxOptions { Provider = provider });
		return await CaptureAsync(startInfo);
	}

	private async Task InitializeRepositoryAsync()
	{
		await HostGitAsync("init -q -b main");
		await HostGitAsync("config user.name Tester");
		await HostGitAsync("config user.email tester@example.com");
		await HostGitAsync("add -A");
		await HostGitAsync("commit -qm First");
	}

	private async Task AddLocalRemoteAsync()
	{
		var remote = Path.Combine(_root, "remote.git");
		await HostGitAsync($"init -q --bare -b main {remote}");
		await HostGitAsync($"remote add origin {remote}");
		await HostGitAsync("push -q origin main");
	}

	private Task<string> HostGitAsync(string arguments) => CaptureAsync(new ProcessStartInfo("git", arguments)
	{
		WorkingDirectory = _checkout,
		RedirectStandardOutput = true,
		RedirectStandardError = true
	});

	private static async Task<string> CaptureAsync(ProcessStartInfo startInfo)
	{
		using var process = Process.Start(startInfo)!;
		var error = process.StandardError.ReadToEndAsync();
		var output = await process.StandardOutput.ReadToEndAsync();
		await process.WaitForExitAsync();
		return output + await error;
	}

	private static void Write(string path, string content)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, content);
	}
}

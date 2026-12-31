using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;

namespace VibeSwarm.Web.Safety;

/// <summary>
/// The part of a coding CLI's own state its sandbox needs: the sign-in and the project's sessions.
/// What the CLI would run or obey in a later session (settings, hooks, plugins, skills, MCP
/// servers) is read-only, so code in one project can't plant something that runs in the user's own
/// sessions. Everything else a CLI keeps goes to a store that belongs to the project, beside its
/// sandbox home.
/// </summary>
internal static partial class ProviderSandboxState
{
	private static readonly string[] ClaudeInstructionFolders = ["agent-memory", "agents", "commands", "hooks", "output-styles", "plugins", "rules", "skills", "workflows"];

	// With what each holds when it's empty: see ReadOnlyFile.
	private static readonly Dictionary<string, string> ClaudeInstructionFiles = new()
	{
		["CLAUDE.md"] = string.Empty,
		["daemon.json"] = "{}\n",
		["keybindings.json"] = "{\"bindings\":[]}\n",
		["loop.md"] = string.Empty,
		["remote-settings.json"] = "{}\n",
		["scheduled_tasks.json"] = "{\"tasks\":[]}\n",
		["settings.json"] = "{}\n",
		["settings.local.json"] = "{}\n"
	};

	// Other sessions run or show some of these: a shell snapshot is a script each of their commands starts with.
	private static readonly string[] ClaudeState =
	[
		"backups", "cache", "debug", "downloads", "feedback", "file-history", "jobs", "paste-cache", "plans", "session-env", "sessions",
		"shell-snapshots", "state", "statsig", "tasks", "teams", "telemetry", "todos"
	];
	private static readonly string[] CopilotTokenVariables = ["COPILOT_GITHUB_TOKEN", "GH_TOKEN", "GITHUB_TOKEN"];
	private static readonly string[] CopilotInstructions = ["agents", "installed-plugins", "instructions", "skills", "copilot-instructions.md", "settings.json"];

	public static void Append(List<string> arguments, ProviderType provider, ProtectedCheckout checkout, string home, string workingDirectory, IDictionary<string, string?> environment)
	{
		switch (provider)
		{
			case ProviderType.Claude:
				AppendClaude(arguments, checkout, home, workingDirectory, Value(environment, "CLAUDE_CONFIG_DIR"));
				break;
			case ProviderType.Copilot:
				AppendCopilot(arguments, checkout, Value(environment, "COPILOT_HOME") ?? Path.Combine(home, ".copilot"));
				break;
			case ProviderType.OpenCode:
				AppendOpenCode(arguments, checkout, home, environment);
				break;
		}
	}

	/// <summary>
	/// Why this provider's sign-in can't come along into the sandbox, or null when it can. Copilot
	/// may keep it in the system keyring, and a sandbox that reached the keyring's bus could start
	/// anything outside itself.
	/// </summary>
	public static string? FindSignInProblem(Provider? provider)
	{
		if (provider is not { Type: ProviderType.Copilot } || !string.IsNullOrWhiteSpace(provider.ApiKey)
			|| CopilotTokenVariables.Any(name => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))))
		{
			return null;
		}

		var directory = Environment.GetEnvironmentVariable("COPILOT_HOME") is { Length: > 0 } custom
			? custom
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot");
		return HoldsToken(Path.Combine(directory, "config.json"))
			? null
			: "Copilot keeps its sign-in in this machine's keyring, which code you haven't marked as your own can't reach. "
				+ "Add a GitHub token to the Copilot provider (a fine-grained one with only the Copilot Requests permission is safest), use another provider, or mark the project as your own code.";
	}

	internal static bool HoldsToken(string configPath) => ReadConfig(configPath) is { } config
		&& config.Any(property => property.Key.Contains("token", StringComparison.OrdinalIgnoreCase) && property.Value is JsonObject { Count: > 0 });

	private static void AppendClaude(List<string> arguments, ProtectedCheckout checkout, string home, string workingDirectory, string? customDirectory)
	{
		var directory = customDirectory ?? Path.Combine(home, ".claude");
		if (ClaudeInstructionFolders.Concat(ClaudeInstructionFiles.Keys).Any(name => new FileInfo(Path.Combine(directory, name)).LinkTarget != null))
		{
			AppendClaudeCopy(arguments, checkout, directory);
		}
		else
		{
			AppendClaudeFolder(arguments, directory);
		}

		foreach (var folder in ClaudeState)
		{
			PrivateFolder(arguments, checkout, Path.Combine("claude", folder), Path.Combine(directory, folder));
		}

		// Sessions are filed by folder. Only this project's are there, so a follow-up can resume them.
		var sessions = Path.Combine(directory, "projects");
		arguments.AddRange(["--tmpfs", sessions]);
		foreach (var key in new[] { checkout.Root, workingDirectory }.Select(CheckoutSafety.RealPath).Select(ClaudeProjectKey).Distinct())
		{
			WritableFolder(arguments, Path.Combine(sessions, key));
		}

		if (customDirectory == null)
		{
			CopyClaudeConfig(Path.Combine(home, ".claude.json"), Path.Combine(checkout.HomeDirectory, ".claude.json"));
			return;
		}

		// With a folder of its own, Claude keeps this file inside it.
		var config = Path.Combine(directory, ".claude.json");
		var copy = Path.Combine(Path.GetDirectoryName(checkout.HomeDirectory)!, "claude.json");
		CopyClaudeConfig(config, copy);
		ReadOnlyFile(arguments, config, "{}\n");
		arguments.AddRange(["--bind", copy, config]);
	}

	/// <summary>
	/// The real folder, with all but the sign-in covered. Claude renews its sign-in by replacing the
	/// file, so a run holding only the file is left with an expired one when another renews first.
	/// </summary>
	private static void AppendClaudeFolder(List<string> arguments, string directory)
	{
		WritableFolder(arguments, directory);
		foreach (var folder in ClaudeInstructionFolders)
		{
			ReadOnlyFolder(arguments, Path.Combine(directory, folder));
		}

		foreach (var (name, emptyContent) in ClaudeInstructionFiles)
		{
			ReadOnlyFile(arguments, Path.Combine(directory, name), emptyContent);
		}

		foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
		{
			var name = Path.GetFileName(entry);
			if (name == "history.jsonl")
			{
				arguments.AddRange(["--ro-bind", "/dev/null", entry]);
			}
			else if (name is not (".credentials.json" or "projects") && !name.EndsWith(".lock", StringComparison.Ordinal)
				&& !ClaudeState.Contains(name) && !ClaudeInstructionFolders.Contains(name) && !ClaudeInstructionFiles.ContainsKey(name))
			{
				arguments.AddRange(["--ro-bind-try", entry, entry]);
			}
		}
	}

	/// <summary>
	/// A folder of the project's own holding the user's instructions and the sign-in file. For
	/// instructions that are links, as dotfile managers make them: a link can't be held read-only,
	/// so in the real folder a job could replace it.
	/// </summary>
	private static void AppendClaudeCopy(List<string> arguments, ProtectedCheckout checkout, string directory)
	{
		PrivateFolder(arguments, checkout, "claude-folder", directory);
		foreach (var path in ClaudeInstructionFolders.Concat(ClaudeInstructionFiles.Keys).Select(name => Path.Combine(directory, name)))
		{
			arguments.AddRange(["--ro-bind-try", CheckoutSafety.RealPath(path), path]);
		}

		var signIn = Path.Combine(directory, ".credentials.json");
		arguments.AddRange(["--bind-try", CheckoutSafety.RealPath(signIn), signIn]);
	}

	private static void AppendCopilot(List<string> arguments, ProtectedCheckout checkout, string directory)
	{
		var store = PrivateFolder(arguments, checkout, "copilot", directory);
		// Copilot's sign-in doesn't change, so a copy keeps working. Its config names the folders
		// the user trusts, whose hooks it runs.
		CopyConfig(Path.Combine(directory, "config.json"), Path.Combine(store, "config.json"), config => config.Remove("trustedFolders"));
		foreach (var name in CopilotInstructions)
		{
			var source = Path.Combine(directory, name);
			arguments.AddRange(["--ro-bind-try", CheckoutSafety.RealPath(source), source]);
		}
	}

	private static void AppendOpenCode(List<string> arguments, ProtectedCheckout checkout, string home, IDictionary<string, string?> environment)
	{
		var config = Path.Combine(Value(environment, "XDG_CONFIG_HOME") ?? Path.Combine(home, ".config"), "opencode");
		var data = Path.Combine(Value(environment, "XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share"), "opencode");
		var state = Path.Combine(Value(environment, "XDG_STATE_HOME") ?? Path.Combine(home, ".local", "state"), "opencode");
		PrivateFolder(arguments, checkout, "opencode-data", data);
		PrivateFolder(arguments, checkout, "opencode-state", state);
		arguments.AddRange(["--ro-bind-try", config, config]);
		// The file itself rather than a copy: OpenCode renews some sign-ins in place.
		var signIn = Path.Combine(data, "auth.json");
		arguments.AddRange(["--bind-try", signIn, signIn]);
	}

	/// <summary>Shows the project's own folder where the CLI expects its state.</summary>
	private static string PrivateFolder(List<string> arguments, ProtectedCheckout checkout, string name, string path)
	{
		var folder = Path.Combine(Path.GetDirectoryName(checkout.HomeDirectory)!, name);
		Directory.CreateDirectory(folder);
		arguments.AddRange(["--bind", folder, path]);
		return folder;
	}

	/// <summary>How Claude Code names a folder's sessions: every character but letters and digits becomes a dash.</summary>
	internal static string ClaudeProjectKey(string path) => NotAlphanumeric().Replace(path, "-");

	/// <summary>
	/// Gives the sandbox a copy of <c>~/.claude.json</c> without the user's MCP servers and other
	/// projects' entries. The CLI rewrites this file all the time; the copy is where that ends up.
	/// </summary>
	internal static void CopyClaudeConfig(string source, string target) => CopyConfig(source, target, config =>
	{
		config.Remove("mcpServers");
		config.Remove("projects");
		config["hasCompletedOnboarding"] = true;
	});

	private static void CopyConfig(string source, string target, Action<JsonObject> change)
	{
		// Without one the CLI still starts, and says so itself when that leaves it signed out.
		var config = ReadConfig(source) ?? [];
		change(config);

		var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
		File.WriteAllText(temporary, config.ToJsonString());
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}

		File.Move(temporary, target, overwrite: true);
	}

	private static JsonObject? ReadConfig(string path)
	{
		try
		{
			// Copilot starts its file with comments.
			return File.Exists(path)
				? JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
				: null;
		}
		catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static void WritableFolder(List<string> arguments, string path)
	{
		Directory.CreateDirectory(path);
		arguments.AddRange(["--bind", path, path]);
	}

	// Created when missing: a name that doesn't exist can't be held read-only, so a job could create it.
	private static void ReadOnlyFolder(List<string> arguments, string path)
	{
		Directory.CreateDirectory(path);
		arguments.AddRange(["--ro-bind", path, path]);
	}

	private static void ReadOnlyFile(List<string> arguments, string path, string emptyContent)
	{
		if (!File.Exists(path))
		{
			File.WriteAllText(path, emptyContent);
		}

		arguments.AddRange(["--ro-bind", path, path]);
	}

	private static string? Value(IDictionary<string, string?> environment, string name) =>
		environment.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

	[GeneratedRegex("[^a-zA-Z0-9]")]
	private static partial Regex NotAlphanumeric();
}

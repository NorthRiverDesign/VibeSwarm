using System.Text.Json;
using System.Text.RegularExpressions;
using VibeSwarm.Client.Components.Chat;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using ToolKind = VibeSwarm.Client.Components.Chat.ToolCallFormatter.ToolKind;

namespace VibeSwarm.Client.Components.Jobs;

/// <summary>What the simple Activity view of a running job shows.</summary>
/// <param name="Headline">One short line on what the agent is doing now, such as "Running tests…".</param>
/// <param name="Icon">The Bootstrap icon beside a step in the trail when the headline has no spinner.</param>
/// <param name="IsWaitingForUser">The job is paused on a question: no spinner, nothing is moving.</param>
/// <param name="Progress">How far through the job is, when something reliable says so; otherwise null.</param>
/// <param name="RecentLines">The last few things the agent did or said, oldest first.</param>
public sealed record JobActivitySnapshot(
	string Headline,
	string Icon,
	bool IsWaitingForUser,
	JobActivityProgress? Progress,
	IReadOnlyList<JobActivityLine> RecentLines);

/// <param name="Done">Items finished.</param>
/// <param name="Total">Items in the plan, skipped ones aside.</param>
/// <param name="Current">The item being worked on, when known.</param>
/// <param name="CountLabel">"Step 2 of 5" or "3 of 7 done".</param>
public sealed record JobActivityProgress(int Done, int Total, string? Current, string CountLabel)
{
	public int Percent => Total <= 0 ? 0 : (int)Math.Round(100.0 * Math.Clamp(Done, 0, Total) / Total);
}

/// <param name="Key">Stable across rebuilds of the same transcript, so only new lines animate in.</param>
public sealed record JobActivityLine(string Key, string Icon, string Text);

/// <summary>
/// Boils a running job's transcript down to one plain-language line about what the agent is doing,
/// the few steps before it, and, when the job has a plan to measure against, how far through it is.
/// Works from tool calls alone, the same way for every provider and every kind of project: a shell
/// command reads as tests, a build or dependencies by what it runs, and a file edit as front-end,
/// back-end, tests or docs by the file's path.
/// </summary>
public static class JobActivitySummarizer
{
	public const int RecentLineCount = 4;
	private const int MaxLineLength = 160;

	// A plan of one item says nothing about how far along the job is.
	private const int MinimumPlanSize = 2;

	// A server notice newer than the transcript by more than this is a phase of its own (checking
	// the build, landing a team member's work) rather than a mirror of the agent's last message.
	private static readonly TimeSpan ServerPhaseLead = TimeSpan.FromSeconds(3);

	private static readonly (string Headline, string Icon) Thinking = ("Thinking…", "lightbulb");
	private static readonly (string Headline, string Icon) Exploring = ("Exploring the code…", "search");
	private static readonly (string Headline, string Icon) Tests = ("Running tests…", "clipboard-check");
	private static readonly (string Headline, string Icon) WritingTests = ("Writing tests…", "clipboard-check");
	private static readonly (string Headline, string Icon) Database = ("Updating the database…", "database");
	private static readonly (string Headline, string Icon) Dependencies = ("Updating dependencies…", "box-seam");
	private static readonly (string Headline, string Icon) Docs = ("Updating the docs…", "journal-text");
	private static readonly (string Headline, string Icon) FrontEnd = ("Making front-end changes…", "palette");
	private static readonly (string Headline, string Icon) Configuration = ("Adjusting configuration…", "sliders");
	private static readonly (string Headline, string Icon) BackEnd = ("Building out back-end features…", "server");
	private static readonly (string Headline, string Icon) EditingFiles = ("Editing files…", "pencil-square");
	private static readonly (string Headline, string Icon) Browser = ("Checking the app in a browser…", "window");
	private static readonly (string Headline, string Icon) Commands = ("Running commands…", "terminal");

	private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

	/// <summary>
	/// Long-running shell work, most telling first (a line that builds and then tests is testing).
	/// These outrank a file edit made in the same command.
	/// </summary>
	private static readonly (Regex Pattern, string Headline, string Icon)[] ShellRules =
	[
		(new Regex(@"\b(?:dotnet\s+test|(?:npm|pnpm|yarn|bun)\s+(?:run\s+)?(?:-\S+\s+)*test|vitest|jest|pytest|phpunit|artisan\s+test|go\s+test|cargo\s+(?:test|nextest)|mvn\s+(?:\S+\s+)*test|gradlew?\s+(?:\S+\s+)*test|rspec|mix\s+test|swift\s+test|ctest|playwright\s+test)\b", Options),
			Tests.Headline, Tests.Icon),
		(new Regex(@"\b(?:dotnet\s+ef|dotnet-ef|artisan\s+migrate|alembic|prisma\s+(?:migrate|db)|rails\s+db:|rake\s+db:|knex\s+migrate|sequelize\s+db:|flask\s+db|manage\.py\s+(?:makemigrations|migrate))", Options),
			Database.Headline, Database.Icon),
		(new Regex(@"\b(?:(?:npm|pnpm|bun)\s+(?:install|i|ci|add|update|upgrade|uninstall|remove|outdated)\b|yarn\s+(?:add|install|upgrade|remove)\b|dotnet\s+(?:add\b.*\bpackage|package|restore|list\b.*\bpackage|outdated)\b|dotnet-outdated|pip3?\s+install\b|uv\s+(?:add|sync|pip)\b|poetry\s+(?:add|install|update)\b|composer\s+(?:install|update|require|remove)\b|cargo\s+(?:add|update)\b|go\s+(?:get|mod)\b|bundle\s+(?:install|update|add)\b|gem\s+install\b|npm-check-updates|ncu\b)", Options),
			Dependencies.Headline, Dependencies.Icon),
		(new Regex(@"(?:\b(?:dotnet\s+(?:build|publish|pack)|(?:npm|pnpm|yarn|bun)\s+(?:run\s+)?(?:-\S+\s+)*build|vite\s+build|cargo\s+build|go\s+build|mvn\s+(?:\S+\s+)*(?:package|compile|install)|gradlew?\s+(?:\S+\s+)*(?:build|assemble)|msbuild|xcodebuild|webpack)\b|(?:^|[;&|(\n]\s*)(?:make|cmake|tsc)\b)", Options),
			"Building the project…", "hammer"),
	];

	/// <summary>Quicker shell work, which a file edit in the same command says more about.</summary>
	private static readonly (Regex Pattern, string Headline, string Icon)[] LateShellRules =
	[
		(new Regex(@"\b(?:dotnet\s+format|eslint|prettier|stylelint|ruff|flake8|pylint|rubocop|phpcs|php-cs-fixer|pint|gofmt|golangci-lint|cargo\s+(?:fmt|clippy)|swiftlint)\b", Options),
			"Tidying up the code…", "magic"),
		(new Regex(@"\b(?:playwright|puppeteer|chromium(?:-browser)?|google-chrome)\b", Options),
			Browser.Headline, Browser.Icon),
		(new Regex(@"\b(?:curl|wget)\b[^;&|]*\b(?:localhost|127\.0\.0\.1|0\.0\.0\.0)\b", Options),
			"Checking the running app…", "window"),
		(new Regex(@"\b(?:dotnet\s+(?:run|watch)|(?:npm|pnpm|yarn|bun)\s+(?:run\s+)?(?:-\S+\s+)*(?:dev|start|serve|preview)|artisan\s+serve|manage\.py\s+runserver|flask\s+run|rails\s+s(?:erver)?|uvicorn|gunicorn)\b", Options),
			"Running the app…", "play-circle"),
		(new Regex(@"(?:^|[;&|(\n]\s*|\bsudo\s+)(?:mysql|psql|sqlite3|mongosh|redis-cli)\b", Options),
			"Checking the database…", "database"),
		(new Regex(@"(?<![\w./-])git\s+(?:diff|status|log|show|blame)\b", Options),
			"Reviewing the changes…", "git"),
		(new Regex(@"(?<![\w./-])git\s+(?!ls-files|grep)[a-z]", Options),
			"Working with git…", "git"),
		(new Regex(@"(?<![\w./-])gh\s+[a-z]", Options),
			"Checking GitHub…", "github"),
		(new Regex(@"\b(?:curl|wget)\b", Options),
			"Fetching from the web…", "globe"),
	];

	/// <summary>A shell command that changes files in place or through a script, naming them somewhere in it.</summary>
	private static readonly Regex InPlaceEdit = new(
		@"\bsed\s+(?:-\w+\s+)*-i|\bperl\s+-\w*i|\.write\(|\bwrite_text\(|\btee\b|\bpatch\b|\bapply_patch\b",
		Options);

	/// <summary>A file a shell command writes by redirecting into it (not 2&gt;&amp;1).</summary>
	private static readonly Regex RedirectTarget = new(@"(?<![0-9&<>])>{1,2}\s*[""']?(?<target>[\w./~-]+\.\w+)", Options);

	/// <summary>A here-document's body: data or a script for the command, not commands of its own.</summary>
	private static readonly Regex HereDocument = new(
		@"<<-?[ \t]*(?<quote>['""]?)(?<tag>[A-Za-z_]\w*)\k<quote>(?<rest>[^\n]*)\n.*?(?:\n[ \t]*\k<tag>[ \t]*(?=\n|$)|$)",
		Options | RegexOptions.Singleline);

	private static readonly Regex ShellRead = new(
		@"\b(?:cat|sed|grep|egrep|rg|ag|find|fd|ls|tree|head|tail|wc|awk|jq|less|diff|stat|du)\b",
		Options);

	private static readonly Regex PatchFile = new(@"\*\*\*\s+(?:Update|Add|Delete)\s+File:\s*(\S+)", Options);

	private static readonly Regex PathCandidate = new(@"[\w.@~/\\-]*[\w@-]\.[A-Za-z][A-Za-z0-9]{0,9}\b", Options);

	private static readonly Regex StepActivity = new(@"^Step \d+ of \d+:", Options);

	private static readonly Regex ChecklistItem = new(@"^\s*(?:[-*+]|\d+[.)])\s*\[( |x|X|~|-)\]\s*(.+?)\s*$", Options | RegexOptions.Multiline);

	private static readonly string[] PathKeys = ["file_path", "filePath", "path", "notebook_path", "absolute_path", "target_file"];

	private static readonly HashSet<string> TestDirectories = new(StringComparer.OrdinalIgnoreCase)
	{
		"test", "tests", "__tests__", "spec", "specs", "e2e", "cypress"
	};

	private static readonly HashSet<string> FrontEndDirectories = new(StringComparer.OrdinalIgnoreCase)
	{
		"wwwroot", "components", "pages", "views", "layouts", "frontend", "client", "ui", "public", "styles", "assets", "static"
	};

	private static readonly HashSet<string> DependencyFiles = new(StringComparer.OrdinalIgnoreCase)
	{
		"package.json", "package-lock.json", "npm-shrinkwrap.json", "pnpm-lock.yaml", "yarn.lock", "bun.lockb",
		"composer.json", "composer.lock", "requirements.txt", "requirements-dev.txt", "pyproject.toml", "poetry.lock",
		"pipfile", "pipfile.lock", "uv.lock", "cargo.toml", "cargo.lock", "go.mod", "go.sum", "gemfile", "gemfile.lock",
		"directory.packages.props", "packages.config", "global.json", "packages.lock.json"
	};

	private static readonly HashSet<string> ProjectFileExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".csproj", ".fsproj", ".vbproj"
	};

	private static readonly HashSet<string> DocExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".md", ".mdx", ".markdown", ".rst", ".adoc", ".txt"
	};

	private static readonly HashSet<string> FrontEndExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".razor", ".cshtml", ".html", ".htm", ".css", ".scss", ".sass", ".less", ".vue", ".svelte", ".jsx", ".tsx",
		".astro", ".svg", ".erb", ".hbs", ".twig", ".xaml"
	};

	private static readonly HashSet<string> ConfigurationExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".json", ".jsonc", ".yml", ".yaml", ".toml", ".ini", ".env", ".config", ".xml", ".props", ".targets", ".conf",
		".editorconfig", ".gitignore", ".dockerignore", ".sh", ".ps1", ".service", ".plist"
	};

	private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".cs", ".fs", ".vb", ".py", ".go", ".rs", ".java", ".kt", ".kts", ".scala", ".php", ".rb", ".ex", ".exs",
		".ts", ".js", ".mjs", ".cjs", ".sql", ".c", ".h", ".cc", ".cpp", ".hpp", ".swift", ".m", ".dart", ".lua",
		".pl", ".r", ".jl", ".zig", ".hs", ".clj", ".erl", ".proto", ".graphql"
	};

	/// <summary>
	/// Summarizes the current run of a job.
	/// </summary>
	/// <param name="messages">The transcript as the Messages tab shows it, earlier runs included.</param>
	/// <param name="runStartedAt">When the current run started; earlier messages are left out.</param>
	/// <param name="currentActivity">The server's latest note on the job.</param>
	/// <param name="lastActivityAt">When that note was made.</param>
	/// <param name="steps">The plan of a team job, which gives an honest measure of progress.</param>
	public static JobActivitySnapshot Summarize(
		IReadOnlyList<JobMessage> messages,
		JobStatus status,
		DateTime? runStartedAt = null,
		string? currentActivity = null,
		DateTime? lastActivityAt = null,
		IReadOnlyList<JobStep>? steps = null)
	{
		var run = SelectRun(messages, runStartedAt);
		var latest = run.Count == 0 ? null : run[^1].Message;
		var progress = FromSteps(steps) ?? FromTodoList(run);
		var recent = run.Skip(Math.Max(0, run.Count - RecentLineCount))
			.Select(entry => ToLine(entry.Message, entry.Key))
			.Where(line => line != null)
			.Select(line => line!)
			.ToList();

		var (headline, icon) = status switch
		{
			JobStatus.Paused => ("Waiting for your reply…", "chat-dots"),
			JobStatus.Planning => ("Planning the work…", "map"),
			_ when latest == null => (ServerNote(currentActivity) ?? "Getting started…", "hourglass-split"),
			_ when ServerPhase(currentActivity, lastActivityAt, run) is { } phase => (phase, "gear"),
			_ => Describe(latest)
		};

		return new JobActivitySnapshot(headline, icon, status == JobStatus.Paused, progress, recent);
	}

	/// <summary>
	/// Summarizes a running job from the server's live copy of its output alone, read the way the
	/// job page reads it, so lists of jobs say the same as its Activity view without the transcript.
	/// </summary>
	public static JobActivitySnapshot SummarizeLiveOutput(
		IEnumerable<JobOutputLine> lines,
		JobStatus status,
		DateTime? runStartedAt = null,
		string? currentActivity = null,
		DateTime? lastActivityAt = null,
		IReadOnlyList<JobStep>? steps = null)
	{
		var outputLines = lines.Select(line => JobSessionDisplayBuilder.CreateOutputLine(
			line.IsError ? $"[ERR] {line.Content}" : line.Content,
			line.Timestamp));
		var messages = JobSessionDisplayBuilder.BuildDisplayedMessages(null, outputLines, isJobActive: true, runStartedAt: runStartedAt);
		return Summarize(messages, status, runStartedAt, currentActivity, lastActivityAt, steps);
	}

	/// <summary>The headline for one message: what a tool call is for, or "Thinking…" for the agent's own words.</summary>
	public static (string Headline, string Icon) Describe(JobMessage message)
	{
		if (message.Role != MessageRole.ToolUse || string.IsNullOrWhiteSpace(message.ToolName))
		{
			return Thinking;
		}

		var name = message.ToolName.Trim();
		var kind = ToolCallFormatter.Classify(name);
		switch (kind)
		{
			case ToolKind.Shell:
				return DescribeShell(ToolCallFormatter.Format(name, message.ToolInput).Command ?? message.ToolInput ?? string.Empty);
			case ToolKind.Edit or ToolKind.Write:
				return DescribeFiles(FindEditedPaths(name, message.ToolInput)) ?? EditingFiles;
			case ToolKind.Read or ToolKind.List or ToolKind.Search or ToolKind.FindFiles:
				return Exploring;
			case ToolKind.Web:
				return ("Researching online…", "globe");
			case ToolKind.Agent:
				return ("Handing work to a helper agent…", "diagram-3");
			case ToolKind.Todo:
				return ("Planning the next steps…", "list-check");
			case ToolKind.Skill:
				return ("Using a skill…", "stars");
		}

		// OpenCode 2 calls MCP tools, and from 2.7 fetches pages, in a script it passes to "execute".
		var script = name.Equals("execute", StringComparison.OrdinalIgnoreCase) ? message.ToolInput ?? string.Empty : string.Empty;
		if (name.Contains("browser", StringComparison.OrdinalIgnoreCase)
			|| name.Contains("playwright", StringComparison.OrdinalIgnoreCase)
			|| script.Contains("playwright", StringComparison.OrdinalIgnoreCase))
		{
			return Browser;
		}

		if (script.Contains("fetch(", StringComparison.Ordinal) && script.Contains("http", StringComparison.Ordinal))
		{
			return ("Researching online…", "globe");
		}

		return name.Equals("advisor", StringComparison.OrdinalIgnoreCase)
			? ("Asking for a second opinion…", "people")
			: ("Using tools…", "tools");
	}

	private static (string Headline, string Icon) DescribeShell(string command)
	{
		// Rules read the commands themselves; a script fed in on a here-document still says
		// which files it writes.
		var commands = HereDocument.Replace(command, match => $"<<{match.Groups["tag"].Value}{match.Groups["rest"].Value}");
		foreach (var (pattern, headline, icon) in ShellRules)
		{
			if (pattern.IsMatch(commands))
			{
				return (headline, icon);
			}
		}

		var inPlace = InPlaceEdit.IsMatch(command);
		var targets = RedirectTarget.Matches(commands).Select(match => match.Groups["target"].Value).ToList();
		var writesScratch = false;
		if (inPlace || targets.Count > 0)
		{
			// Writing only to /tmp is scaffolding for a command, not a change to the project.
			var changed = (inPlace ? FindPaths(command) : targets).Where(path => !IsScratchPath(path)).ToList();
			if (changed.Count > 0)
			{
				return DescribeFiles(changed) ?? EditingFiles;
			}

			writesScratch = true;
		}

		foreach (var (pattern, headline, icon) in LateShellRules)
		{
			if (pattern.IsMatch(commands))
			{
				return (headline, icon);
			}
		}

		return !writesScratch && ShellRead.IsMatch(commands) ? Exploring : Commands;
	}

	/// <summary>The first path that says which part of the project is changing; scratch files in /tmp don't.</summary>
	private static (string Headline, string Icon)? DescribeFiles(IEnumerable<string> paths)
	{
		foreach (var path in paths)
		{
			if (!IsScratchPath(path) && DescribePath(path.Trim('"', '\'', '`')) is { } area)
			{
				return area;
			}
		}

		return null;
	}

	private static bool IsScratchPath(string path)
		=> path.Replace('\\', '/').Trim('"', '\'', '`').StartsWith("/tmp/", StringComparison.Ordinal);

	/// <summary>Which part of a project a file belongs to, from its folders, name and extension.</summary>
	public static (string Headline, string Icon)? DescribePath(string path)
	{
		var segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
		if (segments.Length == 0)
		{
			return null;
		}

		var fileName = segments[^1];
		var folders = segments[..^1];
		var extension = Path.GetExtension(fileName);

		if (folders.Any(folder => TestDirectories.Contains(folder)
				|| folder.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
				|| folder.EndsWith(".Test", StringComparison.OrdinalIgnoreCase))
			|| IsTestFileName(fileName))
		{
			return WritingTests;
		}

		if (folders.Any(folder => folder.Equals("migrations", StringComparison.OrdinalIgnoreCase)))
		{
			return Database;
		}

		if (DependencyFiles.Contains(fileName) || ProjectFileExtensions.Contains(extension))
		{
			return Dependencies;
		}

		if (DocExtensions.Contains(extension))
		{
			return Docs;
		}

		if (FrontEndExtensions.Contains(extension)
			|| fileName.EndsWith(".razor.cs", StringComparison.OrdinalIgnoreCase)
			|| ((CodeExtensions.Contains(extension) || ConfigurationExtensions.Contains(extension))
				&& folders.Any(folder => FrontEndDirectories.Contains(folder))))
		{
			return FrontEnd;
		}

		if (ConfigurationExtensions.Contains(extension) || fileName.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase))
		{
			return Configuration;
		}

		return CodeExtensions.Contains(extension) ? BackEnd : null;
	}

	private static bool IsTestFileName(string fileName)
	{
		var stem = Path.GetFileNameWithoutExtension(fileName);
		return stem.EndsWith("Tests", StringComparison.Ordinal)
			|| stem.EndsWith("Test", StringComparison.Ordinal)
			|| stem.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
			|| stem.EndsWith(".spec", StringComparison.OrdinalIgnoreCase)
			|| stem.EndsWith("_test", StringComparison.OrdinalIgnoreCase)
			|| stem.StartsWith("test_", StringComparison.OrdinalIgnoreCase);
	}

	private static IEnumerable<string> FindEditedPaths(string toolName, string? toolInput)
	{
		if (string.IsNullOrWhiteSpace(toolInput))
		{
			yield break;
		}

		var input = toolInput.Trim();
		if (input.StartsWith('{'))
		{
			string? named = null;
			try
			{
				using var document = JsonDocument.Parse(input);
				if (document.RootElement.ValueKind == JsonValueKind.Object)
				{
					foreach (var key in PathKeys)
					{
						if (document.RootElement.TryGetProperty(key, out var value)
							&& value.ValueKind == JsonValueKind.String
							&& !string.IsNullOrWhiteSpace(value.GetString()))
						{
							named = value.GetString();
							break;
						}
					}
				}
			}
			catch (JsonException)
			{
			}

			if (named != null)
			{
				yield return named;
				yield break;
			}
		}

		// A patch names its files on "*** Update File:" lines, whatever else it mentions.
		foreach (Match match in PatchFile.Matches(input))
		{
			yield return match.Groups[1].Value;
		}

		foreach (var path in FindPaths(input))
		{
			yield return path;
		}
	}

	private static IEnumerable<string> FindPaths(string text)
		=> PathCandidate.Matches(text).Select(match => match.Value);

	/// <summary>Messages of the current run that say something, each with a key that survives a rebuild of the transcript.</summary>
	private static List<(JobMessage Message, string Key)> SelectRun(IReadOnlyList<JobMessage> messages, DateTime? runStartedAt)
	{
		var run = new List<(JobMessage, string)>();
		var lastTicks = long.MinValue;
		var sameTicks = 0;
		foreach (var message in messages)
		{
			// Saved messages from before the run are earlier runs'. Those built from live output
			// (no id yet) are this run's whatever their clock says.
			if (runStartedAt is { } started && message.Id != Guid.Empty && message.CreatedAt < started)
			{
				continue;
			}

			var isToolCall = message.Role == MessageRole.ToolUse && !string.IsNullOrWhiteSpace(message.ToolName);
			var isAgentText = message.Role == MessageRole.Assistant && !string.IsNullOrWhiteSpace(message.Content);
			if (!isToolCall && !isAgentText)
			{
				continue;
			}

			// Live messages have no ids; several parsed from one output line share its timestamp.
			var ticks = message.CreatedAt.Ticks;
			sameTicks = ticks == lastTicks ? sameTicks + 1 : 0;
			lastTicks = ticks;
			run.Add((message, $"{ticks}-{sameTicks}"));
		}

		return run;
	}

	private static JobActivityLine? ToLine(JobMessage message, string key)
	{
		if (message.Role == MessageRole.Assistant)
		{
			var text = FirstLine(message.Content);
			return text == null
				? null
				: new JobActivityLine(key, message.DisplayVariant == MessageDisplayVariant.Thinking ? "lightbulb" : "chat-left-text", text);
		}

		var name = message.ToolName!.Trim();
		var view = ToolCallFormatter.Format(name, message.ToolInput);
		var shortName = ShortToolName(name);
		string? description;
		if (view.Command != null)
		{
			// A shell call titles itself with the agent's description of it when there is one.
			description = string.Equals(view.Title, name, StringComparison.Ordinal) ? FirstLine(view.Command) : view.Title;
		}
		else if (!string.Equals(view.Title, name, StringComparison.Ordinal))
		{
			description = view.Title;
		}
		else
		{
			description = view.Preview is { } preview ? $"{shortName} {preview}" : shortName;
		}

		return new JobActivityLine(key, view.Icon, Shorten(description ?? shortName));
	}

	// An MCP tool's full name repeats its server's: mcp__playwright__browser_navigate.
	private static string ShortToolName(string name)
	{
		var separator = name.LastIndexOf("__", StringComparison.Ordinal);
		return name.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase) && separator > 4
			? name[(separator + 2)..]
			: name;
	}

	private static string? FirstLine(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		foreach (var rawLine in text.Split('\n'))
		{
			var line = rawLine.Trim().TrimStart('#', '>', '*', '-', ' ').Trim();
			if (line.Length > 0)
			{
				return Shorten(line);
			}
		}

		return null;
	}

	private static string Shorten(string text)
		=> text.Length <= MaxLineLength ? text : text[..(MaxLineLength - 1)].TrimEnd() + "…";

	/// <summary>A server note fit to stand as the headline before the agent has said anything.</summary>
	private static string? ServerNote(string? activity)
	{
		if (string.IsNullOrWhiteSpace(activity) || IsGenericActivity(activity))
		{
			return null;
		}

		var note = activity.Trim();
		return note.EndsWith("...", StringComparison.Ordinal) ? note[..^3].TrimEnd() + "…" : note;
	}

	/// <summary>
	/// A server note that arrived well after the agent's last message: the job has moved into a
	/// phase of the server's (checking the build, landing a team member's work). Notes that echo
	/// the agent, which a checkpoint re-saves with a fresh time, or name a step it has started are
	/// left to the transcript and the progress bar.
	/// </summary>
	private static string? ServerPhase(string? activity, DateTime? lastActivityAt, List<(JobMessage Message, string Key)> run)
	{
		if (lastActivityAt is not { } at
			|| at - run[^1].Message.CreatedAt <= ServerPhaseLead
			|| ServerNote(activity) is not { } note
			|| StepActivity.IsMatch(note))
		{
			return null;
		}

		var said = CollapseWhitespace(note.TrimEnd('…', '.', ' '));
		var echoesTheAgent = run.Any(entry => entry.Message.Role == MessageRole.Assistant
			&& CollapseWhitespace(entry.Message.Content).Contains(said, StringComparison.Ordinal));
		return echoesTheAgent ? null : note;
	}

	private static string CollapseWhitespace(string text)
		=> string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

	/// <summary>Notes the server writes while the agent works, which say less than the transcript does.</summary>
	private static bool IsGenericActivity(string activity)
	{
		var text = activity.Trim();
		return text.StartsWith("Running", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Waiting for CLI", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Processing", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Working", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Thinking", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Initializing", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Connected", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Session complete", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Suggestion received", StringComparison.OrdinalIgnoreCase)
			|| text.Contains("error", StringComparison.OrdinalIgnoreCase)
			|| text.StartsWith("Warning", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>A team job's plan: steps done out of those being built.</summary>
	private static JobActivityProgress? FromSteps(IReadOnlyList<JobStep>? steps)
	{
		if (steps == null)
		{
			return null;
		}

		var counted = steps.Where(step => step.Status is not (JobStepStatus.Skipped or JobStepStatus.Earlier)).ToList();
		if (counted.Count < MinimumPlanSize)
		{
			return null;
		}

		var done = counted.Count(step => step.Status == JobStepStatus.Done);
		var running = counted.FirstOrDefault(step => step.Status == JobStepStatus.Running);
		return new JobActivityProgress(
			done,
			counted.Count,
			running?.Title,
			running != null && done < counted.Count ? $"Step {done + 1} of {counted.Count}" : $"{done} of {counted.Count} done");
	}

	/// <summary>The agent's own to-do list, from the last time it wrote one: its estimate of how far it has got.</summary>
	private static JobActivityProgress? FromTodoList(List<(JobMessage Message, string Key)> run)
	{
		for (var index = run.Count - 1; index >= 0; index--)
		{
			var message = run[index].Message;
			if (message.Role == MessageRole.ToolUse
				&& !string.IsNullOrWhiteSpace(message.ToolName)
				&& ToolCallFormatter.Classify(message.ToolName.Trim()) == ToolKind.Todo)
			{
				return ParseTodoList(message.ToolInput);
			}
		}

		return null;
	}

	/// <summary>Reads a to-do list as an array of items with a status, or as a Markdown checklist.</summary>
	public static JobActivityProgress? ParseTodoList(string? toolInput)
	{
		if (string.IsNullOrWhiteSpace(toolInput))
		{
			return null;
		}

		var items = new List<(string Text, bool Done, bool Active)>();
		var input = toolInput.Trim();
		string? checklist = input;
		if (input.StartsWith('{') || input.StartsWith('['))
		{
			checklist = null;
			try
			{
				using var document = JsonDocument.Parse(input);
				var root = document.RootElement;
				var todos = root.ValueKind == JsonValueKind.Array ? root
					: root.ValueKind == JsonValueKind.Object && root.TryGetProperty("todos", out var property) ? property
					: default;

				if (todos.ValueKind == JsonValueKind.Array)
				{
					foreach (var item in todos.EnumerateArray())
					{
						if (ReadTodoItem(item) is { } todo)
						{
							items.Add(todo);
						}
					}
				}
				else if (todos.ValueKind == JsonValueKind.String)
				{
					checklist = todos.GetString();
				}
			}
			catch (JsonException)
			{
				return null;
			}
		}

		if (checklist != null)
		{
			foreach (Match match in ChecklistItem.Matches(checklist))
			{
				var mark = match.Groups[1].Value;
				if (mark == "-")
				{
					continue;
				}

				items.Add((match.Groups[2].Value, mark is "x" or "X", mark == "~"));
			}
		}

		if (items.Count < MinimumPlanSize)
		{
			return null;
		}

		var done = items.Count(item => item.Done);
		var current = items.FirstOrDefault(item => item.Active).Text
			?? items.FirstOrDefault(item => !item.Done).Text;
		return new JobActivityProgress(done, items.Count, current, $"{done} of {items.Count} done");
	}

	private static (string Text, bool Done, bool Active)? ReadTodoItem(JsonElement item)
	{
		if (item.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		var status = ReadString(item, "status")?.ToLowerInvariant();
		if (status is "cancelled" or "canceled" or "skipped")
		{
			return null;
		}

		var active = status is "in_progress" or "in-progress" or "active" or "running";
		var text = (active ? ReadString(item, "activeForm") : null)
			?? ReadString(item, "content")
			?? ReadString(item, "title")
			?? ReadString(item, "text")
			?? ReadString(item, "description");
		if (text == null)
		{
			return null;
		}

		return (Shorten(text), status is "completed" or "complete" or "done", active);
	}

	private static string? ReadString(JsonElement item, string key)
		=> item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
			? value.GetString()!.Trim()
			: null;
}

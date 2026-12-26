using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Providers;

/// <summary>
/// A notice a provider CLI gave about itself during a run.
/// </summary>
/// <param name="Kind">What sort of notice it is.</param>
/// <param name="Message">The notice in the CLI's own words, trimmed to <see cref="ProviderNotice.MessageMaxLength"/>.</param>
/// <param name="Source">Where it came from: <c>stderr</c> or the stream event that carried it.</param>
public sealed record HarnessNotice(ProviderNoticeKind Kind, string Message, string Source)
{
	public string Fingerprint => HarnessNoticeScanner.Fingerprint(Kind, Message);
}

/// <summary>
/// Watches one run's raw CLI output for the CLI talking about itself: features it is retiring and
/// options it refuses. Provider CLIs change between releases and announce it in passing (a
/// stderr line, a new kind of stream event) while the run carries on, so nothing else would notice
/// until the feature is gone and jobs start failing.
///
/// Only the harness's own channels are read: stderr and stream events that carry no model or tool
/// text. Assistant messages, tool results and plain stdout are the agent's work, and routinely
/// mention deprecations in the code it is changing. Thread-safe; stdout and stderr arrive on
/// separate threads.
/// </summary>
public sealed partial class HarnessNoticeScanner
{
	/// <summary>A CLI that prints a notice for every request shouldn't fill the table.</summary>
	public const int MaxNoticesPerRun = 20;

	/// <summary>Notices are short events. Longer lines are tool output or transcripts, so they aren't parsed.</summary>
	private const int MaxEventLength = 16 * 1024;

	/// <summary>
	/// Claude Code <c>system</c> events whose text is model, tool, hook or user content, or that
	/// carry no text. Anything else under <c>system</c> is read for notices, so a notice type
	/// added in a later release is caught without a code change.
	/// </summary>
	private static readonly HashSet<string> ClaudeContentSystemSubtypes = new(StringComparer.Ordinal)
	{
		"init", "commands_changed", "thinking_tokens", "status", "compact_boundary", "api_retry",
		"task_started", "task_progress", "task_notification", "task_updated", "background_tasks_changed",
		"session_title_changed", "local_command_output", "hook_started", "hook_progress", "hook_response",
		"memory_recall", "files_persisted", "vcs_state_changed", "code_change_published", "elicitation_complete",
		"away_summary", "turn_duration"
	};

	/// <summary>Claude Code top-level events that are the conversation itself or bookkeeping.</summary>
	private static readonly HashSet<string> ClaudeContentTypes = new(StringComparer.Ordinal)
	{
		"assistant", "user", "result", "stream_event", "tool_progress", "tool_use_summary", "prompt_suggestion",
		"rate_limit_event", "keep_alive", "control_request", "control_response", "control_cancel_request", "auth_status"
	};

	/// <summary>Copilot event families that carry the conversation: what the model, tools and user said.</summary>
	private static readonly string[] CopilotContentPrefixes =
	[
		"assistant.", "tool.", "user.", "subagent.", "skill.", "hook.", "permission.", "elicitation.", "external_tool."
	];

	/// <summary>Copilot's older un-dotted output types that carry the model's text.</summary>
	private static readonly HashSet<string> CopilotContentTypes = new(StringComparer.Ordinal)
	{
		"message", "response", "assistant", "user", "suggestion", "result", "done", "complete", "usage", "metrics", "stats"
	};

	/// <summary>OpenCode part events: the model's text, reasoning and tool calls.</summary>
	private static readonly HashSet<string> OpenCodeContentTypes = new(StringComparer.Ordinal)
	{
		"text", "reasoning", "tool_use", "step_start", "step_finish"
	};

	/// <summary>
	/// Fields that hold a human-readable notice in the events of all three CLIs. Claude Code's own
	/// system entries keep their text in <c>content</c>.
	/// </summary>
	private static readonly string[] MessageFields = ["message", "text", "content", "notice", "warning", "tip"];

	private readonly ProviderType _providerType;
	private readonly object _lock = new();
	private readonly Dictionary<string, HarnessNotice> _notices = new(StringComparer.Ordinal);

	public HarnessNoticeScanner(ProviderType providerType)
	{
		_providerType = providerType;
	}

	/// <summary>The CLI version the run reported about itself, when its output carries one.</summary>
	public string? CliVersion { get; private set; }

	/// <summary>Notices found so far, once each.</summary>
	public IReadOnlyList<HarnessNotice> Notices
	{
		get
		{
			lock (_lock)
			{
				return _notices.Values.ToList();
			}
		}
	}

	/// <summary>
	/// Reads one output line. Returns the notice when the line carried a new one.
	/// </summary>
	/// <param name="line">The raw line as the CLI printed it.</param>
	/// <param name="isErrorOutput">True for stderr.</param>
	public HarnessNotice? Scan(string? line, bool isErrorOutput)
	{
		if (string.IsNullOrWhiteSpace(line))
		{
			return null;
		}

		var trimmed = line.Trim();
		if (trimmed.StartsWith('{'))
		{
			return trimmed.Length <= MaxEventLength ? Add(ScanEvent(trimmed)) : null;
		}

		// Plain stdout is the agent's own answer in text output modes.
		return isErrorOutput ? Add(Detect(trimmed, "stderr", allowRejectedOption: true)) : null;
	}

	/// <summary>
	/// Classifies text the CLI said about itself. Returns null when it isn't a notice.
	/// </summary>
	/// <param name="allowRejectedOption">
	/// True only for stderr, where the CLI's argument parser reports options it refused.
	/// </param>
	public static HarnessNotice? Detect(string? text, string source, bool allowRejectedOption)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		var cleaned = AnsiEscapePattern().Replace(text, string.Empty).Trim();

		// Node.js runtime warnings ("[DEP0040] DeprecationWarning: The `punycode` module...")
		// concern the CLI's own dependencies; nothing a VibeSwarm user can act on.
		if (NodeRuntimeWarningPattern().IsMatch(cleaned))
		{
			return null;
		}

		if (allowRejectedOption && RejectedOptionPattern().IsMatch(cleaned))
		{
			return new HarnessNotice(ProviderNoticeKind.RejectedOption, Clip(cleaned), source);
		}

		return DeprecationPattern().IsMatch(cleaned)
			? new HarnessNotice(ProviderNoticeKind.Deprecation, Clip(cleaned), source)
			: null;
	}

	/// <summary>
	/// Identifies a notice across runs and releases. Case, spacing and digits are ignored, so a
	/// notice that names a date, a count or a version is still the same notice.
	/// </summary>
	public static string Fingerprint(ProviderNoticeKind kind, string message)
	{
		var normalized = DigitsPattern().Replace(message.ToLowerInvariant(), "#");
		normalized = WhitespacePattern().Replace(normalized, " ").Trim();
		var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{(int)kind}:{normalized}"));
		return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
	}

	private HarnessNotice? Add(HarnessNotice? notice)
	{
		if (notice == null)
		{
			return null;
		}

		lock (_lock)
		{
			if (_notices.Count >= MaxNoticesPerRun)
			{
				return null;
			}

			return _notices.TryAdd(notice.Fingerprint, notice) ? notice : null;
		}
	}

	private HarnessNotice? ScanEvent(string json)
	{
		try
		{
			using var document = JsonDocument.Parse(json);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return null;
			}

			var type = ReadString(root, "type");
			if (string.IsNullOrEmpty(type))
			{
				return null;
			}

			var source = _providerType switch
			{
				ProviderType.Claude => ClaudeNoticeSource(root, type),
				ProviderType.Copilot => CopilotNoticeSource(root, type),
				ProviderType.OpenCode => OpenCodeContentTypes.Contains(type) ? null : type,
				_ => null
			};

			return source == null ? null : DetectInEvent(root, source);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private string? ClaudeNoticeSource(JsonElement root, string type)
	{
		if (type == "system")
		{
			var subtype = ReadString(root, "subtype") ?? string.Empty;
			if (subtype == "init" && ReadString(root, "claude_code_version") is { Length: > 0 } version)
			{
				CliVersion = version;
			}

			return ClaudeContentSystemSubtypes.Contains(subtype) ? null : $"system/{subtype}";
		}

		return ClaudeContentTypes.Contains(type) ? null : type;
	}

	private string? CopilotNoticeSource(JsonElement root, string type)
	{
		if (type == "session.start"
			&& root.TryGetProperty("data", out var data)
			&& data.ValueKind == JsonValueKind.Object
			&& ReadString(data, "copilotVersion") is { Length: > 0 } version)
		{
			CliVersion = version;
			return null;
		}

		if (CopilotContentTypes.Contains(type)
			|| CopilotContentPrefixes.Any(prefix => type.StartsWith(prefix, StringComparison.Ordinal)))
		{
			return null;
		}

		return type;
	}

	/// <summary>
	/// Reads the notice fields of an event: at the top level, and in the <c>data</c> (Copilot) and
	/// <c>error</c> (OpenCode) objects.
	/// </summary>
	private static HarnessNotice? DetectInEvent(JsonElement root, string source)
	{
		foreach (var container in NoticeContainers(root))
		{
			foreach (var field in MessageFields)
			{
				if (Detect(ReadString(container, field), source, allowRejectedOption: false) is { } notice)
				{
					return notice;
				}
			}
		}

		return null;
	}

	private static IEnumerable<JsonElement> NoticeContainers(JsonElement root)
	{
		yield return root;
		foreach (var name in new[] { "data", "error" })
		{
			if (root.TryGetProperty(name, out var nested) && nested.ValueKind == JsonValueKind.Object)
			{
				yield return nested;
			}
		}
	}

	private static string? ReadString(JsonElement element, string propertyName)
		=> element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;

	private static string Clip(string text)
		=> text.Length <= ProviderNotice.MessageMaxLength ? text : text[..(ProviderNotice.MessageMaxLength - 1)] + "…";

	/// <summary>
	/// Wording CLIs use when a feature is going away: "is deprecated", "will be removed",
	/// "turns off on", "no longer supported", "no longer consults", "has closed", "sunset".
	/// </summary>
	[GeneratedRegex(
		@"\b(?:is|are|was|were|now|being|been|feature|option|flag|setting|command)\s+deprecated\b"
		+ @"|^deprecat(?:ed|ion)\b"
		+ @"|\bdeprecation\s+(?:notice|warning)\b"
		+ @"|\b(?:is|are|being)\s+(?:retired|retiring|phased\s+out|going\s+away)\b"
		+ @"|\bwill\s+(?:be\s+)?(?:removed|retired|discontinued|disabled|turned\s+off|shut\s+down|stop\s+working|no\s+longer\s+work)"
		+ @"|\b(?:turns?|shuts?)\s+off\s+on\b"
		+ @"|\bno\s+longer\s+(?:be\s+)?(?:supported|available|accepted|works?|consults?)\b"
		+ @"|\b(?:has|have)\s+(?:closed|been\s+(?:removed|retired|discontinued|shut\s+down))\b"
		+ @"|\bcloses\s+(?:by|on)\b"
		+ @"|\bsunset(?:s|ting)?\b"
		+ @"|\bend[\s-]of[\s-]life\b",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex DeprecationPattern();

	/// <summary>
	/// What the CLIs' argument parsers print for an option they refuse: Claude Code 2.1.353 ("error:
	/// unknown option '--x'", "argument 'y' is invalid") and Copilot 1.0.129 ("unexpected argument
	/// '--x' found"). OpenCode 1.19.6 prints only its help and exits 1, so its refusals aren't caught.
	/// </summary>
	[GeneratedRegex(
		@"\b(?:unknown|unrecognized|unrecognised|unexpected|unsupported)\s+(?:option|flag|argument|arguments)\b"
		+ @"|\boption\s+'[^']+'\s+argument\s+'[^']*'\s+is\s+invalid\b",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex RejectedOptionPattern();

	[GeneratedRegex(@"\[DEP\d+\]|\bDeprecationWarning\b|^\(node:\d+\)", RegexOptions.CultureInvariant)]
	private static partial Regex NodeRuntimeWarningPattern();

	[GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
	private static partial Regex AnsiEscapePattern();

	[GeneratedRegex(@"\d+")]
	private static partial Regex DigitsPattern();

	[GeneratedRegex(@"\s+")]
	private static partial Regex WhitespacePattern();
}

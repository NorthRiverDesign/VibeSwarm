using System.Text.RegularExpressions;

namespace VibeSwarm.Shared.Providers;

/// <summary>
/// The CLI release each provider integration was built and verified against.
///
/// Provider CLIs move fast and their flags, output shapes, and limit reporting change
/// between releases. Every version gate in the provider implementations
/// (<c>ClaudeProvider</c>, <c>CopilotProvider</c>, <c>OpenCodeProvider</c>) is a minimum;
/// this type records the upper bound — the release the behaviour was actually observed on.
///
/// When re-verifying against a newer CLI, update <see cref="LastReviewed"/> and the
/// matching <see cref="ProviderVersionTarget.VerifiedAgainst"/> so the gap between
/// "what we tested" and "what is installed" stays visible.
/// </summary>
public static partial class ProviderVersionReference
{
	/// <summary>
	/// Date the provider integrations were last checked against live CLI releases.
	/// </summary>
	public static readonly DateOnly LastReviewed = new(2027, 1, 2);

	private static readonly Dictionary<ProviderType, ProviderVersionTarget> Targets = new()
	{
		[ProviderType.Claude] = new ProviderVersionTarget(
			ProviderType.Claude,
			Executable: "claude",
			VerifiedAgainst: new Version(2, 1, 358),
			MinimumSupported: new Version(2, 0, 0),
			DocumentationUrl: "https://code.claude.com/docs/en/cli-reference",
			Notes: "Usage limits arrive as 'rate_limit_event' stream-json messages carrying "
				+ "five_hour and seven_day windows. Effort levels are low/medium/high/xhigh/max; "
				+ "'standard' is ignored with a warning, not aliased. --bare never reads the OAuth "
				+ "login, so it needs an API key. Since 2.1.267 a resumed conversation reuses the "
				+ "system prompt recorded on its first run unless --system-prompt-snapshot off is passed. "
				+ "Model aliases (sonnet, opus, haiku, fable) follow the newest model of each line. "
				+ "The hidden --advisor <model> flag (2.1.232+) turns on the server-side advisor tool, "
				+ "skipped when weaker than the main model; CLAUDE_CODE_DISABLE_ADVISOR_TOOL=1 turns it off. "
				+ "Rate-limit windows can also name seven_day_opus and seven_day_sonnet. The prompt goes "
				+ "right after -p: before 2.1.326 a prompt after a list option such as --add-dir was dropped. "
				+ "Since 2.1.330 'claude auth login' prints a short https://claude.ai/oauth/authorize?<token> "
				+ "link (CLAUDE_CODE_FULL_SIGN_IN_LINK=1 restores the long one), and since 2.1.332 a login "
				+ "it can't save exits 1 instead of reporting success. 2.1.336 adds 'keep_alive' lines to the "
				+ "stream-json output (UnknownStreamEventTests pins that unknown types are ignored) and ends background commands "
				+ "once the host is gone. 2.1.336 stops the launch on some --tools/--allowedTools lists given "
				+ "as several values (repeating --tools still launches on 2.1.337), so --tools takes one comma-separated value. "
				+ "2.1.337 ends -p runs with is_error true and exit 1 when auto mode couldn't check an action "
				+ "(CLAUDE_CODE_DISABLE_UNCHECKED_ACTIONS_ERROR=1 opts out). Jobs run bypassPermissions (nothing sets "
				+ "another mode), so it doesn't arise; the result's is_error branch would report it as a system error. "
				+ "Since 2.1.341 'claude -p' won't resume a session begun on another sign-in or API key "
				+ "('Nothing was sent: the profile in use is now signed in to a different ... account'); jobs set "
				+ "CLAUDE_CODE_DISABLE_ACCOUNT_DIALOG=1 (older CLIs ignore it) so follow-ups and steering continue on "
				+ "the current sign-in. 2.1.346's binary still carries every flag VibeSwarm passes (a job launched "
				+ "on it with --effort, --mcp-config, --strict-mcp-config and --exclude-dynamic-system-prompt-sections), "
				+ "and its -p exits 1 when a skill or custom command can't build its prompt. -p never asks for "
				+ "workspace trust: in a folder without a record it ignores git-tracked .claude settings and keeps hooks "
				+ "and project settings env off, and a trusted parent folder doesn't count. Jobs set "
				+ "projects[<real git root>].hasTrustDialogAccepted in ~/.claude.json (linked worktrees use the main "
				+ "checkout) under the CLI's own .claude.json.lock directory (ClaudeWorkspaceTrust). "
				+ "2.1.353 shows 'Advisor is deprecated and turns off on January 5' once per config: the first -p run "
				+ "with --advisor prints it as a system/informational stream-json event (tag advisor_deprecated), which "
				+ "HarnessNoticeScanner records, then files 'advisor-deprecated-2027-01-05-unattended' in ~/.claude.json "
				+ "seenNotifications, which ProviderNoticeService reads, and later runs stay quiet. 2.1.353's binary "
				+ "holds every flag VibeSwarm passes, and bogus-model -p launches accept all but --from-pr and the init "
				+ "modes, which weren't launched. 2.1.348 also stops -p before a Claude plan's session continues on a Console API key and names "
				+ "only --allow-account-switch (2.1.341+) or --fork-session as the way on, so resumed and continued runs "
				+ "pass --allow-account-switch. 2.1.348's CLAUDE_CODE_RESTORE_CONFIG_FROM_BACKUP=1, which jobs set, makes "
				+ "-p restore a damaged ~/.claude.json from its newest backup instead of exiting 1 ('Configuration error "
				+ "... JSON Parse error'). Since 2.1.347 a set CLAUDE_CONFIG_DIR stops ~/.claude instructions loading "
				+ "(jobs don't set it). 2.1.353 adds earlier_results to --output-format json; jobs use stream-json. "
				+ "2.1.354 points opus and sonnet at claude-opus-5-6 and claude-sonnet-5-6 (same prices as 5.5), and both "
				+ "start at medium effort when no --effort is passed; Opus 5.6 needs 30-day data retention. 2.1.358 launches "
				+ "with every flag VibeSwarm passes, --from-pr and --init included (run against a local stand-in for the "
				+ "Messages API). With the clock moved, it stops sending the advisor tool during January 5, 2027 (UTC): "
				+ "--advisor still launches and prints 'Claude no longer consults your advisor model', so jobs drop the flag "
				+ "from January 6. --bare runs can print a system/ui_invalidate event (no text; ignored)."),

		[ProviderType.Copilot] = new ProviderVersionTarget(
			ProviderType.Copilot,
			Executable: "copilot",
			VerifiedAgainst: new Version(1, 0, 129),
			MinimumSupported: new Version(1, 0, 0),
			DocumentationUrl: "https://docs.github.com/en/copilot/how-tos/copilot-cli",
			Notes: "Billing is moving from premium requests to GitHub AI Credits (--max-ai-credits). "
				+ "--usage-output-file writes end-of-session usage as JSON. --output-format json "
				+ "emits SDK session events (assistant.message, tool.execution_start, ...) with a "
				+ "'data' payload. Effort levels widened to none/minimal/low/medium/high/xhigh/max. "
				+ "--alt-screen was removed in 1.0.8. A 1.0.112 run's JSON output carries session.start "
				+ "(sessionId, selectedModel), session.warning, session.mcp_server_status_changed (status "
				+ "'failed' is the only report of an MCP server that would not start) and a closing result "
				+ "record (sessionId, exitCode, usage.premiumRequests). Prompt mode skips a repository's "
				+ ".mcp.json and hooks in a folder missing from trustedFolders, and --yolo doesn't change "
				+ "that. --trust-folder (1.0.100+) refuses --session-id, --resume and --continue, so jobs "
				+ "set COPILOT_ALLOW_ALL=true, which trusts the working directory. SDK sessions use "
				+ "CreateSessionOptions.Filesystem.TrustWorkingDirectory. 1.0.117 reports SDK protocol 4, "
				+ "which GitHub.Copilot.SDK 1.0.34 (protocol 3 only) refuses and Microsoft.Copilot.SDK 2.x "
				+ "(protocol 4 only) needs, so SDK mode, the model list, the quota read and the sign-in check "
				+ "need a CLI that speaks 4. 'copilot --model <unknown>' no longer lists the allowed models; "
				+ "the SDK's model list does. Since 1.0.115 a -p run whose model answers with "
				+ "nothing exits 1, an empty --available-tools value gives the model no tools, and the "
				+ "usage file's agentMetrics are keyed by agent name with an invocationCount. 1.0.117's "
				+ "session events add session.sandbox_state_changed and session.sensitivity_label_observation, "
				+ "and its closing result record can carry outcome 'blocked' with a blocker. 1.0.121 keeps "
				+ "every flag VibeSwarm emits, adds session.feedback_nudge (ignored) and the repeatable "
				+ "--extension-preload and --blind flags (unused), and reports SDK protocol 4 to "
				+ "Microsoft.Copilot.SDK 2.0.8. 'copilot -p' now exits 130/143 on Ctrl+C/SIGTERM at start-up "
				+ "and asks the model once for a summary when its final answer is empty. 1.0.122 removed "
				+ "--binary-version (exit 1, 'unexpected argument'), which left the version unknown and dropped every "
				+ "version-gated flag, so the version is read with --version ('GitHub Copilot CLI 1.0.125.'). 1.0.125 "
				+ "parses every other flag VibeSwarm passes, still reports SDK protocol 4 (Microsoft.Copilot.SDK 2.0.12 "
				+ "pings, reads auth, lists models and reads quota against it), and adds the experimental "
				+ "assistant.service_tier_wait, session.service_tier_changed and next_action_prediction.changed "
				+ "events (ignored) and 'copilot sessions list --json' (unused). Since 1.0.127 a -p run no longer fails "
				+ "when the model's final answer is empty after it used tools. 1.0.129 launches with every flag VibeSwarm "
				+ "passes but --agent (not launched) in both shapes (--yolo --autopilot, and --mode with --allow-all-tools "
				+ "--allow-all-paths), takes --resume, "
				+ "still honours --session-id, and reports SDK protocol 4 (Microsoft.Copilot.SDK 2.0.16 pings, reads auth, "
				+ "lists models and reads quota against 1.0.129 and 1.0.125). It adds session.escalated, "
				+ "session.escalation_reset and session.fusion_feedback_* events (no text fields; ignored), loads project "
				+ "skills from .copilot/skills/ and MCP servers from .copilot/mcp-config.json in trusted folders, and "
				+ "makes a -p run exit with an error on a malformed settings.json."),

		[ProviderType.OpenCode] = new ProviderVersionTarget(
			ProviderType.OpenCode,
			Executable: "opencode",
			VerifiedAgainst: new Version(2, 7, 0),
			MinimumSupported: new Version(1, 0, 0),
			DocumentationUrl: "https://opencode.ai/docs/cli",
			Notes: "Bring-your-own-model harness with no first-party quota. Reasoning effort maps to "
				+ "--variant on 1.x. --auto (1.17.12+) replaced --dangerously-skip-permissions, which "
				+ "stays as a hidden alias. OpenCode 2 (npm @opencode/cli, version output "
				+ "'opencode v2.x') rejects --variant and --dir: the variant goes on the model as "
				+ "provider/model#variant, and --standalone keeps run off the shared background "
				+ "service. It reads auth.json only once, so the API key also goes in OPENCODE_API_KEY. "
				+ "Jobs run with --format json: both majors emit {type, sessionID, part} events (text, "
				+ "reasoning, tool_use, step_start, step_finish, error), the only output carrying the "
				+ "session ID and token/cost totals. 2.2 adds retry and background_wait events (fields at "
				+ "the top level), and run now waits for background shells and subagents before it exits. "
				+ "2.4 keeps run's flags and events; a model it can't route ends the run with "
				+ "{type: error, error: {type: provider.no-route, message}}. It renamed the "
				+ "experimental_image_generate tool to generate_image, and its own GitHub Copilot provider "
				+ "no longer reads GITHUB_TOKEN (COPILOT_GITHUB_TOKEN or OAuth instead). "
				+ "2.4.5 keeps run's flags and adds --archived (a session that stays out of session lists; "
				+ "unused) and, with no model named and none configured, runs on the most recent session's "
				+ "model. Since 2.4.3 run uses the process's working directory, not PWD. "
				+ "2.5.1 keeps run's flags, and a model it can't route still ends with the same provider.no-route "
				+ "error event. 2.4.6 added the provider.go-access error type; per the 2.5.1 release notes, a Claude "
				+ "Agent plan limit now ends the run as a quota error with its reset time instead of retrying. "
				+ "2.6.4 keeps run's flags (--standalone, --format json, --model provider/model#variant, --agent, "
				+ "--title, --thinking, --auto, --file, --session with --fork, --continue all launch); a run still emits "
				+ "step_start, text and step_finish (tokens), and an unroutable model the same provider.no-route error. "
				+ "2.6.0's breaking changes are Desktop, Web UI and SDK only; it caps Claude models above 432k at 432,000 "
				+ "tokens and lets subagents nest two deep. "
				+ "2.6.7 launches with the same flags and keeps the events and the provider.no-route error; 'models "
				+ "--standalone' still lists the models, and 'run' no longer hangs on queued prompts. "
				+ "2.7.0 launches with the same flags, resumes and forks sessions, and keeps the events and the "
				+ "provider.no-route error. It drops the webfetch tool: pages are fetched with fetch() inside the execute "
				+ "tool's script, which is also how OpenCode 2 calls MCP tools. --auto approves the new opencode_api "
				+ "permission, and shells started with persistent: true still end with the --standalone server. On 2.x a "
				+ "tool's images are data URLs in state.metadata.content[] (uri), not 1.x's state.attachments[] (url). "
				+ "OPENCODE_DISABLE_PROJECT_CONFIG and OPENCODE_PURE still keep a repository's own MCP servers out. "
				+ "Neither has a 'session show' command. 1.x (latest 1.19.6, same run flags as 1.19.0) "
				+ "stays supported. Metering depends entirely on the configured "
				+ "model provider, so locally hosted open-source models are unmetered."),
	};

	/// <summary>
	/// The verified release target for a provider type.
	/// </summary>
	public static ProviderVersionTarget For(ProviderType providerType)
		=> Targets.TryGetValue(providerType, out var target)
			? target
			: throw new ArgumentOutOfRangeException(nameof(providerType), providerType, "No version reference recorded for this provider.");

	public static bool TryGet(ProviderType providerType, out ProviderVersionTarget target)
		=> Targets.TryGetValue(providerType, out target!);

	/// <summary>
	/// All recorded targets, ordered for stable display.
	/// </summary>
	public static IReadOnlyList<ProviderVersionTarget> All
		=> Targets.Values.OrderBy(target => target.Type.ToString(), StringComparer.Ordinal).ToList();

	/// <summary>
	/// Extracts a version from a CLI's --version output.
	/// </summary>
	/// <remarks>
	/// The three CLIs format this differently — "2.1.287 (Claude Code)",
	/// "GitHub Copilot CLI 1.0.86." and a bare "1.18.31" — so this takes the first
	/// dotted numeric run anywhere in the string rather than assuming a position.
	/// </remarks>
	public static bool TryParseVersion(string? versionOutput, out Version? version)
	{
		version = null;
		if (string.IsNullOrWhiteSpace(versionOutput))
		{
			return false;
		}

		var match = VersionPattern().Match(versionOutput);
		return match.Success && Version.TryParse(match.Value, out version);
	}

	[GeneratedRegex(@"\d+\.\d+(?:\.\d+){0,2}")]
	private static partial Regex VersionPattern();

	/// <summary>
	/// Compares an installed CLI version against the recorded target.
	/// </summary>
	public static VersionSupportState Evaluate(ProviderType providerType, Version? detectedVersion)
	{
		if (detectedVersion == null || !TryGet(providerType, out var target))
		{
			return VersionSupportState.Unknown;
		}

		if (detectedVersion < target.MinimumSupported)
		{
			return VersionSupportState.Unsupported;
		}

		if (detectedVersion < target.VerifiedAgainst)
		{
			return VersionSupportState.Older;
		}

		return detectedVersion > target.VerifiedAgainst
			? VersionSupportState.Newer
			: VersionSupportState.Verified;
	}

	/// <summary>
	/// A short, user-facing explanation of an <see cref="Evaluate"/> result.
	/// </summary>
	public static string Describe(ProviderType providerType, Version? detectedVersion)
	{
		var state = Evaluate(providerType, detectedVersion);
		if (state == VersionSupportState.Unknown || !TryGet(providerType, out var target))
		{
			return "CLI version could not be determined.";
		}

		return state switch
		{
			VersionSupportState.Unsupported =>
				$"CLI {detectedVersion} is older than the minimum supported {target.MinimumSupported}. Update the CLI.",
			VersionSupportState.Older =>
				$"CLI {detectedVersion} is older than the verified {target.VerifiedAgainst}; newer features stay disabled.",
			VersionSupportState.Newer =>
				$"CLI {detectedVersion} is newer than the verified {target.VerifiedAgainst}; behaviour is unverified.",
			_ => $"CLI {detectedVersion} matches the verified release.",
		};
	}
}

/// <summary>
/// A provider CLI release that the integration was built and verified against.
/// </summary>
/// <param name="Type">Provider this target describes.</param>
/// <param name="Executable">Default executable name on PATH.</param>
/// <param name="VerifiedAgainst">Release the integration was observed working on.</param>
/// <param name="MinimumSupported">Oldest release the version gates still cover.</param>
/// <param name="DocumentationUrl">Upstream CLI reference used during verification.</param>
/// <param name="Notes">What changed upstream that this integration depends on.</param>
public sealed record ProviderVersionTarget(
	ProviderType Type,
	string Executable,
	Version VerifiedAgainst,
	Version MinimumSupported,
	string DocumentationUrl,
	string Notes);

/// <summary>
/// How an installed CLI compares to the verified release target.
/// </summary>
public enum VersionSupportState
{
	/// <summary>Version could not be detected.</summary>
	Unknown,

	/// <summary>Older than the minimum the version gates cover.</summary>
	Unsupported,

	/// <summary>Supported, but older than the verified release.</summary>
	Older,

	/// <summary>Exactly the verified release.</summary>
	Verified,

	/// <summary>Newer than the verified release; unverified but allowed.</summary>
	Newer
}

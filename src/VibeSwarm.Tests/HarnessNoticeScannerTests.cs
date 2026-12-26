using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Providers.Claude;

namespace VibeSwarm.Tests;

/// <summary>
/// The provider CLIs announce retired features and refuse options between releases while the run
/// carries on. The scanner must catch those from the harness's own channels and never from the
/// agent's work, which mentions deprecations all the time.
/// </summary>
public sealed class HarnessNoticeScannerTests
{
	[Theory]
	[InlineData(ProviderType.Claude, "error: unknown option '--advisor'")]
	[InlineData(ProviderType.Claude, "error: option '--permission-mode <mode>' argument 'nonsense' is invalid. Allowed choices are acceptEdits, auto, bypassPermissions, manual, dontAsk, plan.")]
	[InlineData(ProviderType.Copilot, "error: unexpected argument '--binary-version' found")]
	public void Stderr_OptionTheParserRefused_IsRejectedOption(ProviderType providerType, string line)
	{
		var scanner = new HarnessNoticeScanner(providerType);

		var notice = scanner.Scan(line, isErrorOutput: true);

		Assert.NotNull(notice);
		Assert.Equal(ProviderNoticeKind.RejectedOption, notice!.Kind);
		Assert.Equal("stderr", notice.Source);
		Assert.Equal(line, notice.Message);
	}

	[Fact]
	public void Stderr_DeprecationWording_IsDeprecation()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		var notice = scanner.Scan("\u001b[33mWarning: --fallback-model is deprecated and will be removed in a future release\u001b[0m", isErrorOutput: true);

		Assert.NotNull(notice);
		Assert.Equal(ProviderNoticeKind.Deprecation, notice!.Kind);
		Assert.Equal("Warning: --fallback-model is deprecated and will be removed in a future release", notice.Message);
	}

	[Theory]
	[InlineData("(node:4242) [DEP0040] DeprecationWarning: The `punycode` module is deprecated. Please use a userland alternative instead.")]
	[InlineData("Compiling 12 files")]
	[InlineData("")]
	public void Stderr_RuntimeWarningsAndChatter_AreIgnored(string line)
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		Assert.Null(scanner.Scan(line, isErrorOutput: true));
		Assert.Empty(scanner.Notices);
	}

	[Fact]
	public void PlainStdout_IsTheAgentsAnswer_AndIgnored()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Copilot);

		Assert.Null(scanner.Scan("The `request` package is deprecated, so I replaced it with fetch.", isErrorOutput: false));
	}

	[Fact]
	public void Claude_NoticeInANewSystemEvent_IsCaught()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		var notice = scanner.Scan(
			"""{"type":"system","subtype":"notification","key":"advisor-deprecated","text":"Advisor is deprecated and turns off on 2027-01-05.","session_id":"s1","uuid":"u1"}""",
			isErrorOutput: false);

		Assert.NotNull(notice);
		Assert.Equal(ProviderNoticeKind.Deprecation, notice!.Kind);
		Assert.Equal("system/notification", notice.Source);
		Assert.Equal("Advisor is deprecated and turns off on 2027-01-05.", notice.Message);
	}

	[Fact]
	public void Claude_NoticeInTheContentOfANewSystemEvent_IsCaught()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		var notice = scanner.Scan(
			"""{"type":"system","subtype":"informational","content":"Opus 4.8 fast mode is deprecated and will be removed on 2026-11-30.","level":"warning"}""",
			isErrorOutput: false);

		Assert.NotNull(notice);
		Assert.Equal("system/informational", notice!.Source);
	}

	[Fact]
	public void Claude_AdvisorNoticeAfterItsRetirement_IsCaught()
	{
		// Printed by Claude Code 2.1.358 with the clock moved past January 5, 2027.
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		var notice = scanner.Scan(
			"""{"type":"system","subtype":"informational","content":"Claude no longer consults your advisor model. Earlier sessions may keep using it until /clear or /compact.","level":"warning"}""",
			isErrorOutput: false);

		Assert.NotNull(notice);
		Assert.Equal(ProviderNoticeKind.Deprecation, notice!.Kind);
	}

	[Fact]
	public void Claude_NoticeInANewTopLevelEvent_IsCaught()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		var notice = scanner.Scan(
			"""{"type":"notice","message":"Standalone Claude Design has closed, so this server no longer works."}""",
			isErrorOutput: false);

		Assert.NotNull(notice);
		Assert.Equal("notice", notice!.Source);
	}

	[Theory]
	// The agent's words and tool output are its work, not the CLI talking.
	[InlineData("""{"type":"assistant","message":{"content":[{"type":"text","text":"This API is deprecated and will be removed."}]},"session_id":"s1"}""")]
	[InlineData("""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","content":"DEPRECATION WARNING: Sass @import rules are deprecated and will be removed in Dart Sass 3.0.0."}]}}""")]
	[InlineData("""{"type":"result","subtype":"success","result":"Replaced the deprecated API; it will be removed in v3.","session_id":"s1"}""")]
	// Skill and command descriptions, task summaries and titles are written by people and models.
	[InlineData("""{"type":"system","subtype":"init","claude_code_version":"2.1.353","skills":["legacy"],"message":"lucide-vue-next is deprecated"}""")]
	[InlineData("""{"type":"system","subtype":"commands_changed","commands":[{"name":"design-sync","description":"Standalone Claude Design has closed"}],"message":"Standalone Claude Design has closed"}""")]
	[InlineData("""{"type":"system","subtype":"task_notification","summary":"Check whether the old API is deprecated","message":"the old API is deprecated"}""")]
	[InlineData("""{"type":"system","subtype":"local_command_output","content":"This command is deprecated","message":"This command is deprecated"}""")]
	[InlineData("""{"type":"tool_progress","description":"Find deprecated calls","message":"is deprecated"}""")]
	[InlineData("""{"type":"system","subtype":"away_summary","content":"While you were away: the old client is deprecated, so I replaced it."}""")]
	public void Claude_ConversationAndContentEvents_AreIgnored(string line)
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		Assert.Null(scanner.Scan(line, isErrorOutput: false));
	}

	[Fact]
	public void Claude_InitEvent_RecordsTheCliVersion()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		scanner.Scan("""{"type":"system","subtype":"init","claude_code_version":"2.1.353","session_id":"s1"}""", isErrorOutput: false);

		Assert.Equal("2.1.353", scanner.CliVersion);
	}

	[Fact]
	public void Copilot_SessionWarningAboutARetirement_IsCaught_AndSessionStartGivesTheVersion()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Copilot);

		scanner.Scan("""{"type":"session.start","data":{"sessionId":"s1","copilotVersion":"1.0.129","selectedModel":"gpt-5"}}""", isErrorOutput: false);
		var notice = scanner.Scan(
			"""{"type":"session.warning","data":{"warningType":"subscription","message":"Premium requests are being retired; --max-premium-requests will stop working on March 1."}}""",
			isErrorOutput: false);

		Assert.Equal("1.0.129", scanner.CliVersion);
		Assert.NotNull(notice);
		Assert.Equal(ProviderNoticeKind.Deprecation, notice!.Kind);
		Assert.Equal("session.warning", notice.Source);
	}

	[Theory]
	[InlineData("""{"type":"assistant.message","data":{"content":"The old flag is deprecated."}}""")]
	[InlineData("""{"type":"tool.execution_complete","data":{"result":{"content":"warning: this is deprecated"},"message":"is deprecated"}}""")]
	[InlineData("""{"type":"session.warning","data":{"warningType":"mcp","message":"MCP server playwright failed to start."}}""")]
	public void Copilot_ContentAndUnrelatedWarnings_AreIgnored(string line)
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Copilot);

		Assert.Null(scanner.Scan(line, isErrorOutput: false));
	}

	[Fact]
	public void OpenCode_ErrorEventAboutARemovedOption_IsCaught_TextPartsAreNot()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.OpenCode);

		Assert.Null(scanner.Scan("""{"type":"text","sessionID":"s1","part":{"text":"That option is deprecated."}}""", isErrorOutput: false));
		var notice = scanner.Scan(
			"""{"type":"error","sessionID":"s1","error":{"type":"config","message":"--variant is no longer supported; put the variant on the model."}}""",
			isErrorOutput: false);

		Assert.NotNull(notice);
		Assert.Equal("error", notice!.Source);
	}

	[Fact]
	public void RepeatedNotice_IsKeptOnce_EvenWhenOnlyItsDigitsDiffer()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		Assert.NotNull(scanner.Scan("Warning: --foo is deprecated and turns off on 2027-01-05", isErrorOutput: true));
		Assert.Null(scanner.Scan("Warning: --foo is deprecated and turns off on 2027-01-05", isErrorOutput: true));
		Assert.Null(scanner.Scan("Warning: --foo is deprecated and turns off on 2027-11-25", isErrorOutput: true));

		Assert.Single(scanner.Notices);
	}

	[Fact]
	public void Notices_AreCappedPerRun()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);

		for (var i = 0; i < HarnessNoticeScanner.MaxNoticesPerRun + 5; i++)
		{
			scanner.Scan($"Warning: option{new string('x', i + 1)} is deprecated", isErrorOutput: true);
		}

		Assert.Equal(HarnessNoticeScanner.MaxNoticesPerRun, scanner.Notices.Count);
	}

	[Fact]
	public void OversizedEvent_IsNotParsed()
	{
		var scanner = new HarnessNoticeScanner(ProviderType.Claude);
		var padding = new string('x', 20_000);

		Assert.Null(scanner.Scan($$"""{"type":"system","subtype":"notification","text":"Advisor is deprecated","pad":"{{padding}}"}""", isErrorOutput: false));
	}

	[Fact]
	public void Fingerprint_IgnoresCaseSpacingAndDigits_ButNotKind()
	{
		var a = HarnessNoticeScanner.Fingerprint(ProviderNoticeKind.Deprecation, "Advisor is deprecated and turns off on 2027-01-05");
		var b = HarnessNoticeScanner.Fingerprint(ProviderNoticeKind.Deprecation, "advisor  is deprecated and turns off on 2027-02-11");
		var c = HarnessNoticeScanner.Fingerprint(ProviderNoticeKind.RejectedOption, "Advisor is deprecated and turns off on 2027-01-05");

		Assert.Equal(a, b);
		Assert.NotEqual(a, c);
		Assert.True(a.Length <= ProviderNotice.FingerprintMaxLength);
	}

	[Fact]
	public void ClaudeSeenNotifications_TakesRetirementKeysOnly()
	{
		// Shape of ~/.claude.json on this host after Claude Code 2.1.353 showed the advisor notice.
		const string config = """
			{
			  "numStartups": 12,
			  "seenNotifications": {
			    "rc-active-badge": 4,
			    "advisor-deprecated-2027-01-05-unattended": 1
			  },
			  "projects": {}
			}
			""";

		var notices = ClaudeSeenNotifications.Parse(config);

		var notice = Assert.Single(notices);
		Assert.Equal(ProviderNoticeKind.Deprecation, notice.Kind);
		Assert.Equal("Claude Code notice: advisor deprecated (2027-01-05)", notice.Message);
		Assert.Equal(ClaudeSeenNotifications.Source, notice.Source);
	}

	[Theory]
	[InlineData("")]
	[InlineData("{not json")]
	[InlineData("""{"numStartups": 1}""")]
	[InlineData("""{"seenNotifications": ["advisor-deprecated"]}""")]
	public void ClaudeSeenNotifications_MissingOrMalformed_GivesNone(string config)
	{
		Assert.Empty(ClaudeSeenNotifications.Parse(config));
	}
}

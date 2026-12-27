using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

/// <summary>
/// Regression tests for CLI argument building in each provider.
/// These tests ensure that only supported flags are emitted per provider,
/// and that flags from one provider never leak into another.
/// </summary>
public sealed class ProviderCliArgsTests
{
    private static Provider CreateConfig(ProviderType type) => new()
    {
        Id = Guid.NewGuid(),
        Name = $"Test {type}",
        Type = type,
        ConnectionMode = ProviderConnectionMode.CLI,
        ExecutablePath = type switch
        {
            ProviderType.Claude => "claude",
            ProviderType.Copilot => "copilot",
            ProviderType.OpenCode => "opencode",
            _ => "test"
        }
    };

    // ─── Claude Provider ───────────────────────────────────────────────

    [Fact]
    public void Claude_MinimalOptions_ContainsRequiredFlags()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("do something", null);

        Assert.Contains("-p", args);
        Assert.Contains("do something", args);
        Assert.Contains("--output-format", args);
        Assert.Contains("stream-json", args);
        Assert.Contains("--verbose", args);
        Assert.Contains("--permission-mode", args);
        Assert.Contains("bypassPermissions", args);
    }

    [Fact]
    public void Claude_WithModel_AddsModelFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { Model = "opus" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--model");
        Assert.True(idx >= 0);
        Assert.Equal("opus", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithBareMode_AndSupportedVersion_AddsBareFlag()
    {
        var config = CreateConfig(ProviderType.Claude);
        config.ApiKey = "sk-ant-test";
        var provider = new ClaudeProvider(config);
        provider.CachedCliVersion = new Version(2, 1, 81);
        provider.ApplyOptions(new ExecutionOptions { UseBareMode = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--bare", args);
    }

    [Fact]
    public void Claude_WithBareMode_AndNoApiKey_OmitsBareFlag()
    {
        // --bare never reads the OAuth login, so a subscription-only provider would get
        // "Not logged in" on every run.
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")))
        {
            return;
        }

        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 287);
        provider.ApplyOptions(new ExecutionOptions { UseBareMode = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--bare", args);
    }

    [Fact]
    public void Claude_WithBareMode_AndOldVersion_OmitsBareFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 80);
        provider.ApplyOptions(new ExecutionOptions { UseBareMode = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--bare", args);
    }

    [Fact]
    public void Claude_WithSessionId_AddsResumeFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", "session-123");

        var idx = args.IndexOf("--resume");
        Assert.True(idx >= 0);
        Assert.Equal("session-123", args[idx + 1]);
        Assert.DoesNotContain("--continue", args);
    }

    [Fact]
    public void Claude_WithContinueSession_AddsContinueFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { ContinueLastSession = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--continue", args);
        Assert.DoesNotContain("--resume", args);
    }

    [Fact]
    public void Claude_WithAgent_AndSupportedVersion_AddsAgentFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 64);
        provider.ApplyOptions(new ExecutionOptions { Agent = " reviewer " });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--agent");
        Assert.True(idx >= 0);
        Assert.Equal("reviewer", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithAgent_AndOldVersion_OmitsAgentFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 63);
        provider.ApplyOptions(new ExecutionOptions { Agent = "reviewer" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--agent", args);
    }

    [Fact]
    public void Claude_WithMaxTurns_AddsMaxTurnsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { MaxTurns = 10 });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--max-turns");
        Assert.True(idx >= 0);
        Assert.Equal("10", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithSystemPrompt_AddsSystemPromptFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { SystemPrompt = "be helpful" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--system-prompt");
        Assert.True(idx >= 0);
        Assert.Equal("be helpful", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithAppendSystemPrompt_AddsAppendFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { AppendSystemPrompt = "extra rules" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--append-system-prompt");
        Assert.True(idx >= 0);
        Assert.Equal("extra rules", args[idx + 1]);
    }

    [Fact]
    public void Claude_ResumingWithAppendSystemPrompt_RendersSystemPromptFresh()
    {
        // A resumed conversation otherwise reuses the prompt recorded on its first run,
        // dropping this run's rules (prior-work restore notes, current project memory).
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 267);
        provider.ApplyOptions(new ExecutionOptions { AppendSystemPrompt = "extra rules" });

        var args = provider.BuildCliArgs("test", "session-123");

        var idx = args.IndexOf("--system-prompt-snapshot");
        Assert.True(idx >= 0);
        Assert.Equal("off", args[idx + 1]);
    }

    [Theory]
    [InlineData(267, null, "extra rules")]
    [InlineData(266, "session-123", "extra rules")]
    [InlineData(296, "session-123", null)]
    public void Claude_NewSessionOldCliOrNoSystemPrompt_KeepsRecordedSystemPrompt(int patch, string? sessionId, string? appendSystemPrompt)
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, patch);
        provider.ApplyOptions(new ExecutionOptions { AppendSystemPrompt = appendSystemPrompt });

        var args = provider.BuildCliArgs("test", sessionId);

        Assert.DoesNotContain("--system-prompt-snapshot", args);
    }

    [Fact]
    public void Claude_WithAdditionalDirectories_AddsDistinctTrimmedAddDirFlags()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions
        {
            AdditionalDirectories = [" /repo/shared ", "/repo/shared", "", "   ", "/repo/docs"]
        });

        var args = provider.BuildCliArgs("test", null);

        var indices = args.Select((a, i) => (a, i)).Where(x => x.a == "--add-dir").Select(x => x.i).ToList();
        Assert.Equal(2, indices.Count);
        Assert.Equal("/repo/shared", args[indices[0] + 1]);
        Assert.Equal("/repo/docs", args[indices[1] + 1]);
    }

    [Fact]
    public void Claude_WithAllowedTools_JoinsThemIntoOneToolsValue()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { AllowedTools = ["Read", "Write", "Bash"] });

        var args = provider.BuildCliArgs("test", null);

        // 2.1.336 stops the launch on some lists given as several values.
        var toolsIndices = args.Select((a, i) => (a, i)).Where(x => x.a == "--tools").Select(x => x.i).ToList();
        Assert.Single(toolsIndices);
        Assert.Equal("Read,Write,Bash", args[toolsIndices[0] + 1]);
    }

    [Fact]
    public void Claude_AlwaysDeniesToolsThatReachOutsideTheJob()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 289);
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);
        var denied = args.Select((arg, i) => (arg, i)).Where(x => x.arg == "--disallowed-tools").Select(x => args[x.i + 1]).ToList();

        Assert.DoesNotContain("EnterWorktree", denied);
        Assert.Contains("PushNotification", denied);
        Assert.Contains("ScheduleWakeup", denied);
        Assert.DoesNotContain("Bash", denied);
    }

    [Fact]
    public void Claude_WithDisallowedTools_AddsDisallowedToolsFlags()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 0);
        provider.ApplyOptions(new ExecutionOptions { DisallowedTools = ["Bash"] });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--disallowed-tools");
        Assert.True(idx >= 0);
        Assert.Equal("Bash", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithWorktree_AddsWorktreeFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 49);
        provider.ApplyOptions(new ExecutionOptions { UseWorktree = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--worktree", args);
    }

    [Fact]
    public void Claude_WithMcpConfig_AddsMcpConfigFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { McpConfigPath = "/tmp/mcp.json" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--mcp-config");
        Assert.True(idx >= 0);
        Assert.Equal("/tmp/mcp.json", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithReasoningEffort_AddsEffortFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 63);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "high" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--effort");
        Assert.True(idx >= 0);
        Assert.Equal("high", args[idx + 1]);
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("standard")]
    public void Claude_WithMediumOrLegacyStandardEffort_SendsMedium(string effort)
    {
        // The CLI ignores "standard" with a warning and runs at its default effort.
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 287);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = effort });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--effort");
        Assert.True(idx >= 0);
        Assert.Equal("medium", args[idx + 1]);
    }

    [Fact]
    public void Claude_SessionSummary_DoesNotPersistIntoTheJobSession()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));

        var args = provider.BuildSessionSummaryArgs("3f2b1c9e-1111-4222-8333-944445555666");

        Assert.NotNull(args);
        Assert.Contains("--resume 3f2b1c9e-1111-4222-8333-944445555666", args);
        Assert.Contains("--no-session-persistence", args);
    }

    [Fact]
    public void Claude_WithMaxReasoningEffort_AddsEffortFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 87);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "max" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--effort");
        Assert.True(idx >= 0);
        Assert.Equal("max", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithMaxBudget_AddsMaxBudgetFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 0, 28);
        provider.ApplyOptions(new ExecutionOptions { MaxBudgetUsd = 5.00m });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--max-budget-usd");
        Assert.True(idx >= 0);
        Assert.Equal("5.00", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithFromPr_AddsFromPrFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 27);
        provider.ApplyOptions(new ExecutionOptions { FromPullRequest = "42" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--from-pr");
        Assert.True(idx >= 0);
        Assert.Equal("42", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithDisallowedTools_AndOldVersion_OmitsDisallowedToolsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 0, 99);
        provider.ApplyOptions(new ExecutionOptions { DisallowedTools = ["Bash"] });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--disallowed-tools", args);
    }

    [Fact]
    public void Claude_WithWorktree_AndOldVersion_OmitsWorktreeFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 48);
        provider.ApplyOptions(new ExecutionOptions { UseWorktree = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--worktree", args);
    }

    [Fact]
    public void Claude_WithReasoningEffort_AndOldVersion_OmitsEffortFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 62);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "high" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--effort", args);
    }

    [Fact]
    public void Claude_WithMaxBudget_AndOldVersion_OmitsMaxBudgetFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 0, 27);
        provider.ApplyOptions(new ExecutionOptions { MaxBudgetUsd = 5.00m });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--max-budget-usd", args);
    }

    [Fact]
    public void Claude_WithFromPr_AndOldVersion_OmitsFromPrFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 26);
        provider.ApplyOptions(new ExecutionOptions { FromPullRequest = "42" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--from-pr", args);
    }

    [Fact]
    public void Claude_WithInitMode_AndSupportedVersion_AddsInitFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 10);
        provider.ApplyOptions(new ExecutionOptions { InitMode = "ide" });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--ide", args);
    }

    [Fact]
    public void Claude_WithInitMode_AndOldVersion_OmitsInitFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 9);
        provider.ApplyOptions(new ExecutionOptions { InitMode = "ide" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--ide", args);
    }

    [Fact]
    public void Claude_DoesNotContain_CopilotSpecificFlags()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions
        {
            Model = "opus",
            MaxTurns = 10,
            McpConfigPath = "/tmp/mcp.json"
        });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--yolo", args);
        Assert.DoesNotContain("--silent", args);
        Assert.DoesNotContain("--autopilot", args);
        Assert.DoesNotContain("--bash-env", args);
        Assert.DoesNotContain("--no-mouse", args);
        Assert.DoesNotContain("--alt-screen", args);
        Assert.DoesNotContain("--max-autopilot-continues", args);
        Assert.DoesNotContain("--reasoning-effort", args);
        Assert.DoesNotContain("--available-tools", args);
        Assert.DoesNotContain("--excluded-tools", args);
        Assert.DoesNotContain("--deny-tool", args);
        Assert.DoesNotContain("--additional-mcp-config", args);
    }

    [Fact]
    public void Claude_WithCustomPermissionMode_UsesProvidedMode()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { PermissionMode = "dontAsk" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--permission-mode");
        Assert.True(idx >= 0);
        Assert.Equal("dontAsk", args[idx + 1]);
    }

    [Fact]
    public void Claude_AlwaysSetsUnattendedHardeningEnvVars()
    {
        // DISABLE_UPDATES must be set on every Claude invocation regardless of options
        // or stall configuration.
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));

        var env = provider.BaseEnvironmentVariables;

        Assert.NotNull(env);
        Assert.Equal("1", env!["DISABLE_UPDATES"]);
    }

    [Fact]
    public void Claude_ResumesSessionsAcrossSignInChanges()
    {
        // Claude Code 2.1.341+ stops 'claude -p --resume' when the session began on another
        // sign-in or API key. Follow-ups and steering resume the stored session unattended,
        // so the job must keep the pre-2.1.341 behaviour.
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));

        Assert.Equal("1", provider.BaseEnvironmentVariables!["CLAUDE_CODE_DISABLE_ACCOUNT_DIALOG"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Claude_ResumedOrContinuedSession_AllowsAccountSwitch(bool resume)
    {
        // Since 2.1.348 'claude -p' also stops before a Claude plan's session continues on a
        // Console API key; the changelog names --allow-account-switch (2.1.341+) as the way on.
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 353);
        provider.ApplyOptions(new ExecutionOptions { ContinueLastSession = !resume });

        var args = provider.BuildCliArgs("test", resume ? "parent-session" : null);

        Assert.Contains(resume ? "--resume" : "--continue", args);
        Assert.Contains("--allow-account-switch", args);
    }

    [Fact]
    public void Claude_NewSession_OrOlderCli_OmitsAllowAccountSwitch()
    {
        var current = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        current.CachedCliVersion = new Version(2, 1, 353);
        Assert.DoesNotContain("--allow-account-switch", current.BuildCliArgs("test", null));

        var older = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        older.CachedCliVersion = new Version(2, 1, 340);
        Assert.DoesNotContain("--allow-account-switch", older.BuildCliArgs("test", "parent-session"));
        Assert.DoesNotContain("--allow-account-switch", older.BuildSessionSummaryArgs("parent-session"));
    }

    [Fact]
    public void Claude_SessionSummary_AllowsAccountSwitch_OnSupportedCli()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 341);

        Assert.Contains("--allow-account-switch", provider.BuildSessionSummaryArgs("parent-session"));
    }

    [Fact]
    public async Task Claude_SessionSummary_ReadsTheCliVersionBeforeBuildingArgs()
    {
        // ProviderService runs summaries on a fresh provider instance, whose version cache is
        // empty, so the summary itself must read the version or the gated flag never appears.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Path.Combine(Path.GetTempPath(), $"vibeswarm-claude-summary-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var argsFile = Path.Combine(directory, "args.txt");
            var executable = Path.Combine(directory, "claude");
            await File.WriteAllTextAsync(executable, $"""
                #!/bin/sh
                if [ "$1" = "--version" ]; then
                	echo "2.1.353 (Claude Code)"
                	exit 0
                fi
                echo "$@" > "{argsFile}"
                echo "Updated the provider version reference."
                """);
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var config = CreateConfig(ProviderType.Claude);
            config.ExecutablePath = executable;
            var provider = new ClaudeProvider(config);

            await provider.GetSessionSummaryAsync("3f2b1c9e-1111-4222-8333-944445555666", directory);

            var recorded = await File.ReadAllTextAsync(argsFile);
            Assert.Contains("--resume 3f2b1c9e-1111-4222-8333-944445555666", recorded);
            Assert.Contains("--allow-account-switch", recorded);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Claude_RestoresADamagedConfigFromBackup()
    {
        // Measured on 2.1.353: a truncated ~/.claude.json makes every 'claude -p' exit 1 with
        // "Configuration error ... JSON Parse error"; with this set it restores the backup and runs.
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));

        Assert.Equal("1", provider.BaseEnvironmentVariables!["CLAUDE_CODE_RESTORE_CONFIG_FROM_BACKUP"]);
    }

    [Fact]
    public void Claude_TurnsSubprocessEnvScrubbingOff_SoJobsCanActuallyWriteCode()
    {
        // Measured on Claude Code 2.1.277: with CLAUDE_CODE_SUBPROCESS_ENV_SCRUB set, the
        // CLI prints "Permission mode forced to default" and ignores the bypassPermissions
        // every unattended job runs with, so the agent can only describe changes. It is
        // pinned to "0" rather than left unset so an inherited value cannot re-enable it.
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));

        Assert.Equal("0", provider.BaseEnvironmentVariables!["CLAUDE_CODE_SUBPROCESS_ENV_SCRUB"]);
    }

    [Fact]
    public void Claude_StillRunsWithBypassPermissions_SoWritesAreNotGated()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions { PermissionMode = "bypassPermissions" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--permission-mode");
        Assert.True(idx >= 0);
        Assert.Equal("bypassPermissions", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithStallTimeout_SetsStreamIdleTimeoutEnvVar()
    {
        var config = CreateConfig(ProviderType.Claude);
        config.StallTimeoutSeconds = 600;
        var provider = new ClaudeProvider(config);

        var env = provider.BaseEnvironmentVariables;

        Assert.NotNull(env);
        Assert.Equal("600000", env!["CLAUDE_STREAM_IDLE_TIMEOUT_MS"]);
    }

    [Fact]
    public void Claude_WithoutStallTimeout_OmitsStreamIdleTimeoutEnvVar()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));

        var env = provider.BaseEnvironmentVariables;

        Assert.NotNull(env);
        Assert.False(env!.ContainsKey("CLAUDE_STREAM_IDLE_TIMEOUT_MS"));
    }

    [Fact]
    public void Claude_WithAdvisorModel_AndSupportedVersion_AddsAdvisorFlag()
    {
        var config = CreateConfig(ProviderType.Claude);
        config.AdvisorModel = " opus ";
        var provider = new ClaudeProvider(config);
        provider.CachedCliVersion = new Version(2, 1, 232);
        provider.UtcNow = () => new DateTime(2027, 1, 5, 12, 0, 0, DateTimeKind.Utc);

        var args = provider.BuildCliArgs("test", null);

        var index = args.IndexOf("--advisor");
        Assert.True(index >= 0);
        Assert.Equal("opus", args[index + 1]);
        Assert.False(provider.BaseEnvironmentVariables!.ContainsKey("CLAUDE_CODE_DISABLE_ADVISOR_TOOL"));
    }

    [Fact]
    public void Claude_WithAdvisorModel_AndOldVersion_OmitsAdvisorFlag()
    {
        var config = CreateConfig(ProviderType.Claude);
        config.AdvisorModel = "opus";
        var provider = new ClaudeProvider(config);
        provider.CachedCliVersion = new Version(2, 1, 231);

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--advisor", args);
    }

    [Fact]
    public void Claude_WithAdvisorModel_AfterClaudeCodeRetiresIt_OmitsAdvisorFlag()
    {
        // Claude Code 2.1.358 stops sending the advisor tool during January 5, 2027 (UTC).
        var config = CreateConfig(ProviderType.Claude);
        config.AdvisorModel = "opus";
        var provider = new ClaudeProvider(config);
        provider.CachedCliVersion = new Version(2, 1, 358);
        provider.UtcNow = () => new DateTime(2027, 1, 6, 0, 0, 0, DateTimeKind.Utc);

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--advisor", args);
    }

    [Fact]
    public void Claude_WithAdvisorOff_DisablesAdvisorToolWithoutFlag()
    {
        var config = CreateConfig(ProviderType.Claude);
        config.AdvisorModel = "Off";
        var provider = new ClaudeProvider(config);
        provider.CachedCliVersion = new Version(2, 1, 322);

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--advisor", args);
        Assert.Equal("1", provider.BaseEnvironmentVariables!["CLAUDE_CODE_DISABLE_ADVISOR_TOOL"]);
    }

    [Fact]
    public void Claude_WithoutAdvisorModel_LeavesAdvisorToClaudeCode()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 322);

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--advisor", args);
        Assert.False(provider.BaseEnvironmentVariables!.ContainsKey("CLAUDE_CODE_DISABLE_ADVISOR_TOOL"));
    }

    [Fact]
    public async Task Claude_ProviderInfo_OffersFableAndCurrentModels()
    {
        var config = CreateConfig(ProviderType.Claude);
        config.ConnectionMode = ProviderConnectionMode.SDK;
        var provider = new ClaudeProvider(config);

        var info = await provider.GetProviderInfoAsync();

        Assert.Contains("fable", info.AvailableModels);
        Assert.Contains("claude-fable-5-2", info.AvailableModels);
        Assert.Contains("claude-opus-5-6", info.AvailableModels);
        Assert.Contains("claude-sonnet-5-6", info.AvailableModels);
        Assert.Contains("claude-opus-5-5", info.AvailableModels);
        Assert.Contains("claude-sonnet-5-5", info.AvailableModels);
        Assert.All(info.AvailableModels, model => Assert.True(info.Pricing!.ModelMultipliers!.ContainsKey(model), model));
    }

    [Theory]
    [InlineData(null, "claude-opus-5-6")]
    [InlineData("opus", "claude-opus-5-6")]
    [InlineData("sonnet", "claude-sonnet-5-6")]
    [InlineData("anthropic/claude-opus-5-5", "claude-opus-5-5")]
    public void ClaudeSdk_ResolvesAliasesToTheNewestModelAndKeepsPinnedIds(string? model, string expected)
        => Assert.Equal(expected, ClaudeSdkProvider.ResolveModel(model));

    // ─── Copilot Provider ──────────────────────────────────────────────

	[Fact]
	public void Copilot_MinimalOptions_ContainsRequiredFlags()
	{
		var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
		provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("do something", null);

        Assert.Contains("-p", args);
        Assert.Contains("--yolo", args);
        Assert.Contains("--silent", args);
		Assert.Contains("--autopilot", args);
		Assert.Contains("--no-mouse", args);
	}

	[Fact]
	public void Copilot_WithJsonOutputSupportedVersion_AddsOutputFormatJson()
	{
		var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
		provider.CachedCliVersion = new Version(0, 0, 422);
		provider.ApplyOptions(new ExecutionOptions());

		var args = provider.BuildCliArgs("test", null);

		var idx = args.IndexOf("--output-format");
		Assert.True(idx >= 0);
		Assert.Equal("json", args[idx + 1]);
		Assert.DoesNotContain("--silent", args);
	}

	[Theory]
	[InlineData("Copilot binary version: 1.0.91", "1.0.91")]
	[InlineData("GitHub Copilot CLI 1.0.91.", "1.0.91")]
	[InlineData("GitHub Copilot CLI 1.0.125.\nRun 'copilot update' to check for updates.", "1.0.125")]
	[InlineData("v0.0.418-beta.1", "0.0.418")]
	public void Copilot_ParseCliVersion_ReadsWhatTheBinaryPrints(string output, string expected)
	{
		Assert.Equal(Version.Parse(expected), CopilotProvider.ParseCliVersion(output));
	}

	[Fact]
	public void Copilot_ReadsItsVersionWithAFlagEveryReleaseAccepts()
	{
		// Copilot 1.0.122 removed --binary-version ("error: unexpected argument"), which left the
		// version unknown and dropped every version-gated flag. Connection tests, detection,
		// quick setup and the per-run version check must all use --version.
		Assert.Equal("--version", CopilotProvider.VersionArguments);
		Assert.Equal("--version", VibeSwarm.Web.Services.CommonProviderSetupService.GetInstallSpec(ProviderType.Copilot).VersionArguments);
	}

	[Fact]
	public void Copilot_PlanningDeniesItsOwnShellAndWriteTools()
	{
		var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
		provider.CachedCliVersion = new Version(1, 0, 91);
		provider.ApplyOptions(new ExecutionOptions { DisallowedTools = ProviderPlanningHelper.PlanningDisallowedTools });

		var args = provider.BuildCliArgs("test", null);
		var denied = args.Select((arg, i) => (arg, i)).Where(x => x.arg == "--deny-tool").Select(x => args[x.i + 1]).ToList();

		Assert.Contains("shell", denied);
		Assert.Contains("write", denied);
		Assert.DoesNotContain("Bash", denied);
		Assert.Single(denied, tool => tool == "write");
	}

	[Fact]
	public void Copilot_WithUnknownVersion_OmitsOutputFormatJson()
	{
		var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
		provider.ApplyOptions(new ExecutionOptions());

		var args = provider.BuildCliArgs("test", null);

		Assert.DoesNotContain("--output-format", args);
	}

    [Fact]
    public void Copilot_WithModel_AddsModelFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions { Model = "gpt-4" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--model");
        Assert.True(idx >= 0);
        Assert.Equal("gpt-4", args[idx + 1]);
    }

	[Fact]
	public void Copilot_WithAdditionalDirectories_AddsDistinctTrimmedAddDirFlags()
	{
		var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
		provider.ApplyOptions(new ExecutionOptions
		{
			AdditionalDirectories = [" /repo/shared ", "/repo/shared", "", "   ", "/repo/docs"]
		});

		var args = provider.BuildCliArgs("test", null);

		var indices = args.Select((a, i) => (a, i)).Where(x => x.a == "--add-dir").Select(x => x.i).ToList();
		Assert.Equal(2, indices.Count);
		Assert.Equal("/repo/shared", args[indices[0] + 1]);
		Assert.Equal("/repo/docs", args[indices[1] + 1]);
	}

    [Fact]
    public void Copilot_WithSessionId_AddsResumeFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", "sess-abc");

        var idx = args.IndexOf("--resume");
        Assert.True(idx >= 0);
        Assert.Equal("sess-abc", args[idx + 1]);
    }

    [Fact]
    public void Copilot_NewSession_WithPreassignedIdAndName_AddsSessionIdAndName()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 91);
        provider.ApplyOptions(new ExecutionOptions
        {
            PreassignedSessionId = "3f2b1c9e-1111-4222-8333-944445555666",
            SessionName = "Add dark mode"
        });

        var args = provider.BuildCliArgs("test", null);

        Assert.Equal("3f2b1c9e-1111-4222-8333-944445555666", args[args.IndexOf("--session-id") + 1]);
        Assert.Equal("Add dark mode", args[args.IndexOf("--name") + 1]);
    }

    [Fact]
    public void Copilot_NewSession_CutsANameTheCliWouldReject()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 112);
        // A job's title, which names its session, runs to 200 characters.
        provider.ApplyOptions(new ExecutionOptions { SessionName = "Add three functions " + new string('x', 180) });

        var args = provider.BuildCliArgs("test", null);

        var name = args[args.IndexOf("--name") + 1];
        Assert.Equal(CopilotProvider.MaxSessionNameLength, name.Length);
        Assert.StartsWith("Add three functions", name);
    }

    [Fact]
    public void Copilot_ResumedSession_OmitsSessionIdAndName()
    {
        // Since 1.0.71 the CLI rejects --name alongside an existing session.
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 91);
        provider.ApplyOptions(new ExecutionOptions
        {
            PreassignedSessionId = "3f2b1c9e-1111-4222-8333-944445555666",
            SessionName = "Add dark mode"
        });

        var args = provider.BuildCliArgs("test", "sess-abc");

        Assert.Contains("--resume", args);
        Assert.DoesNotContain("--session-id", args);
        Assert.DoesNotContain("--name", args);
    }

    [Theory]
    [InlineData(1, 0, 34, false, false)]
    [InlineData(1, 0, 35, false, true)]
    [InlineData(1, 0, 51, true, true)]
    public void Copilot_SessionIdAndName_AreVersionGated(int major, int minor, int build, bool expectSessionId, bool expectName)
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(major, minor, build);
        provider.ApplyOptions(new ExecutionOptions
        {
            PreassignedSessionId = "3f2b1c9e-1111-4222-8333-944445555666",
            SessionName = "Add dark mode"
        });

        var args = provider.BuildCliArgs("test", null);

        Assert.Equal(expectSessionId, args.Contains("--session-id"));
        Assert.Equal(expectName, args.Contains("--name"));
    }

    [Fact]
    public void Claude_ResumedSession_OmitsName()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 287);
        provider.ApplyOptions(new ExecutionOptions { SessionName = "Add dark mode" });

        Assert.Contains("--name", provider.BuildCliArgs("test", null));
        Assert.DoesNotContain("--name", provider.BuildCliArgs("test", "3f2b1c9e-1111-4222-8333-944445555666"));
    }

    [Fact]
    public void Copilot_WithMaxTurns_AddsMaxAutopilotContinues()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions { MaxTurns = 5 });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--max-autopilot-continues");
        Assert.True(idx >= 0);
        Assert.Equal("5", args[idx + 1]);
        Assert.DoesNotContain("--max-turns", args);
    }

    [Fact]
    public void Copilot_WithBashEnvPath_AndSupportedVersion_AddsBashEnvOnFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(0, 0, 418);
        provider.ApplyOptions(new ExecutionOptions { BashEnvPath = "/tmp/bash-env.sh" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--bash-env");
        Assert.True(idx >= 0);
        Assert.Equal("on", args[idx + 1]);
    }

    [Fact]
    public void Copilot_WithBashEnvPath_AndOldVersion_OmitsBashEnvFlag()
    {
        // Versions before 0.0.418 only accept "on"/"off", not a file path.
        // VibeSwarm must not pass the file path to avoid crashing the job on older installs.
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(0, 0, 417);
        provider.ApplyOptions(new ExecutionOptions { BashEnvPath = "/tmp/bash-env.sh" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--bash-env", args);
    }

    [Fact]
    public void Copilot_WithBashEnvPath_AndUnknownVersion_OmitsBashEnvFlag()
    {
        // When the CLI version is unknown (null), skip --bash-env to be safe on older installs.
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        // CachedCliVersion left as null (default)
        provider.ApplyOptions(new ExecutionOptions { BashEnvPath = "/tmp/bash-env.sh" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--bash-env", args);
    }

    [Fact]
    public void Copilot_WithoutBashEnvPath_OmitsBashEnvFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--bash-env", args);
    }

    [Fact]
    public void Copilot_WithAltScreen_AddsAltScreenFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        // --alt-screen was removed in v1.0.8; v1.0.7 is the last version that accepts it.
        provider.CachedCliVersion = new Version(1, 0, 7);
        provider.ApplyOptions(new ExecutionOptions { UseAltScreen = true });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--alt-screen");
        Assert.True(idx >= 0);
        Assert.Equal("on", args[idx + 1]);
    }

    [Fact]
    public void Copilot_WithAltScreen_AndRemovedVersion_OmitsAltScreenFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        // --alt-screen was removed in v1.0.8 ("alt screen always enabled").
        provider.CachedCliVersion = new Version(1, 0, 8);
        provider.ApplyOptions(new ExecutionOptions { UseAltScreen = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--alt-screen", args);
    }

    [Fact]
    public void Copilot_WithAltScreen_AndUnknownVersion_OmitsAltScreenFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions { UseAltScreen = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--alt-screen", args);
    }

    [Fact]
    public void Copilot_WithStallTimeout_AndSupportedVersion_AddsSessionIdleTimeoutFlag()
    {
        var config = CreateConfig(ProviderType.Copilot);
        config.StallTimeoutSeconds = 600;
        var provider = new CopilotProvider(config);
        provider.CachedCliVersion = new Version(1, 0, 35);
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--session-idle-timeout");
        Assert.True(idx >= 0, "--session-idle-timeout should be emitted on v1.0.35+");
        Assert.Equal("600", args[idx + 1]);
    }

    [Fact]
    public void Copilot_WithStallTimeout_AndOldVersion_OmitsSessionIdleTimeoutFlag()
    {
        var config = CreateConfig(ProviderType.Copilot);
        config.StallTimeoutSeconds = 600;
        var provider = new CopilotProvider(config);
        provider.CachedCliVersion = new Version(1, 0, 34);
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--session-idle-timeout", args);
    }

    [Fact]
    public void Copilot_WithoutStallTimeout_OmitsSessionIdleTimeoutFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 35);
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--session-idle-timeout", args);
    }

    [Fact]
    public void Copilot_WithMcpConfig_AddsAdditionalMcpConfigWithAtPrefix()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions { McpConfigPath = "/tmp/mcp.json" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--additional-mcp-config");
        Assert.True(idx >= 0);
        Assert.Equal("@/tmp/mcp.json", args[idx + 1]);
    }

    [Fact]
    public void Copilot_WithAllowedTools_AddsAvailableToolsFlags()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions { AllowedTools = ["Read", "Write"] });

        var args = provider.BuildCliArgs("test", null);

        var indices = args.Select((a, i) => (a, i)).Where(x => x.a == "--available-tools").Select(x => x.i).ToList();
        Assert.Equal(2, indices.Count);
        Assert.DoesNotContain("--tools", args);
    }

    [Fact]
    public void Copilot_WithExcludedTools_AddsExcludedToolsFlags()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions { ExcludedTools = ["Bash"] });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--excluded-tools");
        Assert.True(idx >= 0);
        Assert.Equal("Bash", args[idx + 1]);
    }

    [Fact]
    public void Copilot_WithDeniedTools_AddsDenyToolFlags()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions { DisallowedTools = ["Bash"] });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--deny-tool");
        Assert.True(idx >= 0);
        Assert.Equal("shell", args[idx + 1]);
        Assert.DoesNotContain("--disallowed-tools", args);
    }

    [Fact]
    public void Copilot_WithReasoningEffort_AndSupportedVersion_AddsReasoningEffortFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 4);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "xhigh" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--reasoning-effort");
        Assert.True(idx >= 0, "--reasoning-effort should be present on v1.0.4+");
        Assert.Equal("xhigh", args[idx + 1]);
        Assert.DoesNotContain("--effort", args);
    }

    [Fact]
    public void Copilot_WithReasoningEffort_AndOldVersion_OmitsReasoningEffortFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(0, 0, 418); // pre-1.0.4
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "medium" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--reasoning-effort", args);
        Assert.DoesNotContain("--effort", args);
    }

    [Fact]
    public void Copilot_WithReasoningEffort_AndUnknownVersion_OmitsReasoningEffortFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        // CachedCliVersion left null (no TestConnectionAsync called)
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "medium" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--reasoning-effort", args);
        Assert.DoesNotContain("--effort", args);
    }

    [Fact]
    public void Copilot_SystemPromptFoldedIntoPrompt_NotAsFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions
        {
            SystemPrompt = "be concise",
            AppendSystemPrompt = "extra rules"
        });

        var args = provider.BuildCliArgs("do work", null);

        // Copilot folds system prompts into the prompt text, not as CLI flags
        Assert.DoesNotContain("--system-prompt", args);
        Assert.DoesNotContain("--append-system-prompt", args);
        // The effective prompt should contain the system prompt content
        var promptIdx = args.IndexOf("-p");
        var effectivePrompt = args[promptIdx + 1];
        Assert.Contains("be concise", effectivePrompt);
        Assert.Contains("extra rules", effectivePrompt);
    }

    [Fact]
    public void Copilot_DoesNotContain_ClaudeSpecificFlags()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.ApplyOptions(new ExecutionOptions
        {
            Model = "gpt-4",
            MaxTurns = 10,
            McpConfigPath = "/tmp/mcp.json",
            UseWorktree = true,
            MaxBudgetUsd = 5.00m,
            FromPullRequest = "42"
        });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--output-format", args);
        Assert.DoesNotContain("--verbose", args);
        Assert.DoesNotContain("--permission-mode", args);
        Assert.DoesNotContain("--worktree", args);
        Assert.DoesNotContain("--max-budget-usd", args);
        Assert.DoesNotContain("--from-pr", args);
        Assert.DoesNotContain("--max-turns", args);
        Assert.DoesNotContain("--mcp-config", args);
        Assert.DoesNotContain("--tools", args);
    }

    // ─── OpenCode Provider ─────────────────────────────────────────────

    [Fact]
    public void OpenCode_MinimalOptions_StartsWithRun()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildRunCommandArgs("do something", null);

        Assert.Equal("run", args[0]);
    }

    [Fact]
    public void OpenCode_PromptIsLastArg()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions { Model = "gpt-4" });

        var args = provider.BuildRunCommandArgs("my prompt", null);

        Assert.Equal("my prompt", args[^1]);
    }

    [Fact]
    public void OpenCode_FoldsJobRulesIntoPrompt()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions { AppendSystemPrompt = "extra rules" });

        var args = provider.BuildRunCommandArgs("my prompt", null);

        // `opencode run` has no system prompt flag, so the rules lead the prompt argument.
        Assert.Equal("<system-instructions>\nextra rules\n</system-instructions>\n\nmy prompt", args[^1]);
        Assert.DoesNotContain("--append-system-prompt", args);
    }

    [Fact]
    public void OpenCode_WithModel_AddsModelFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions { Model = "anthropic/opus" });

        var args = provider.BuildRunCommandArgs("test", null);

        var idx = args.IndexOf("--model");
        Assert.True(idx >= 0);
        Assert.Equal("anthropic/opus", args[idx + 1]);
    }

    [Fact]
    public void OpenCode_McpConfig_ReachesTheCliThroughOpenCodeConfigEnvironmentVariable()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        var callerEnvironment = new Dictionary<string, string> { ["APP_URL"] = "http://localhost:5000" };
        provider.ApplyOptions(new ExecutionOptions
        {
            McpConfigPath = "/tmp/vibeswarm/mcp/opencode-mcp-test.json",
            EnvironmentVariables = callerEnvironment
        });

        provider.ApplyMcpConfigEnvironmentVariable();
        var environment = provider.GetEffectiveEnvironmentVariables();

        Assert.NotNull(environment);
        Assert.Equal("/tmp/vibeswarm/mcp/opencode-mcp-test.json", environment!["OPENCODE_CONFIG"]);
        Assert.Equal("http://localhost:5000", environment["APP_URL"]);
        Assert.False(callerEnvironment.ContainsKey("OPENCODE_CONFIG"));
        Assert.DoesNotContain(provider.BuildRunCommandArgs("test", null), arg => arg.Contains("opencode-mcp-test.json"));
    }

    [Fact]
    public void OpenCode_WithoutMcpConfig_LeavesOpenCodeConfigUnset()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions());

        provider.ApplyMcpConfigEnvironmentVariable();

        Assert.False(provider.GetEffectiveEnvironmentVariables()?.ContainsKey("OPENCODE_CONFIG") ?? false);
    }

    [Fact]
    public void OpenCode_WithSessionId_AddsSessionFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildRunCommandArgs("test", "sess-xyz");

        var idx = args.IndexOf("--session");
        Assert.True(idx >= 0);
        Assert.Equal("sess-xyz", args[idx + 1]);
    }

    [Fact]
    public void OpenCode_WithTimeout_OmitsTimeoutFlagOnAllVersions()
    {
        // The --timeout flag was removed from `opencode run` upstream;
        // VibeSwarm no longer emits it on any CLI version.
        foreach (var version in new[] { new Version(1, 2, 0), new Version(1, 3, 7), new Version(1, 4, 0) })
        {
            var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
            provider.CachedCliVersion = version;
            provider.ApplyOptions(new ExecutionOptions { TimeoutSeconds = 300 });

            var args = provider.BuildRunCommandArgs("test", null);

            Assert.DoesNotContain("--timeout", args);
        }
    }

    [Fact]
    public void OpenCode_WithReasoningEffort_AndCurrentVersion_AddsVariantFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 3, 7);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "xhigh" });

        var args = provider.BuildRunCommandArgs("test", null);

        var idx = args.IndexOf("--variant");
        Assert.True(idx >= 0);
        Assert.Equal("xhigh", args[idx + 1]);
        Assert.DoesNotContain("--reasoning", args);
        Assert.DoesNotContain("--effort", args);
        Assert.DoesNotContain("--reasoning-effort", args);
    }

    [Fact]
    public void OpenCode_WithReasoningEffort_AndPreVariantVersion_OmitsAllReasoningFlags()
    {
        // v1.2.x is no longer supported — the --reasoning flag was renamed to --variant
        // at v1.3.0. We only emit --variant on supported versions.
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 2, 0);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "xhigh" });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.DoesNotContain("--reasoning", args);
        Assert.DoesNotContain("--variant", args);
        Assert.DoesNotContain("--effort", args);
        Assert.DoesNotContain("--reasoning-effort", args);
    }

    [Fact]
    public void OpenCode_WithReasoningEffort_AndUnknownVersion_OmitsReasoningAndVariantFlags()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "xhigh" });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.DoesNotContain("--reasoning", args);
        Assert.DoesNotContain("--variant", args);
        Assert.DoesNotContain("--effort", args);
        Assert.DoesNotContain("--reasoning-effort", args);
    }

    [Theory]
    [InlineData("1.19.0", "1.19.0")]
    [InlineData("opencode v2.0.26", "2.0.26")]
    [InlineData("0.0.0-dev-202610110139", "0.0.0")]
    public void OpenCode_ParseCliVersion_ReadsBothMajorsVersionOutput(string output, string expected)
    {
        Assert.Equal(Version.Parse(expected), OpenCodeProvider.ParseCliVersion(output));
    }

    [Fact]
    public void OpenCode2_WithReasoningEffort_PutsTheVariantOnTheModel()
    {
        // OpenCode 2 rejects --variant with a usage error; it takes provider/model#variant.
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(2, 0, 26);
        provider.ApplyOptions(new ExecutionOptions { Model = "anthropic/claude-sonnet-5-5", ReasoningEffort = "high" });

        var args = provider.BuildRunCommandArgs("test", null);

        var idx = args.IndexOf("--model");
        Assert.True(idx >= 0);
        Assert.Equal("anthropic/claude-sonnet-5-5#high", args[idx + 1]);
        Assert.DoesNotContain("--variant", args);
    }

    [Fact]
    public void OpenCode2_WithReasoningEffort_AndNoModel_OmitsTheVariant()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(2, 0, 26);
        provider.ApplyOptions(new ExecutionOptions { ReasoningEffort = "high" });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.DoesNotContain("--variant", args);
        Assert.DoesNotContain("--model", args);
    }

    [Fact]
    public void OpenCode2_RunsStandalone_WithOnlyFlagsItAccepts()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(2, 0, 26);
        provider.ApplyOptions(new ExecutionOptions
        {
            AdditionalDirectories = ["/tmp/worktree"],
            SkipPermissions = true,
            ShowThinking = true
        });

        var args = provider.BuildRunCommandArgs("test", "ses_123");

        Assert.Equal(["run", "--standalone"], args.Take(2));
        Assert.DoesNotContain("--dir", args);
        Assert.Contains("--auto", args);
        Assert.Contains("--thinking", args);
        Assert.Equal("ses_123", args[args.IndexOf("--session") + 1]);
        Assert.Equal("test", args[^1]);
    }

    [Fact]
    public void OpenCode1_DoesNotRunStandalone()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 19, 0);
        provider.ApplyOptions(new ExecutionOptions());

        Assert.DoesNotContain("--standalone", provider.BuildRunCommandArgs("test", null));
    }

    [Fact]
    public void OpenCode_ModelsCommand_DropsRefreshOnOpenCode2()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 19, 0);
        Assert.Equal(["models", "--refresh"], provider.BuildModelsCommandArgs());

        provider.CachedCliVersion = new Version(2, 0, 26);
        Assert.Equal(["models", "--standalone"], provider.BuildModelsCommandArgs());
    }

    [Fact]
    public void OpenCode_WithApiKey_PassesItThroughOpenCodeApiKey()
    {
        // OpenCode 2 stops reading auth.json after its one-time import of v1 credentials.
        var config = CreateConfig(ProviderType.OpenCode);
        config.ApiKey = "zen-key";
        var provider = new OpenCodeProvider(config);
        provider.ApplyOptions(new ExecutionOptions());

        Assert.Equal("zen-key", provider.GetEffectiveEnvironmentVariables()?["OPENCODE_API_KEY"]);
    }

    [Fact]
    public void OpenCode_WithTitle_AddsTitleFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions { Title = "my job" });

        var args = provider.BuildRunCommandArgs("test", null);

        var idx = args.IndexOf("--title");
        Assert.True(idx >= 0);
        Assert.Equal("my job", args[idx + 1]);
    }

    [Fact]
    public void OpenCode_WithMcpConfig_NeverEmitsConfigFlag()
    {
        // `opencode run` does not accept --config; MCP servers are configured via
        // opencode.json(c) in the working dir. VibeSwarm must not emit --config.
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 4, 0);
        provider.ApplyOptions(new ExecutionOptions { McpConfigPath = "/tmp/config.json" });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.DoesNotContain("--config", args);
        Assert.DoesNotContain("--mcp-config", args);
        Assert.DoesNotContain("--additional-mcp-config", args);
    }

    [Fact]
    public void OpenCode_WithAdditionalDirectory_AndSupportedVersion_AddsDirFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 2, 0);
        provider.ApplyOptions(new ExecutionOptions { AdditionalDirectories = ["/tmp/worktree"] });

        var args = provider.BuildRunCommandArgs("test", null);

        var idx = args.IndexOf("--dir");
        Assert.True(idx >= 0);
        Assert.Equal("/tmp/worktree", args[idx + 1]);
    }

    [Fact]
    public void OpenCode_WithAdditionalDirectory_AndUnknownVersion_OmitsDirFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions { AdditionalDirectories = ["/tmp/worktree"] });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.DoesNotContain("--dir", args);
    }

    [Fact]
    public void OpenCode_WithAdditionalDirectory_AndCurrentVersion_AddsDirFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 3, 7);
        provider.ApplyOptions(new ExecutionOptions { AdditionalDirectories = ["/tmp/worktree"] });

        var args = provider.BuildRunCommandArgs("test", null);

        var idx = args.IndexOf("--dir");
        Assert.True(idx >= 0);
        Assert.Equal("/tmp/worktree", args[idx + 1]);
    }

	[Fact]
	public void OpenCode_WithForkSession_AndSupportedVersion_AddsForkFlag()
	{
		var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
		provider.CachedCliVersion = new Version(1, 2, 6);
        provider.ApplyOptions(new ExecutionOptions { ForkSession = true });

        var args = provider.BuildRunCommandArgs("test", "sess-xyz");

		Assert.Contains("--fork", args);
	}

	[Fact]
	public void OpenCode_WithForkSession_AndContinueLastSession_AddsForkFlag()
	{
		var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
		provider.CachedCliVersion = new Version(1, 3, 13);
		provider.ApplyOptions(new ExecutionOptions
		{
			ContinueLastSession = true,
			ForkSession = true
		});

		var args = provider.BuildRunCommandArgs("test", null);

		Assert.Contains("--continue", args);
		Assert.Contains("--fork", args);
	}

	[Fact]
	public void OpenCode_WithForkSession_AndOldVersion_OmitsForkFlag()
	{
		var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
		provider.CachedCliVersion = new Version(1, 2, 5);
		provider.ApplyOptions(new ExecutionOptions { ForkSession = true });

        var args = provider.BuildRunCommandArgs("test", "sess-xyz");

        Assert.DoesNotContain("--fork", args);
    }

    [Fact]
    public void OpenCode_BuildUpdatePlan_FollowsTheLinkToAnNpmInstall()
    {
        var home = Directory.CreateTempSubdirectory("vibeswarm-opencode-").FullName;
        try
        {
            var target = Path.Combine(home, ".local", "lib", "node_modules", "opencode-ai", "bin", "opencode");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "");
            Directory.CreateDirectory(Path.Combine(home, ".local", "bin"));
            var link = Path.Combine(home, ".local", "bin", "opencode");
            File.CreateSymbolicLink(link, target);

            var plan = OpenCodeProvider.BuildUpdatePlan(link, home);

            Assert.Equal("upgrade --method npm", plan.Arguments);
            Assert.Equal(Path.Combine(home, ".local"), plan.NpmConfigPrefix);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void OpenCode_BuildUpdatePlan_LetsACurlInstallLinkedFromLocalBinUpgradeItself()
    {
        var home = Directory.CreateTempSubdirectory("vibeswarm-opencode-").FullName;
        try
        {
            var target = Path.Combine(home, ".opencode", "bin", "opencode");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "");
            Directory.CreateDirectory(Path.Combine(home, ".local", "bin"));
            var link = Path.Combine(home, ".local", "bin", "opencode");
            File.CreateSymbolicLink(link, target);

            var plan = OpenCodeProvider.BuildUpdatePlan(link, home);

            Assert.Equal("upgrade", plan.Arguments);
            Assert.Null(plan.NpmConfigPrefix);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void OpenCode_BuildUpdatePlan_ForNestedUserLocalInstall_UsesNpmMethodAndPrefix()
    {
        var plan = OpenCodeProvider.BuildUpdatePlan(
            "/home/test/.local/lib/node_modules/opencode-ai/bin/.opencode",
            "/home/test");

        Assert.Equal("upgrade --method npm", plan.Arguments);
        Assert.Equal("/home/test/.local", plan.NpmConfigPrefix);
    }

    [Fact]
    public void OpenCode_DoesNotContain_CopilotOrClaudeFlags()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions
        {
            Model = "gpt-4",
            MaxTurns = 10,
            McpConfigPath = "/tmp/mcp.json"
        });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.DoesNotContain("--yolo", args);
        Assert.DoesNotContain("--silent", args);
        Assert.DoesNotContain("--autopilot", args);
        Assert.DoesNotContain("--bash-env", args);
        Assert.DoesNotContain("--no-mouse", args);
        Assert.DoesNotContain("--output-format", args);
        Assert.DoesNotContain("--verbose", args);
        Assert.DoesNotContain("--permission-mode", args);
        Assert.DoesNotContain("--worktree", args);
        Assert.DoesNotContain("--max-budget-usd", args);
        Assert.DoesNotContain("--from-pr", args);
        Assert.DoesNotContain("--tools", args);
        Assert.DoesNotContain("--disallowed-tools", args);
        Assert.DoesNotContain("--available-tools", args);
        Assert.DoesNotContain("--excluded-tools", args);
        Assert.DoesNotContain("--deny-tool", args);
    }

    // ─── Cross-provider flag format validation ─────────────────────────

    [Theory]
    [InlineData("--model")]
    [InlineData("--resume")]
    [InlineData("--max-turns")]
    [InlineData("--system-prompt")]
    [InlineData("--mcp-config")]
    [InlineData("--effort")]
    public void Claude_FlagsThatTakeValues_AreFollowedByValue(string flag)
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.ApplyOptions(new ExecutionOptions
        {
            Model = "opus",
            MaxTurns = 10,
            SystemPrompt = "test",
            McpConfigPath = "/tmp/mcp.json",
            ReasoningEffort = "high"
        });

        var args = provider.BuildCliArgs("test", "session-1");
        var idx = args.IndexOf(flag);
        if (idx >= 0)
        {
            // Value follows the flag as separate arg (not --flag=value)
            Assert.True(idx + 1 < args.Count, $"Flag {flag} has no following value");
            Assert.False(args[idx].Contains('='), $"Flag {flag} should not use = syntax");
        }
    }

    // ─── Claude: new Tier 1 flags ──────────────────────────────────────

    [Fact]
    public void Claude_WithPreassignedSessionId_AndSupportedVersion_AddsSessionIdFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 108);
        provider.ApplyOptions(new ExecutionOptions { PreassignedSessionId = "abc-123" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--session-id");
        Assert.True(idx >= 0);
        Assert.Equal("abc-123", args[idx + 1]);
        Assert.DoesNotContain("--resume", args);
    }

    [Fact]
    public void Claude_WithPreassignedSessionId_AndOldVersion_OmitsSessionIdFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 80);
        provider.ApplyOptions(new ExecutionOptions { PreassignedSessionId = "abc-123" });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--session-id", args);
    }

    [Fact]
    public void Claude_WithResumeSession_IgnoresPreassignedSessionId()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 108);
        provider.ApplyOptions(new ExecutionOptions { PreassignedSessionId = "fresh-id" });

        var args = provider.BuildCliArgs("test", "existing-id");

        // Resume wins over preassigned; --session-id should NOT be added.
        Assert.Contains("--resume", args);
        Assert.DoesNotContain("--session-id", args);
    }

    [Fact]
    public void Claude_WithFallbackModel_AddsFallbackModelFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { FallbackModel = "haiku" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--fallback-model");
        Assert.True(idx >= 0);
        Assert.Equal("haiku", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithStrictMcpConfig_AddsStrictMcpFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions
        {
            McpConfigPath = "/tmp/mcp.json",
            StrictMcpConfig = true
        });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--strict-mcp-config", args);
    }

    [Fact]
    public void Claude_WithStrictMcpConfig_WithoutAnyConfig_LoadsNoMcpServers()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { StrictMcpConfig = true });

        var args = provider.BuildCliArgs("test", null);

        // Strict with no config is what leaves the user's personal servers out of the job.
        Assert.Contains("--strict-mcp-config", args);
        Assert.DoesNotContain("--mcp-config", args);
    }

    [Fact]
    public void Claude_WithStrictMcpConfig_KeepsTheRepositoryMcpServers()
    {
        var repository = Directory.CreateTempSubdirectory("vibeswarm-mcp-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(repository, ".mcp.json"), "{\"mcpServers\":{}}");
            var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
            provider.CachedCliVersion = new Version(2, 1, 100);
            provider.ApplyOptions(new ExecutionOptions { StrictMcpConfig = true, McpConfigPath = "/tmp/vibeswarm-mcp.json" });

            var args = provider.BuildCliArgs("test", null, repository);

            var idx = args.IndexOf("--mcp-config");
            Assert.Equal("/tmp/vibeswarm-mcp.json", args[idx + 1]);
            Assert.Equal(Path.Combine(repository, ".mcp.json"), args[idx + 2]);
            Assert.Equal("--strict-mcp-config", args[idx + 3]);
        }
        finally
        {
            Directory.Delete(repository, recursive: true);
        }
    }

    [Fact]
    public void Claude_WithSettingSources_AddsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { SettingSources = "project" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--setting-sources");
        Assert.True(idx >= 0);
        Assert.Equal("project", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithExcludeDynamicSystemPromptSections_AndSupportedVersion_AddsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 98);
        provider.ApplyOptions(new ExecutionOptions { ExcludeDynamicSystemPromptSections = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--exclude-dynamic-system-prompt-sections", args);
    }

    [Fact]
    public void Claude_WithExcludeDynamicSystemPromptSections_AndOldVersion_OmitsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 97);
        provider.ApplyOptions(new ExecutionOptions { ExcludeDynamicSystemPromptSections = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--exclude-dynamic-system-prompt-sections", args);
    }

    [Fact]
    public void Claude_WithNoSessionPersistence_AddsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { NoSessionPersistence = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--no-session-persistence", args);
    }

    [Fact]
    public void Claude_WithSessionName_AddsNameFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { SessionName = "job-42" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--name");
        Assert.True(idx >= 0);
        Assert.Equal("job-42", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithIncludeHookEvents_AddsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { IncludeHookEvents = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--include-hook-events", args);
    }

    [Fact]
    public void Claude_WithAppendSystemPromptFile_AddsFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { AppendSystemPromptFile = "/tmp/prompt.md" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--append-system-prompt-file");
        Assert.True(idx >= 0);
        Assert.Equal("/tmp/prompt.md", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithForkSession_AndResume_AddsForkSessionFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { ForkSession = true });

        var args = provider.BuildCliArgs("test", "parent-session");

        Assert.Contains("--resume", args);
        Assert.Contains("--fork-session", args);
    }

    [Fact]
    public void Claude_WithForkSession_WithoutResumeOrContinue_OmitsForkSessionFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { ForkSession = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--fork-session", args);
    }

    [Fact]
    public void Claude_WithJsonSchema_AndJsonOutputFormat_AddsSchemaFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions
        {
            JsonSchema = "{\"type\":\"object\"}",
            OutputFormat = "json"
        });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--json-schema");
        Assert.True(idx >= 0);
        Assert.Equal("{\"type\":\"object\"}", args[idx + 1]);
    }

    [Fact]
    public void Claude_WithJsonSchema_WithoutJsonOutputFormat_OmitsSchemaFlag()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        provider.CachedCliVersion = new Version(2, 1, 100);
        provider.ApplyOptions(new ExecutionOptions { JsonSchema = "{\"type\":\"object\"}" });

        var args = provider.BuildCliArgs("test", null);

        // --json-schema only emitted when the caller has set OutputFormat = "json".
        Assert.DoesNotContain("--json-schema", args);
    }

    // ─── Copilot: new Tier 1 / Tier 2 flags ────────────────────────────

    [Fact]
    public void Copilot_DefaultMode_StillEmitsYoloAutopilot()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--yolo", args);
        Assert.Contains("--autopilot", args);
        Assert.DoesNotContain("--mode", args);
    }

    [Fact]
    public void Copilot_TrustsTheCheckoutThroughAllowAllWhenToolsAreAllApproved()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 112);
        provider.ApplyOptions(new ExecutionOptions());

        provider.EnsureWorkspaceTrustEnvironmentVariable();

        Assert.Equal("true", provider.GetEffectiveEnvironmentVariables()!["COPILOT_ALLOW_ALL"]);
        // --trust-folder would refuse the pre-assigned --session-id.
        Assert.DoesNotContain("--trust-folder", provider.BuildCliArgs("test", null));
    }

    [Fact]
    public void Copilot_KeepsACallersOwnAllowAllValue()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 112);
        provider.ApplyOptions(new ExecutionOptions
        {
            EnvironmentVariables = new Dictionary<string, string> { ["COPILOT_ALLOW_ALL"] = "false" }
        });

        provider.EnsureWorkspaceTrustEnvironmentVariable();

        Assert.Equal("false", provider.GetEffectiveEnvironmentVariables()!["COPILOT_ALLOW_ALL"]);
    }

    [Fact]
    public void Copilot_DoesNotApproveAllToolsForAModeOnACliWithoutAllowAllFlags()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(0, 0, 420);
        provider.ApplyOptions(new ExecutionOptions { CopilotMode = "plan" });

        provider.EnsureWorkspaceTrustEnvironmentVariable();

        Assert.False(provider.GetEffectiveEnvironmentVariables()?.ContainsKey("COPILOT_ALLOW_ALL") ?? false);
    }

    [Fact]
    public void Copilot_WithExplicitMode_EmitsModeFlagInsteadOfYolo()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions { CopilotMode = "plan" });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--mode");
        Assert.True(idx >= 0);
        Assert.Equal("plan", args[idx + 1]);
        Assert.DoesNotContain("--yolo", args);
        // Still needs headless permission flags.
        Assert.Contains("--allow-all-tools", args);
        Assert.Contains("--allow-all-paths", args);
    }

    [Fact]
    public void Copilot_WithDisableCustomInstructions_AddsFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions { DisableCustomInstructions = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--no-custom-instructions", args);
    }

    [Fact]
    public void Copilot_WithDisableAskUser_AddsFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions { DisableAskUser = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--no-ask-user", args);
    }

    [Fact]
    public void Copilot_WithDisableBuiltinMcps_AddsFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions { DisableBuiltinMcps = true });

        var args = provider.BuildCliArgs("test", null);

        Assert.Contains("--disable-builtin-mcps", args);
    }

    [Fact]
    public void Copilot_WithDisabledMcpServers_AddsRepeatedFlags()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions
        {
            DisabledMcpServers = new List<string> { "github", "jira" }
        });

        var args = provider.BuildCliArgs("test", null);

        var count = args.Count(a => a == "--disable-mcp-server");
        Assert.Equal(2, count);
        Assert.Contains("github", args);
        Assert.Contains("jira", args);
    }

    [Fact]
    public void Copilot_WithAllowedAndDeniedUrls_AddsFlags()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions
        {
            AllowedUrls = new List<string> { "api.github.com" },
            DeniedUrls = new List<string> { "evil.example.com" }
        });

        var args = provider.BuildCliArgs("test", null);

        var allowIdx = args.IndexOf("--allow-url");
        var denyIdx = args.IndexOf("--deny-url");
        Assert.True(allowIdx >= 0);
        Assert.Equal("api.github.com", args[allowIdx + 1]);
        Assert.True(denyIdx >= 0);
        Assert.Equal("evil.example.com", args[denyIdx + 1]);
    }

    [Fact]
    public void Copilot_WithStreamOutputTrue_EmitsStreamOn()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions { StreamOutput = true });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--stream");
        Assert.True(idx >= 0);
        Assert.Equal("on", args[idx + 1]);
    }

    [Fact]
    public void Copilot_WithStreamOutputFalse_EmitsStreamOff()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions { StreamOutput = false });

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--stream");
        Assert.True(idx >= 0);
        Assert.Equal("off", args[idx + 1]);
    }

    [Fact]
    public void Copilot_WithApiKey_AutoIncludesProviderTokensInSecretEnvVars()
    {
        var config = CreateConfig(ProviderType.Copilot);
        config.ApiKey = "gho_testtoken";
        var provider = new CopilotProvider(config);
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);

        var idx = args.IndexOf("--secret-env-vars");
        Assert.True(idx >= 0);
        var value = args[idx + 1];
        // GH_TOKEN and GITHUB_TOKEN are auto-injected by the provider.
        Assert.Contains("GH_TOKEN", value);
        Assert.Contains("GITHUB_TOKEN", value);
    }

    [Fact]
    public void Copilot_WithoutSecrets_OmitsSecretEnvVarsFlag()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));
        provider.CachedCliVersion = new Version(1, 0, 27);
        provider.ApplyOptions(new ExecutionOptions());

        var args = provider.BuildCliArgs("test", null);

        Assert.DoesNotContain("--secret-env-vars", args);
    }

    // ─── OpenCode: new Tier 1 flags ────────────────────────────────────

    [Fact]
    public void OpenCode_WithSkipPermissions_AndSupportedVersion_AddsFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 4, 0);
        provider.ApplyOptions(new ExecutionOptions { SkipPermissions = true });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.Contains("--dangerously-skip-permissions", args);
        Assert.DoesNotContain("--auto", args);
    }

    [Fact]
    public void OpenCode_WithSkipPermissions_AndAutoVersion_UsesAutoFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 17, 12);
        provider.ApplyOptions(new ExecutionOptions { SkipPermissions = true });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.Contains("--auto", args);
        Assert.DoesNotContain("--dangerously-skip-permissions", args);
    }

    [Fact]
    public void OpenCode_WithSkipPermissions_AndOldVersion_OmitsFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 3, 99);
        provider.ApplyOptions(new ExecutionOptions { SkipPermissions = true });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.DoesNotContain("--dangerously-skip-permissions", args);
    }

    [Fact]
    public void OpenCode_WithShowThinking_AndSupportedVersion_AddsFlag()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.CachedCliVersion = new Version(1, 4, 0);
        provider.ApplyOptions(new ExecutionOptions { ShowThinking = true });

        var args = provider.BuildRunCommandArgs("test", null);

        Assert.Contains("--thinking", args);
    }

    // ─── Session summary hooks ─────────────────────────────────────────
    // GetSessionSummaryAsync is shared in CliProviderBase; these cover the per-provider
    // pieces that used to live in three near-identical copies of the method.

    [Fact]
    public void Claude_SessionSummaryArgs_ResumesSessionForASingleTurn()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));

        var args = provider.BuildSessionSummaryArgs("sess-123");

        Assert.NotNull(args);
        Assert.Contains("--resume sess-123", args);
        Assert.Contains("--max-turns 1", args);
        Assert.Contains("commit message", args);
        Assert.DoesNotContain("--yolo", args);
    }

    [Fact]
    public void Copilot_SessionSummaryArgs_ResumesSessionSilently()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));

        var args = provider.BuildSessionSummaryArgs("sess-123");

        Assert.NotNull(args);
        Assert.Contains("--resume sess-123", args);
        Assert.Contains("--yolo", args);
        Assert.Contains("--silent", args);
        Assert.DoesNotContain("--max-turns", args);
    }

    [Fact]
    public void OpenCode_SessionSummaryArgs_AreNull_BecauseNeitherMajorCanShowASession()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));

        Assert.Null(provider.BuildSessionSummaryArgs("ses_123"));
    }

    [Fact]
    public void Claude_ExtractSessionSummary_TakesAssistantTextFromStreamJson()
    {
        var provider = new ClaudeProvider(CreateConfig(ProviderType.Claude));
        var output = """{"type":"assistant","message":{"content":[{"type":"text","text":"Refactored the parser"}]}}""";

        Assert.Equal("Refactored the parser", provider.ExtractSessionSummary(output));
    }

    [Fact]
    public void Copilot_ExtractSessionSummary_TrimsTheRawOutput()
    {
        var provider = new CopilotProvider(CreateConfig(ProviderType.Copilot));

        Assert.Equal("Fixed the build", provider.ExtractSessionSummary("  Fixed the build\n"));
    }

    [Fact]
    public void OpenCode_JobRun_DefaultsToJsonFormat_ButAnExplicitFormatWins()
    {
        var provider = new OpenCodeProvider(CreateConfig(ProviderType.OpenCode));
        provider.ApplyOptions(new ExecutionOptions());

        var jobArgs = provider.BuildRunCommandArgs("test", null, defaultOutputFormat: "json");
        Assert.Equal("json", jobArgs[jobArgs.IndexOf("--format") + 1]);
        Assert.DoesNotContain("--format", provider.BuildRunCommandArgs("test", null));

        provider.ApplyOptions(new ExecutionOptions { OutputFormat = "default" });
        var explicitArgs = provider.BuildRunCommandArgs("test", null, defaultOutputFormat: "json");
        Assert.Equal("default", explicitArgs[explicitArgs.IndexOf("--format") + 1]);
    }

    [Fact]
    public void OpenCode_StreamLines_CaptureSessionMessagesTokensAndCost()
    {
        // Lines as `opencode run --format json` writes them (1.x and 2.x share the shape).
        string[] lines =
        [
            """{"type":"step_start","timestamp":1,"sessionID":"ses_abc","part":{"id":"prt_1","type":"step-start"}}""",
            """{"type":"text","timestamp":2,"sessionID":"ses_abc","part":{"id":"prt_2","type":"text","text":"I'll check why the API key was not found.","time":{"start":1,"end":2}}}""",
            """{"type":"tool_use","timestamp":3,"sessionID":"ses_abc","part":{"id":"prt_3","type":"tool","callID":"call_1","tool":"bash","state":{"status":"completed","input":{"command":"dotnet build"},"output":"error CS0103: name not found","title":"dotnet build"}}}""",
            """{"type":"tool_use","timestamp":4,"sessionID":"ses_abc","part":{"id":"prt_4","type":"tool","callID":"call_2","tool":"read","state":{"status":"error","input":{"filePath":"/x"},"error":"File not found: /x"}}}""",
            """{"type":"step_finish","timestamp":5,"sessionID":"ses_abc","part":{"id":"prt_5","type":"step-finish","reason":"tool-calls","cost":0.0125,"tokens":{"input":1200,"output":300,"reasoning":50,"cache":{"read":900,"write":0}}}}""",
            """{"type":"text","timestamp":6,"sessionID":"ses_abc","part":{"id":"prt_6","type":"text","text":"Fixed it.","time":{"start":5,"end":6}}}""",
            """{"type":"step_finish","timestamp":7,"sessionID":"ses_abc","part":{"id":"prt_7","type":"step-finish","reason":"stop","cost":0.0025,"tokens":{"input":100,"output":20,"reasoning":0,"cache":{"read":0,"write":0}}}}""",
        ];
        var result = new ExecutionResult { Messages = new List<ExecutionMessage>() };
        var currentMessage = new System.Text.StringBuilder();
        var reports = new List<ExecutionProgress>();
        var progress = new SynchronousProgress<ExecutionProgress>(reports.Add);

        foreach (var line in lines)
        {
            Assert.True(OpenCodeProvider.TryProcessStreamLine(line, result, currentMessage, progress));
        }

        Assert.Equal("ses_abc", result.SessionId);
        Assert.Single(reports, report => report.SessionId == "ses_abc");
        Assert.Equal(1300, result.InputTokens);
        Assert.Equal(370, result.OutputTokens);
        Assert.Equal(0.015m, result.CostUsd);
        Assert.Null(result.ErrorMessage);

        Assert.Equal(["assistant", "tool_use", "tool_result", "tool_use", "tool_error"], result.Messages.Select(m => m.Role));
        Assert.Equal("I'll check why the API key was not found.", result.Messages[0].Content);
        Assert.Equal("bash", result.Messages[1].ToolName);
        Assert.Equal("""{"command":"dotnet build"}""", result.Messages[1].ToolInput);
        Assert.Equal("error CS0103: name not found", result.Messages[2].ToolOutput);
        Assert.Equal("File not found: /x", result.Messages[4].ToolOutput);
        Assert.Equal("Fixed it.", currentMessage.ToString());
    }

    [Theory]
    [InlineData("""{"type":"error","timestamp":1,"sessionID":"ses_abc","error":{"name":"ProviderAuthError","data":{"providerID":"anthropic","message":"Invalid API key"}}}""", "Invalid API key")]
    [InlineData("""{"type":"error","timestamp":1,"sessionID":"ses_abc","error":{"type":"provider","message":"Invalid API key"}}""", "Invalid API key")]
    // From a real 2.4.2 run given a model it can't route.
    [InlineData("""{"type":"error","timestamp":1795860449290,"sessionID":"ses_dde603e4effe1UzNzfzEBS5RjY","error":{"type":"provider.no-route","message":"Model unavailable: bogusprov/bogus-model"}}""", "Model unavailable: bogusprov/bogus-model")]
    public void OpenCode_StreamErrorEvent_FailsTheRunWithItsMessage(string line, string expectedMessage)
    {
        var result = new ExecutionResult { Success = true, Messages = new List<ExecutionMessage>() };

        Assert.True(OpenCodeProvider.TryProcessStreamLine(line, result, new System.Text.StringBuilder(), null));

        Assert.False(result.Success);
        Assert.Equal(expectedMessage, result.ErrorMessage);
        Assert.Equal("system", Assert.Single(result.Messages).Role);
    }

    [Fact]
    public void OpenCode2_RetryAndBackgroundWaitEvents_ReportProgressWithoutFailingTheRun()
    {
        // Shapes from packages/cli/src/run/noninteractive.ts at v2.3.0: the fields sit at the top level.
        string[] lines =
        [
            """{"type":"retry","timestamp":1,"sessionID":"ses_abc","messageID":"msg_1","attempt":2,"nextRetryAt":5,"error":{"type":"provider.rate-limit","message":"Rate limited"}}""",
            """{"type":"background_wait","timestamp":2,"sessionID":"ses_abc","jobs":[{"id":"job_1","kind":"shell","title":"dotnet test"},{"id":"job_2","kind":"subagent","title":"review"}]}""",
        ];
        var result = new ExecutionResult { Success = true, Messages = new List<ExecutionMessage>() };
        var reports = new List<ExecutionProgress>();
        var progress = new SynchronousProgress<ExecutionProgress>(reports.Add);

        foreach (var line in lines)
        {
            Assert.True(OpenCodeProvider.TryProcessStreamLine(line, result, new System.Text.StringBuilder(), progress));
        }

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        Assert.Empty(result.Messages);
        Assert.Contains(reports, report => report.CurrentMessage == "Retrying (attempt 2): Rate limited");
        Assert.Contains(reports, report => report.CurrentMessage == "Waiting for 2 background jobs");
    }

    [Theory]
    [InlineData("Plain text reply")]
    [InlineData("{not json")]
    [InlineData("""{"message":"no type"}""")]
    public void OpenCode_NonEventLines_AreLeftForPlainTextHandling(string line)
    {
        var result = new ExecutionResult { Messages = new List<ExecutionMessage>() };

        Assert.False(OpenCodeProvider.TryProcessStreamLine(line, result, new System.Text.StringBuilder(), null));
        Assert.Empty(result.Messages);
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}

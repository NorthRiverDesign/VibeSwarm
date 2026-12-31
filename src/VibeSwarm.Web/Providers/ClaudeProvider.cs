using System.Diagnostics;
using System.Text.Json;
using VibeSwarm.Shared.Providers.Claude;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Shared.Providers;

/// <summary>
/// Provider implementation for Claude CLI mode.
/// For SDK mode, use ClaudeSdkProvider instead.
/// </summary>
public class ClaudeProvider : CliProviderBase
{
    private const string DefaultExecutable = "claude";

    /// <summary>
    /// What the CLI prints when it declines the permission mode it was asked for. It stays
    /// on stderr and the run still exits 0, so nothing else would notice.
    /// </summary>
    private const string PermissionModeDowngradedMarker = "Permission mode forced to default";
    private static readonly Version AgentVersion = new(2, 1, 64);
    private static readonly Version BareModeVersion = new(2, 1, 81);
    private static readonly Version DisallowedToolsVersion = new(2, 1, 0);

    /// <summary>
    /// Tools that make no sense for a job nobody is watching: schedules and remote triggers outlive
    /// the job, and the rest notify, message or publish to people and sessions outside it. Unknown
    /// names are ignored. Worktrees are allowed; VibeSwarm collects any a job leaves behind.
    /// </summary>
    internal static readonly IReadOnlyList<string> UnattendedDisallowedTools =
    [
        "CronCreate",
        "CronDelete",
        "ScheduleWakeup",
        "RemoteTrigger",
        "PushNotification",
        "SendMessage",
        "ShareOnboardingGuide"
    ];
    private static readonly Version MaxBudgetVersion = new(2, 0, 28);
    private static readonly Version FromPullRequestVersion = new(2, 1, 27);
    private static readonly Version InitModeVersion = new(2, 1, 10);
    private static readonly Version WorktreeVersion = new(2, 1, 49);
    private static readonly Version ReasoningEffortVersion = new(2, 1, 63);
    // New capability gates (introduced mid/late v2.1.x)
    private static readonly Version SessionIdVersion = new(2, 1, 86);
    private static readonly Version FallbackModelVersion = new(2, 1, 0);
    private static readonly Version StrictMcpConfigVersion = new(2, 1, 0);
    private static readonly Version SettingSourcesVersion = new(2, 1, 0);
    private static readonly Version NoSessionPersistenceVersion = new(2, 1, 0);
    private static readonly Version McpNonBlockingVersion = new(2, 1, 89);
    private static readonly Version ExcludeDynamicSystemPromptVersion = new(2, 1, 98);
    private static readonly Version PromptCacheOneHourVersion = new(2, 1, 108);
    private static readonly Version JsonSchemaVersion = new(2, 1, 0);
    private static readonly Version ForkSessionVersion = new(2, 1, 0);
    private static readonly Version SessionNameVersion = new(2, 1, 0);
    private static readonly Version IncludeHookEventsVersion = new(2, 1, 0);
    private static readonly Version AppendSystemPromptFileVersion = new(2, 1, 0);
    private static readonly Version SystemPromptSnapshotVersion = new(2, 1, 267);
    // --advisor is a hidden flag; the changelog first names it in 2.1.232.
    private static readonly Version AdvisorVersion = new(2, 1, 232);
    // --allow-account-switch (2.1.341+) lets -p continue a session begun on another sign-in.
    private static readonly Version AllowAccountSwitchVersion = new(2, 1, 341);
    private UsageLimits? _lastObservedUsageLimits;

    /// <summary>Whether runs can authenticate with an API key, which <c>--bare</c> requires.</summary>
    private readonly bool _hasApiKey;

    /// <summary>The provider's advisor model for <c>--advisor</c>; null when it is left to Claude Code or off.</summary>
    private readonly string? _advisorModel;

    /// <summary>Clock for the advisor's retirement date. Internal for unit testing.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Shortest prompt that still produces a completed turn, so the probe costs as little as possible.</summary>
    private const string UsageProbePrompt = "hi";

    private static readonly TimeSpan UsageProbeTimeout = TimeSpan.FromSeconds(120);
    private Version? _cachedCliVersion;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public override ProviderType Type => ProviderType.Claude;

    public ClaudeProvider(Provider config)
        : base(config.Id, config.Name, config.ConnectionMode, config.ExecutablePath, config.WorkingDirectory)
    {
        var baseEnv = new Dictionary<string, string>
        {
            // Block in-flight CLI self-updates during unattended jobs (Claude v2.1.118+).
            ["DISABLE_UPDATES"] = "1",
            // The account's claude.ai connectors (mail, drive, docs) would otherwise load into
            // every job: dozens of tools the job has no use for. Servers configured on the host
            // or in the repository's .mcp.json still load.
            ["ENABLE_CLAUDEAI_MCP_SERVERS"] = "false",
            // Auto-memory lives in ~/.claude/projects/<path>/memory, the same folder the user's
            // own sessions in that checkout use. Jobs get project memory from VibeSwarm instead.
            ["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1",
            // Since 2.1.341 'claude -p --resume' refuses a session that began on another
            // sign-in or API key ("Nothing was sent: the profile in use is now signed in to a
            // different ... account"). Follow-ups and steering resume the job's stored session,
            // so signing in again as someone else, or changing the provider's API key, would
            // fail them. This keeps the earlier behaviour: continue on the current sign-in.
            ["CLAUDE_CODE_DISABLE_ACCOUNT_DIALOG"] = "1",
            // A damaged ~/.claude.json stops every 'claude -p' ("Configuration error ... JSON
            // Parse error", exit 1), and jobs write to it (ClaudeWorkspaceTrust) beside the CLI's
            // own writes. Since 2.1.348 this restores the newest good backup and runs instead.
            ["CLAUDE_CODE_RESTORE_CONFIG_FROM_BACKUP"] = "1"
        };

        // Subprocess env scrubbing (v2.1.83/2.1.114) is switched off deliberately, and set
        // to "0" rather than left unset so a value inherited from the service environment
        // cannot switch it back on without anyone noticing.
        //
        // Two measured reasons, both fatal to an unattended orchestrator:
        //  1. The CLI answers the flag by forcing the permission mode back to "default"
        //     ("Permission mode forced to default — CLAUDE_CODE_SUBPROCESS_ENV_SCRUB is
        //     set"), which strips the bypassPermissions every job runs with. The agent
        //     then reads the code, writes a description of the edits it would make, and
        //     changes nothing — a job that reports success having done no work.
        //  2. Its sandbox materialises empty .env, .npmrc and lockfiles in the working
        //     tree, so it edits the repository it was asked to leave alone.
        baseEnv["CLAUDE_CODE_SUBPROCESS_ENV_SCRUB"] = "0";

        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            baseEnv["ANTHROPIC_API_KEY"] = config.ApiKey;
        }

        _hasApiKey = !string.IsNullOrWhiteSpace(config.ApiKey)
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"));

        // The advisor: a stronger model the agent consults at hard moments, billed at that
        // model's rate. Unset leaves Claude Code's own advisorModel setting in charge.
        var advisorModel = ProviderCapabilities.NormalizeAdvisorModel(config, config.AdvisorModel);
        if (advisorModel == ProviderCapabilities.AdvisorOff)
        {
            baseEnv["CLAUDE_CODE_DISABLE_ADVISOR_TOOL"] = "1";
        }
        else
        {
            _advisorModel = advisorModel;
        }

        // Mirror the queue's stall threshold into Claude's own streaming watchdog
        // so the CLI bails on the same boundary as JobWatchdogService (v2.1.85+).
        if (config.StallTimeoutSeconds is > 0)
        {
            baseEnv["CLAUDE_STREAM_IDLE_TIMEOUT_MS"] =
                (config.StallTimeoutSeconds.Value * 1000).ToString();
        }

        BaseEnvironmentVariables = baseEnv;
    }

    private string GetExecutablePath() => ResolveExecutablePath(DefaultExecutable);
    protected override string? GetUpdateCommand() => GetExecutablePath();
    protected override string GetUpdateArguments() => "update";
    protected override string? GetDefaultExecutablePath() => GetExecutablePath();

    public override async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var connected = await TestCliConnectionAsync(GetExecutablePath(), "Claude", cancellationToken: cancellationToken);
            if (connected && _cachedCliVersion == null)
            {
                var versionString = await GetCliVersionAsync(GetExecutablePath(), cancellationToken: cancellationToken);
                _cachedCliVersion = ParseCliVersion(versionString);
            }

            return connected;
        }
        catch
        {
            IsConnected = false;
            return false;
        }
    }

    internal Version? CachedCliVersion
    {
        get => _cachedCliVersion;
        set => _cachedCliVersion = value;
    }

    public override async Task<string> ExecuteAsync(string prompt, CancellationToken cancellationToken = default)
    {
        return await ExecuteCliAsync(prompt, null, cancellationToken);
    }

    public override async Task<ExecutionResult> ExecuteWithSessionAsync(
        string prompt,
        string? sessionId = null,
        string? workingDirectory = null,
        IProgress<ExecutionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await ExecuteCliWithSessionAsync(prompt, sessionId, workingDirectory, progress, cancellationToken);
    }

    private async Task<ExecutionResult> ExecuteCliWithSessionAsync(
        string prompt,
        string? sessionId,
        string? workingDirectory,
        IProgress<ExecutionProgress>? progress,
        CancellationToken cancellationToken)
    {
        await EnsureCachedCliVersionAsync(cancellationToken);

        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            return new ExecutionResult
            {
                Success = false,
                ErrorMessage = "Claude executable path is not configured."
            };
        }

        var result = new ExecutionResult { Messages = new List<ExecutionMessage>() };
        var effectiveWorkingDir = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory;

        // Reset accumulated token counters for this execution
        _accumulatedInputTokens = 0;
        _accumulatedOutputTokens = 0;
        _hasAccumulatedTokens = false;
        _systemErrorDetected = false;
        _systemErrorMessage = null;
        toolNamesById.Clear();

        var args = BuildCliArgs(prompt, sessionId, effectiveWorkingDir);

        // The settings below belong to this run. Copy first so they don't leak into the
        // caller's dictionary and on to later turns or a fallback provider.
        CurrentEnvironmentVariables = CurrentEnvironmentVariables == null
            ? null
            : new Dictionary<string, string>(CurrentEnvironmentVariables);

        // Inject env var to disable 1M context window when requested
        if (CurrentDisableLargeContext)
        {
            CurrentEnvironmentVariables ??= new Dictionary<string, string>();
            CurrentEnvironmentVariables["CLAUDE_CODE_DISABLE_1M_CONTEXT"] = "1";
        }

        // 1-hour prompt cache TTL for jobs that run several sessions (Claude v2.1.108+).
        if (CurrentEnableOneHourPromptCache && SupportsCliVersion(PromptCacheOneHourVersion))
        {
            CurrentEnvironmentVariables ??= new Dictionary<string, string>();
            CurrentEnvironmentVariables["ENABLE_PROMPT_CACHING_1H"] = "1";
        }

        // Non-blocking MCP connection in -p mode (Claude v2.1.89+).
        if (CurrentNonBlockingMcpConnection && SupportsCliVersion(McpNonBlockingVersion))
        {
            CurrentEnvironmentVariables ??= new Dictionary<string, string>();
            CurrentEnvironmentVariables["MCP_CONNECTION_NONBLOCKING"] = "true";
        }

        var workspaceTrust = EnsureWorkspaceTrust(effectiveWorkingDir);

        var fullCommand = FormatCommandForDisplay(execPath, args);

        using var process = CreateCliProcess(execPath, args, effectiveWorkingDir);

        var outputBuilder = new List<string>();
        var errorBuilder = new System.Text.StringBuilder();
        var currentAssistantMessage = new System.Text.StringBuilder();

        var outputComplete = new TaskCompletionSource<bool>();
        var errorComplete = new TaskCompletionSource<bool>();

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new ExecutionResult
            {
                Success = false,
                ErrorMessage = $"Failed to start Claude CLI process: {ex.Message}. " +
                    $"Ensure the executable at '{execPath}' is accessible and has execute permissions."
            };
        }
        catch (Exception ex)
        {
            return new ExecutionResult
            {
                Success = false,
                ErrorMessage = $"Failed to start process: {ex.Message}"
            };
        }

        result.ProcessId = process.Id;
        result.CommandUsed = fullCommand;
        ReportProcessStarted(process.Id, progress, fullCommand);
        ReportWorkspaceTrust(workspaceTrust, progress);

        using var initMonitorCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var initializationMonitorTask = CreateInitializationMonitorAsync(
            () => outputBuilder.Count > 0,
            progress,
            initMonitorCts.Token);

        process.OutputDataReceived += (sender, e) =>
        {
            if (e.Data == null)
            {
                outputComplete.TrySetResult(true);
                return;
            }

            if (string.IsNullOrEmpty(e.Data)) return;

            lock (outputBuilder)
            {
                outputBuilder.Add(e.Data);
            }

            progress?.Report(new ExecutionProgress
            {
                OutputLine = e.Data,
                IsErrorOutput = false
            });

            try
            {
                var jsonEvent = JsonSerializer.Deserialize<ClaudeStreamEvent>(e.Data, JsonOptions);
                if (jsonEvent != null)
                {
                    ProcessStreamEvent(jsonEvent, result, currentAssistantMessage, progress, toolNamesById);
                }
            }
            catch
            {
                // Only append non-JSON lines as assistant content.
                // JSON lines that failed deserialization are already captured in
                // outputBuilder for Console Output — don't duplicate as chat messages.
                if (!e.Data.TrimStart().StartsWith('{'))
                {
                    currentAssistantMessage.Append(e.Data);
                    currentAssistantMessage.AppendLine();
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = e.Data.Length > 100 ? e.Data[..100] + "..." : e.Data,
                        IsStreaming = true
                    });
                }
            }
        };

        process.ErrorDataReceived += (sender, e) =>
        {
            if (e.Data == null)
            {
                errorComplete.TrySetResult(true);
                return;
            }

            if (!string.IsNullOrEmpty(e.Data))
            {
                errorBuilder.AppendLine(e.Data);
                progress?.Report(new ExecutionProgress
                {
                    OutputLine = e.Data,
                    IsErrorOutput = true
                });
            }
        };

        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await WaitForProcessExitAsync(process, initMonitorCts, cancellationToken);

        try { await initializationMonitorTask; } catch (OperationCanceledException) { }

        await WaitForOutputStreamsAsync(outputComplete, errorComplete);

        if (currentAssistantMessage.Length > 0)
        {
            result.Messages.Add(new ExecutionMessage
            {
                Role = "assistant",
                Content = currentAssistantMessage.ToString(),
                Timestamp = DateTime.UtcNow
            });
        }

        result.Success = process.ExitCode == 0;
        result.Output = string.Join("\n", outputBuilder);

        // Override success if a system-level error was detected during stream parsing
        // (CLI may exit with code 0 even when the upstream provider is unavailable)
        if (_systemErrorDetected)
        {
            result.Success = false;
            result.IsSystemError = true;
            result.ErrorMessage ??= _systemErrorMessage;
        }

        var error = errorBuilder.ToString();

        // The CLI can quietly downgrade the permission mode and still exit 0. A job that
        // cannot write is useless to an orchestrator whose whole output is code changes,
        // and reporting it as success is worse than failing: it looks like the work was
        // done. Fail it here, with the reason, so it is visible and stops the idea loop.
        if (error.Contains(PermissionModeDowngradedMarker, StringComparison.OrdinalIgnoreCase))
        {
            result.Success = false;
            result.ErrorMessage =
                "Claude refused to run with bypassPermissions and fell back to manual approval, " +
                "so no file could be written. " + ProviderFailureClassifier.Summarize(error);
        }
        if (!result.Success && !string.IsNullOrEmpty(error))
        {
            // A CLI crash prints its own bundled stack trace; show the line that says what
            // went wrong rather than a screenful of minified JavaScript.
            result.ErrorMessage = ProviderFailureClassifier.Summarize(error) ?? error;
        }

        // Fall back to scraping stderr for limit warnings. Structured "rate_limit_event"
        // messages are authoritative, so anything found here is merged in behind them
        // rather than replacing them.
        if (!string.IsNullOrEmpty(error))
        {
            var usageLimits = ClaudeUsageParser.ParseLimitSignals(error);
            if (usageLimits != null)
            {
                // The structured reading goes second so it wins wherever both describe a window.
                result.DetectedUsageLimits = result.DetectedUsageLimits == null
                    ? usageLimits
                    : UsageLimitWindowHelper.Merge(usageLimits, result.DetectedUsageLimits);
                _lastObservedUsageLimits = result.DetectedUsageLimits;
            }
        }

        // Final fallback: if no result event provided tokens, use accumulated from assistant messages
        if (!result.InputTokens.HasValue && _hasAccumulatedTokens && _accumulatedInputTokens > 0)
        {
            result.InputTokens = _accumulatedInputTokens;
        }
        if (!result.OutputTokens.HasValue && _hasAccumulatedTokens && _accumulatedOutputTokens > 0)
        {
            result.OutputTokens = _accumulatedOutputTokens;
        }

        return result;
    }

    /// <summary>
    /// Builds the CLI argument list for Claude Code execution.
    /// Internal for unit testing — validates only supported flags are emitted.
    /// </summary>
    /// <summary>
    /// Records Claude Code's workspace trust for the checkout. In -p mode the CLI never asks, and
    /// in a folder nobody trusted interactively it keeps hooks and project settings env off and
    /// ignores settings committed under .claude/. Jobs already approve every tool, so trust adds
    /// nothing they couldn't do; with a narrower permission mode it is left alone. The config file
    /// comes from the child's environment (CLAUDE_CONFIG_DIR, then HOME). Internal for unit testing.
    /// </summary>
    internal ClaudeWorkspaceTrust.Result? EnsureWorkspaceTrust(string workingDirectory)
    {
        if (CheckoutSafety.Find(workingDirectory) != null
            || !string.Equals(CurrentPermissionMode ?? "bypassPermissions", "bypassPermissions", StringComparison.Ordinal))
        {
            return null;
        }

        var configFilePath = ClaudeWorkspaceTrust.ResolveConfigFilePath(GetEffectiveEnvironmentVariables());
        return configFilePath == null ? null : ClaudeWorkspaceTrust.EnsureTrusted(configFilePath, workingDirectory);
    }

    private static void ReportWorkspaceTrust(ClaudeWorkspaceTrust.Result? trust, IProgress<ExecutionProgress>? progress)
    {
        var line = trust?.Outcome switch
        {
            ClaudeWorkspaceTrust.Outcome.Trusted =>
                $"[System] Trusted {trust.Value.TrustKey} in Claude Code ({trust.Value.ConfigFilePath}) so its hooks and project settings load.",
            ClaudeWorkspaceTrust.Outcome.LockBusy or ClaudeWorkspaceTrust.Outcome.Failed =>
                $"[System] Could not record Claude Code workspace trust for {trust.Value.TrustKey ?? "the working directory"}: {trust.Value.Detail}. The run continues untrusted.",
            _ => null
        };

        if (line != null)
        {
            progress?.Report(new ExecutionProgress { OutputLine = line, IsStreaming = true });
        }
    }

    /// <summary>
    /// Without workspace trust Claude Code (2.1.358) still runs a repository's hooks in -p mode and
    /// applies the env in its .claude/settings.json, ANTHROPIC_BASE_URL included. Loading only the
    /// user's settings stops both but also drops CLAUDE.md, so the checkout is named as an extra
    /// directory, whose CLAUDE.md does load. The user's own hooks are off too: they expect the host.
    /// </summary>
    protected override void IgnoreRepositorySettings(System.Diagnostics.ProcessStartInfo startInfo)
    {
        startInfo.Environment["CLAUDE_CODE_ADDITIONAL_DIRECTORIES_CLAUDE_MD"] = "1";
        AppendArguments(startInfo,
            "--setting-sources", "user",
            "--settings", "{\"disableAllHooks\":true}",
            "--add-dir", startInfo.WorkingDirectory);
    }

    internal List<string> BuildCliArgs(string prompt, string? sessionId, string? workingDirectory = null)
    {
        var args = new List<string>
        {
            "-p",
            prompt,
            "--output-format",
            "stream-json",
            "--verbose",
            "--permission-mode",
            CurrentPermissionMode ?? "bypassPermissions"
        };

        if (!string.IsNullOrEmpty(sessionId))
        {
            args.Add("--resume");
            args.Add(sessionId);

            // Fork from the resumed session instead of continuing it (v2.1+).
            if (CurrentForkSession && SupportsCliVersion(ForkSessionVersion))
            {
                args.Add("--fork-session");
            }

            AddAllowAccountSwitch(args);
        }
        else if (CurrentContinueLastSession)
        {
            args.Add("--continue");

            if (CurrentForkSession && SupportsCliVersion(ForkSessionVersion))
            {
                args.Add("--fork-session");
            }

            AddAllowAccountSwitch(args);
        }
        else if (!string.IsNullOrEmpty(CurrentPreassignedSessionId) && SupportsCliVersion(SessionIdVersion))
        {
            // Fresh session with a UUID pre-assigned by VibeSwarm (v2.1.86+).
            args.Add("--session-id");
            args.Add(CurrentPreassignedSessionId);
        }

        // Model selection (e.g., --model opus, --model sonnet)
        if (!string.IsNullOrEmpty(CurrentModel))
        {
            args.Add("--model");
            args.Add(CurrentModel);
        }

        // Automatic fallback model on overload (print mode).
        if (!string.IsNullOrEmpty(CurrentFallbackModel) && SupportsCliVersion(FallbackModelVersion))
        {
            args.Add("--fallback-model");
            args.Add(CurrentFallbackModel);
        }

        // Advisor model for the server-side advisor tool. The CLI skips an advisor weaker than
        // the job's model and logs it, so a mismatched pair never fails a run. Once the advisor is
        // retired the hidden flag does nothing, and a CLI that drops it would refuse to launch.
        if (!string.IsNullOrEmpty(_advisorModel)
            && SupportsCliVersion(AdvisorVersion)
            && !ProviderCapabilities.IsAdvisorRetired(UtcNow()))
        {
            args.Add("--advisor");
            args.Add(_advisorModel);
        }

        // Display name for the session (enables `claude --resume <name>` for debugging). Only a
        // new session is named, so later turns that resume it keep the name it started with.
        if (!string.IsNullOrEmpty(CurrentSessionName)
            && string.IsNullOrEmpty(sessionId)
            && !CurrentContinueLastSession
            && SupportsCliVersion(SessionNameVersion))
        {
            args.Add("--name");
            args.Add(CurrentSessionName);
        }

        // Bare mode reduces Claude Code startup overhead and disables implicit local context loading.
        // It also stops the CLI reading the OAuth login, so without an API key every run answers
        // "Not logged in" — only honour the request when there is a key to authenticate with.
        if (SupportsCliVersion(BareModeVersion) && CurrentUseBareMode && _hasApiKey)
        {
            args.Add("--bare");
        }

        // Agent selection (v2.1.64+, e.g., --agent my-agent)
        if (SupportsCliVersion(AgentVersion) && !string.IsNullOrWhiteSpace(CurrentAgent))
        {
            args.Add("--agent");
            args.Add(CurrentAgent.Trim());
        }

        // System prompt override
        if (!string.IsNullOrEmpty(CurrentSystemPrompt))
        {
            args.Add("--system-prompt");
            args.Add(CurrentSystemPrompt);
        }

        // Append to system prompt (used for injecting skills/instructions)
        if (!string.IsNullOrEmpty(CurrentAppendSystemPrompt))
        {
            args.Add("--append-system-prompt");
            args.Add(CurrentAppendSystemPrompt);
        }

        // Append system prompt from file (avoids CLI arg-length limits for large prompts).
        if (!string.IsNullOrEmpty(CurrentAppendSystemPromptFile) && SupportsCliVersion(AppendSystemPromptFileVersion))
        {
            args.Add("--append-system-prompt-file");
            args.Add(CurrentAppendSystemPromptFile);
        }

        // Since 2.1.267 a resumed conversation reuses the system prompt recorded on its first run and
        // ignores the text passed now, so a follow-up would lose this run's rules (restored prior work,
        // current project memory). Render it fresh from this run's flags instead.
        var resumesSession = !string.IsNullOrEmpty(sessionId) || CurrentContinueLastSession;
        var passesSystemPrompt = !string.IsNullOrEmpty(CurrentSystemPrompt)
            || !string.IsNullOrEmpty(CurrentAppendSystemPrompt)
            || !string.IsNullOrEmpty(CurrentAppendSystemPromptFile);
        if (resumesSession && passesSystemPrompt && SupportsCliVersion(SystemPromptSnapshotVersion))
        {
            args.Add("--system-prompt-snapshot");
            args.Add("off");
        }

        // Move dynamic (per-machine/per-run) system prompt sections into the first user message so the
        // static system prompt stays cacheable across dispatched runs (v2.1.98+).
        if (CurrentExcludeDynamicSystemPromptSections && SupportsCliVersion(ExcludeDynamicSystemPromptVersion))
        {
            args.Add("--exclude-dynamic-system-prompt-sections");
        }

        // Max turns limit
        if (CurrentMaxTurns.HasValue)
        {
            args.Add("--max-turns");
            args.Add(CurrentMaxTurns.Value.ToString());
        }

        // Additional working directories
        if (CurrentAdditionalDirectories != null)
        {
            foreach (var dir in CurrentAdditionalDirectories
                .Where(static dir => !string.IsNullOrWhiteSpace(dir))
                .Select(static dir => dir.Trim())
                .Distinct(StringComparer.Ordinal))
            {
                args.Add("--add-dir");
                args.Add(dir);
            }
        }

        // Tool restrictions
        // One comma-separated value: 2.1.336 stops the launch on some lists given as several values.
        if (CurrentAllowedTools != null && CurrentAllowedTools.Count > 0)
        {
            args.Add("--tools");
            args.Add(string.Join(",", CurrentAllowedTools));
        }

        // Disallowed tools (v2.1.0+)
        if (SupportsCliVersion(DisallowedToolsVersion))
        {
            foreach (var tool in (CurrentDisallowedTools ?? []).Concat(UnattendedDisallowedTools).Distinct(StringComparer.Ordinal))
            {
                args.Add("--disallowed-tools");
                args.Add(tool);
            }
        }

        // Maximum budget in USD for cost control (v2.0.28+)
        if (SupportsCliVersion(MaxBudgetVersion) && CurrentMaxBudgetUsd.HasValue)
        {
            args.Add("--max-budget-usd");
            args.Add(CurrentMaxBudgetUsd.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // Isolated git worktree mode (v2.1.49+)
        if (SupportsCliVersion(WorktreeVersion) && CurrentUseWorktree)
        {
            args.Add("--worktree");
        }

        // Resume from PR (v2.1.27+)
        if (SupportsCliVersion(FromPullRequestVersion) && !string.IsNullOrEmpty(CurrentFromPullRequest))
        {
            args.Add("--from-pr");
            args.Add(CurrentFromPullRequest);
        }

        // Initialization mode for setup hooks (v2.1.10+)
        if (SupportsCliVersion(InitModeVersion) && !string.IsNullOrEmpty(CurrentInitMode))
        {
            args.Add($"--{CurrentInitMode}");
        }

        // Reasoning effort level (v2.1.63+). The CLI accepts low/medium/high/xhigh/max. It does
        // not reject anything else: 2.1.287 prints "Unknown --effort value 'standard' — ignoring
        // it" and runs at the default effort, so a wrong value fails silently. "standard" was
        // stored by older VibeSwarm builds and is translated rather than passed through.
        var rawEffort = CurrentReasoningEffort?.Trim().ToLowerInvariant();
        if (string.Equals(rawEffort, "standard", StringComparison.Ordinal))
        {
            rawEffort = "medium";
        }
        var reasoningEffort = NormalizeReasoningEffort(rawEffort, "low", "medium", "high", "xhigh", "max");
        if (SupportsCliVersion(ReasoningEffortVersion) && !string.IsNullOrEmpty(reasoningEffort))
        {
            args.Add("--effort");
            args.Add(reasoningEffort);
        }

        // Strict mode loads only the MCP servers named here: VibeSwarm's own and the repository's
        // .mcp.json. Personal servers in ~/.claude.json are left out; one measured 28 KB of
        // instructions in every request.
        var strictMcp = CurrentStrictMcpConfig && SupportsCliVersion(StrictMcpConfigVersion);
        var mcpConfigs = new List<string>();
        if (!string.IsNullOrEmpty(CurrentMcpConfigPath))
        {
            mcpConfigs.Add(CurrentMcpConfigPath);
        }
        if (strictMcp && !string.IsNullOrEmpty(workingDirectory) && CheckoutSafety.Find(workingDirectory) == null)
        {
            var repositoryMcpConfig = Path.Combine(workingDirectory, ".mcp.json");
            if (File.Exists(repositoryMcpConfig))
            {
                mcpConfigs.Add(repositoryMcpConfig);
            }
        }
        if (mcpConfigs.Count > 0)
        {
            args.Add("--mcp-config");
            args.AddRange(mcpConfigs);
        }
        if (strictMcp)
        {
            args.Add("--strict-mcp-config");
        }

        // Explicit settings sources for reproducible dispatch across worker hosts.
        if (!string.IsNullOrEmpty(CurrentSettingSources) && SupportsCliVersion(SettingSourcesVersion))
        {
            args.Add("--setting-sources");
            args.Add(CurrentSettingSources);
        }

        // Skip writing this session to disk (preflight / planning calls).
        if (CurrentNoSessionPersistence && SupportsCliVersion(NoSessionPersistenceVersion))
        {
            args.Add("--no-session-persistence");
        }

        // Include hook lifecycle events in stream-json output.
        if (CurrentIncludeHookEvents && SupportsCliVersion(IncludeHookEventsVersion))
        {
            args.Add("--include-hook-events");
        }

        // Structured output validation. --json-schema requires --output-format json, but our base args already
        // set --output-format stream-json. Only emit --json-schema when the caller has explicitly overridden
        // the output format to json via CurrentOutputFormat.
        if (!string.IsNullOrEmpty(CurrentJsonSchema)
            && SupportsCliVersion(JsonSchemaVersion)
            && string.Equals(CurrentOutputFormat, "json", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--json-schema");
            args.Add(CurrentJsonSchema);
        }

        if (CurrentAdditionalArgs != null)
        {
            args.AddRange(CurrentAdditionalArgs);
        }

        return args;
    }

    private async Task EnsureCachedCliVersionAsync(CancellationToken cancellationToken)
    {
        if (_cachedCliVersion != null)
        {
            return;
        }

        var versionString = await GetCliVersionAsync(GetExecutablePath(), cancellationToken: cancellationToken);
        _cachedCliVersion = ParseCliVersion(versionString);
    }

    private bool SupportsCliVersion(Version minimumVersion)
        => _cachedCliVersion != null && _cachedCliVersion >= minimumVersion;

    /// <summary>
    /// Lets a resumed or continued session go on under the current sign-in. Since 2.1.348
    /// 'claude -p' also stops before a Claude plan's session continues on a Console API key,
    /// and the changelog names only this flag (or --fork-session) as the way past it, not
    /// CLAUDE_CODE_DISABLE_ACCOUNT_DIALOG.
    /// </summary>
    private void AddAllowAccountSwitch(List<string> args)
    {
        if (SupportsCliVersion(AllowAccountSwitchVersion))
        {
            args.Add("--allow-account-switch");
        }
    }

    internal static Version? ParseCliVersion(string? versionString)
    {
        if (string.IsNullOrWhiteSpace(versionString))
        {
            return null;
        }

        var firstToken = versionString
            .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(firstToken))
        {
            return null;
        }

        var cleaned = firstToken.TrimStart('v').Split('-')[0].Split('+')[0].Trim();
        return Version.TryParse(cleaned, out var version) ? version : null;
    }

    // Accumulated token usage across all assistant message events
    private int _accumulatedInputTokens = 0;
    private int _accumulatedOutputTokens = 0;
    private bool _hasAccumulatedTokens = false;

    // System error detection during stream parsing
    private bool _systemErrorDetected = false;
    private string? _systemErrorMessage = null;
    private readonly Dictionary<string, string> toolNamesById = new(StringComparer.Ordinal);

    internal void ProcessStreamEvent(
        ClaudeStreamEvent evt,
        ExecutionResult result,
        System.Text.StringBuilder currentMessage,
        IProgress<ExecutionProgress>? progress,
        Dictionary<string, string> toolNamesById)
    {
        switch (evt.Type)
        {
            case "system":
                if (!string.IsNullOrEmpty(evt.SessionId))
                {
                    result.SessionId = evt.SessionId;
                    progress?.Report(new ExecutionProgress
                    {
                        SessionId = evt.SessionId,
                        IsStreaming = false
                    });
                }
                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = "Initializing...",
                    IsStreaming = false
                });
                break;

            case "rate_limit_event":
                // Structured usage limits, emitted after each request. Merged rather than replaced
                // so a later event reporting only one window doesn't discard the others, while
                // each window it does report takes the later figure.
                var streamedLimits = ClaudeUsageParser.ParseRateLimitEvent(evt.RateLimitInfo);
                if (streamedLimits != null)
                {
                    result.DetectedUsageLimits = result.DetectedUsageLimits == null
                        ? streamedLimits
                        : UsageLimitWindowHelper.Merge(result.DetectedUsageLimits, streamedLimits);
                    _lastObservedUsageLimits = result.DetectedUsageLimits;

                    if (streamedLimits.IsLimitReached)
                    {
                        progress?.Report(new ExecutionProgress
                        {
                            CurrentMessage = "Provider usage limit reached",
                            IsStreaming = false
                        });
                    }
                }
                break;

            case "assistant":
                // Check for root-level error on assistant events (e.g., model unavailable)
                if (!string.IsNullOrEmpty(evt.Error))
                {
                    _systemErrorDetected = true;
                    var errorText = evt.Message?.Content?.FirstOrDefault(c => c.Type == "text")?.Text;
                    _systemErrorMessage = errorText ?? $"System error: {evt.Error}";
                    result.Success = false;
                    result.ErrorMessage = _systemErrorMessage;
                    result.IsSystemError = true;
                    result.Messages.Add(new ExecutionMessage
                    {
                        Role = "system",
                        Content = $"[Error] {_systemErrorMessage}",
                        Timestamp = DateTime.UtcNow
                    });
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = $"System error: {_systemErrorMessage}",
                        IsStreaming = false
                    });
                    break;
                }

                // Accumulate token usage from each assistant message event
                if (evt.Message?.Usage != null)
                {
                    if (evt.Message.Usage.InputTokens.HasValue)
                    {
                        _accumulatedInputTokens += evt.Message.Usage.InputTokens.Value;
                        _hasAccumulatedTokens = true;
                    }
                    if (evt.Message.Usage.OutputTokens.HasValue)
                    {
                        _accumulatedOutputTokens += evt.Message.Usage.OutputTokens.Value;
                        _hasAccumulatedTokens = true;
                    }
                }
                if (evt.Message?.Content != null)
                {
                    if (!string.IsNullOrEmpty(evt.Message.Model))
                    {
                        result.ModelUsed = evt.Message.Model;
                    }

                    foreach (var content in evt.Message.Content)
                    {
                        if (content.Type == "text" && !string.IsNullOrEmpty(content.Text))
                        {
                            currentMessage.Append(content.Text);
                            progress?.Report(new ExecutionProgress
                            {
                                CurrentMessage = content.Text.Length > 100
                                    ? content.Text[..100] + "..."
                                    : content.Text,
                                IsStreaming = true
                            });
                        }
                        else if (content.Type == "thinking" && !string.IsNullOrEmpty(content.Thinking))
                        {
                            // Interleaved thinking blocks (ultrathink, v1.0.0+)
                            result.Messages.Add(new ExecutionMessage
                            {
                                Role = "thinking",
                                Content = content.Thinking,
                                Timestamp = DateTime.UtcNow
                            });
                            progress?.Report(new ExecutionProgress
                            {
                                CurrentMessage = "Thinking...",
                                IsStreaming = true
                            });
                        }
                        else if (content.Type == "tool_use")
                        {
                            if (currentMessage.Length > 0)
                            {
                                result.Messages.Add(new ExecutionMessage
                                {
                                    Role = "assistant",
                                    Content = currentMessage.ToString(),
                                    Timestamp = DateTime.UtcNow
                                });
                                currentMessage.Clear();
                            }

                            result.Messages.Add(new ExecutionMessage
                            {
                                Role = "tool_use",
                                Content = content.Name ?? "unknown",
                                ToolName = content.Name,
                                ToolInput = content.Input?.ToString(),
                                Timestamp = DateTime.UtcNow
                            });
                            if (!string.IsNullOrWhiteSpace(content.Id) && !string.IsNullOrWhiteSpace(content.Name))
                            {
                                toolNamesById[content.Id] = content.Name;
                            }
                            progress?.Report(new ExecutionProgress
                            {
                                ToolName = content.Name,
                                IsStreaming = false
                            });
                        }
                    }
                }
                if (!string.IsNullOrEmpty(evt.SessionId))
                {
                    result.SessionId = evt.SessionId;
                    progress?.Report(new ExecutionProgress
                    {
                        SessionId = evt.SessionId,
                        IsStreaming = false
                    });
                }
                break;

            case "user":
                if (evt.Message?.Content != null)
                {
                    foreach (var content in evt.Message.Content)
                    {
                        if (content.Type == "tool_result")
                        {
                            var resolvedToolName = !string.IsNullOrWhiteSpace(content.ToolUseId)
                                && toolNamesById.TryGetValue(content.ToolUseId, out var toolName)
                                ? toolName
                                : content.ToolUseId;
                            var toolResult = ToolResultReader.ReadClaude(content.Content);
                            result.Messages.Add(new ExecutionMessage
                            {
                                Role = content.IsError == true ? "tool_error" : "tool_result",
                                Content = toolResult.Text ?? "",
                                ToolName = resolvedToolName,
                                ToolOutput = toolResult.Text,
                                Images = toolResult.Images,
                                Timestamp = DateTime.UtcNow
                            });
                        }
                    }
                }
                break;

            case "result":
                // Check for system-level errors (is_error: true with zero tokens)
                if (evt.IsError == true)
                {
                    _systemErrorDetected = true;
                    _systemErrorMessage ??= evt.Result ?? "Provider returned a system error";
                    result.Success = false;
                    result.ErrorMessage = _systemErrorMessage;
                    result.IsSystemError = true;
                    result.Messages.Add(new ExecutionMessage
                    {
                        Role = "system",
                        Content = $"[Error] {_systemErrorMessage}",
                        Timestamp = DateTime.UtcNow
                    });
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = $"System error: {_systemErrorMessage}",
                        IsStreaming = false
                    });
                }

                if (evt.TotalCostUsd.HasValue)
                {
                    result.CostUsd = evt.TotalCostUsd;
                }
                else if (evt.CostUsd.HasValue)
                {
                    result.CostUsd = evt.CostUsd;
                }
                // Try nested usage object first
                if (evt.Usage != null)
                {
                    result.InputTokens = evt.Usage.InputTokens;
                    result.OutputTokens = evt.Usage.OutputTokens;
                }
                // Fall back to flat token fields on the result event
                if (!result.InputTokens.HasValue && evt.InputTokens.HasValue)
                {
                    result.InputTokens = evt.InputTokens;
                }
                if (!result.OutputTokens.HasValue && evt.OutputTokens.HasValue)
                {
                    result.OutputTokens = evt.OutputTokens;
                }
                // Fall back to accumulated tokens from assistant message events
                if (!result.InputTokens.HasValue && _hasAccumulatedTokens)
                {
                    result.InputTokens = _accumulatedInputTokens;
                }
                if (!result.OutputTokens.HasValue && _hasAccumulatedTokens)
                {
                    result.OutputTokens = _accumulatedOutputTokens;
                }
                if (!string.IsNullOrEmpty(evt.SessionId))
                {
                    result.SessionId = evt.SessionId;
                    progress?.Report(new ExecutionProgress
                    {
                        SessionId = evt.SessionId,
                        IsStreaming = false
                    });
                }
                if (!string.IsNullOrEmpty(evt.Result))
                {
                    result.Output = evt.Result;
                }
                break;
        }
    }

    private async Task<string> ExecuteCliAsync(string prompt, string? sessionId, CancellationToken cancellationToken)
    {
        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            throw new InvalidOperationException("Claude executable path is not configured.");
        }

        var args = $"-p \"{EscapeCliArgument(prompt)}\"";
        if (!string.IsNullOrEmpty(sessionId))
        {
            args += $" --resume {sessionId}";
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = execPath,
            Arguments = args
        };

        PlatformHelper.ConfigureForCrossPlatform(startInfo);

        if (!string.IsNullOrEmpty(WorkingDirectory))
        {
            startInfo.WorkingDirectory = WorkingDirectory;
        }

        ProtectCheckout(startInfo);
        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = await process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0 && !string.IsNullOrEmpty(error))
        {
            throw new InvalidOperationException($"Claude execution failed: {error}");
        }

        return output;
    }

    public override async Task<ProviderInfo> GetProviderInfoAsync(CancellationToken cancellationToken = default)
    {
        var info = new ProviderInfo
        {
            // Aliases come first: Claude Code points each at the newest model of its line, so a job
            // that picks one keeps up without a model refresh. Pinned IDs follow for jobs that must
            // not move.
            AvailableModels = new List<string>
            {
                "sonnet",
                "opus",
                "haiku",
                "fable",
                "claude-fable-5-2",
                "claude-opus-5-6",
                "claude-sonnet-5-6",
                "claude-opus-5-5",
                "claude-sonnet-5-5",
                "claude-haiku-5-5",
                "claude-opus-4-7",
                "claude-sonnet-4-6",
                "claude-opus-4-6",
                "claude-haiku-4-5",
            },
            AvailableAgents = new List<AgentInfo>
            {
                new() { Name = "default", Description = "Default Claude Code agent with full capabilities", IsDefault = true }
            },
            Pricing = new PricingInfo
            {
                // Claude Sonnet 5.6 rates; the other models are multiples of them.
                InputTokenPricePerMillion = 2.00m,
                OutputTokenPricePerMillion = 10.00m,
                Currency = "USD",
                ModelMultipliers = new Dictionary<string, decimal>
                {
                    ["sonnet"] = 1.0m,
                    ["opus"] = 2.0m,
                    ["haiku"] = 0.05m,
                    ["fable"] = 4.0m,
                    ["claude-fable-5-2"] = 4.0m,
                    ["claude-opus-5-6"] = 2.0m,
                    ["claude-sonnet-5-6"] = 1.0m,
                    ["claude-opus-5-5"] = 2.0m,
                    ["claude-sonnet-5-5"] = 1.0m,
                    ["claude-haiku-5-5"] = 0.05m,
                    ["claude-opus-4-7"] = 2.5m,
                    ["claude-sonnet-4-6"] = 1.5m,
                    ["claude-opus-4-6"] = 2.5m,
                    ["claude-haiku-4-5"] = 0.5m,
                }
            },
            ModelRetirementDates = new Dictionary<string, DateTime>
            {
                ["claude-haiku-3"] = new DateTime(2026, 4, 19, 0, 0, 0, DateTimeKind.Utc),
                ["claude-3-haiku-20240307"] = new DateTime(2026, 4, 19, 0, 0, 0, DateTimeKind.Utc),
                ["claude-sonnet-4"] = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
                ["claude-sonnet-4-20250514"] = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
                ["claude-opus-4"] = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
                ["claude-opus-4-20250514"] = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
            },
            AdditionalInfo = new Dictionary<string, object>
            {
                ["isAvailable"] = true
            }
        };

        if (ConnectionMode == ProviderConnectionMode.CLI)
        {
            info.Version = await GetCliVersionAsync(GetExecutablePath(), cancellationToken: cancellationToken);
        }

        return info;
    }

    /// <summary>
    /// Asks the CLI for current usage by making the smallest possible request and reading the
    /// "rate_limit_event" it emits along the way.
    /// </summary>
    /// <remarks>
    /// There is no read-only way to do this: Claude Code has no usage subcommand, the
    /// documented statusline "rate_limits" contract does not fire in -p mode, and session
    /// transcripts do not persist the figures. So this deliberately spends one trivial turn.
    /// Tools are disabled and turns capped at one to keep that as small as it can be.
    /// </remarks>
    public override async Task<UsageLimits?> RefreshUsageLimitsAsync(CancellationToken cancellationToken = default)
    {
        if (ConnectionMode != ProviderConnectionMode.CLI)
        {
            return null;
        }

        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            return null;
        }

        // "--tools ''" is what removes the tool definitions; "--allowed-tools ''" only changes
        // which tools skip the permission prompt, so all ~40 still went out with the request.
        // --strict-mcp-config with no --mcp-config drops every MCP server, including the
        // account's claude.ai connectors, and the probe is not worth keeping as a session.
        var args = new List<string>
        {
            "-p", UsageProbePrompt,
            "--output-format", "stream-json",
            "--verbose",
            "--max-turns", "1",
            "--tools", string.Empty,
            "--strict-mcp-config",
            "--no-session-persistence"
        };

        // Windows are reported per model — a Fable run reports an overage window a Haiku run
        // does not — so probe with whatever this provider actually runs.
        var probeModel = CurrentModel ?? LastExecutedModel;
        if (!string.IsNullOrWhiteSpace(probeModel))
        {
            args.Add("--model");
            args.Add(probeModel);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = execPath,
            WorkingDirectory = WorkingDirectory ?? PlatformHelper.NeutralDirectory
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        PlatformHelper.ConfigureForCrossPlatform(startInfo);
        ProtectCheckout(startInfo);

        using var process = new Process { StartInfo = startInfo };
        using var timeoutCts = new CancellationTokenSource(UsageProbeTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        UsageLimits? limits = null;

        try
        {
            process.Start();
            process.StandardInput.Close();

            while (await process.StandardOutput.ReadLineAsync(linkedCts.Token) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line) || !line.Contains("rate_limit", StringComparison.Ordinal))
                {
                    continue;
                }

                ClaudeStreamEvent? streamEvent;
                try
                {
                    streamEvent = JsonSerializer.Deserialize<ClaudeStreamEvent>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                var parsed = ClaudeUsageParser.ParseRateLimitEvent(streamEvent?.RateLimitInfo);
                if (parsed != null)
                {
                    limits = limits == null ? parsed : UsageLimitWindowHelper.Merge(limits, parsed);
                }
            }

            await process.WaitForExitAsync(linkedCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { PlatformHelper.TryKillProcessTree(process.Id); } catch { }
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }
        catch
        {
            return null;
        }

        if (limits != null)
        {
            _lastObservedUsageLimits = limits;
        }

        return limits;
    }

    public override Task<UsageLimits> GetUsageLimitsAsync(CancellationToken cancellationToken = default)
    {
        if (_lastObservedUsageLimits != null)
        {
            return Task.FromResult(_lastObservedUsageLimits);
        }

        var limits = new UsageLimits
        {
            LimitType = UsageLimitType.SessionLimit,
            IsLimitReached = false,
            Message = "Session limits available via Claude CLI"
        };

        return Task.FromResult(limits);
    }

    public override async Task<SessionSummary> GetSessionSummaryAsync(
        string? sessionId,
        string? workingDirectory = null,
        string? fallbackOutput = null,
        CancellationToken cancellationToken = default)
    {
        // Summaries run on a fresh provider instance, so read the CLI version before the
        // arguments are built: --allow-account-switch is gated on it.
        if (!string.IsNullOrEmpty(sessionId) && ConnectionMode == ProviderConnectionMode.CLI)
        {
            await EnsureCachedCliVersionAsync(cancellationToken);
        }

        return await base.GetSessionSummaryAsync(sessionId, workingDirectory, fallbackOutput, cancellationToken);
    }

    protected internal override string? BuildSessionSummaryArgs(string sessionId)
        // --no-session-persistence keeps the summary turn out of the job's own transcript;
        // without it the summary request is appended to the session a follow-up would resume.
        => $"--resume {sessionId} -p \"{EscapeCliArgument(SessionSummaryPrompt)}\" --max-turns 1 --no-session-persistence"
            + (SupportsCliVersion(AllowAccountSwitchVersion) ? " --allow-account-switch" : string.Empty);

    protected internal override string? ExtractSessionSummary(string output) => CleanSummaryOutput(output);

    private static string CleanSummaryOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return string.Empty;

        try
        {
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var textContent = new System.Text.StringBuilder();

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;

                    if (root.TryGetProperty("type", out var typeProp) &&
                        typeProp.GetString() == "assistant")
                    {
                        if (root.TryGetProperty("message", out var messageProp) &&
                            messageProp.TryGetProperty("content", out var contentProp))
                        {
                            foreach (var content in contentProp.EnumerateArray())
                            {
                                if (content.TryGetProperty("type", out var contentType) &&
                                    contentType.GetString() == "text" &&
                                    content.TryGetProperty("text", out var textProp))
                                {
                                    textContent.Append(textProp.GetString());
                                }
                            }
                        }
                    }
                    else if (root.TryGetProperty("type", out var resultType) &&
                             resultType.GetString() == "result" &&
                             root.TryGetProperty("result", out var resultProp))
                    {
                        var result = resultProp.GetString();
                        if (!string.IsNullOrWhiteSpace(result))
                        {
                            textContent.Clear();
                            textContent.Append(result);
                        }
                    }
                }
                catch
                {
                    textContent.AppendLine(line);
                }
            }

            var text = textContent.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }
        catch
        {
            // Not JSON format
        }

        return output.Trim();
    }

    public override async Task<PromptResponse> GetPromptResponseAsync(
        string prompt,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            return PromptResponse.Fail("Claude executable path is not configured.");
        }

        var args = $"-p \"{EscapeCliArgument(prompt)}\"";
        return await ExecuteSimplePromptAsync(execPath, args, "Claude", workingDirectory, cancellationToken);
    }
}

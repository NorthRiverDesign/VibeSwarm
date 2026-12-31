using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Copilot;
using VibeSwarm.Shared.Providers.Claude;
using VibeSwarm.Shared.Providers.Copilot;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Web.Providers.Copilot;

namespace VibeSwarm.Shared.Providers;

/// <summary>
/// Provider implementation for GitHub Copilot CLI.
/// </summary>
public class CopilotProvider : CliProviderBase
{
    private const string DefaultExecutable = "copilot";

    /// <summary>
    /// Reads the CLI version ("GitHub Copilot CLI 1.0.125."). Every version-gated flag depends
    /// on it. 1.0.122 removed the old --binary-version flag: it now exits 1 with "unexpected
    /// argument", which left the version unknown and silently dropped JSON output, session ids
    /// and reasoning effort. --version works on every release.
    /// </summary>
    internal const string VersionArguments = "--version";
    private static readonly Version JsonOutputVersion = new(0, 0, 422);
    private static readonly Version BashEnvFlagVersion = new(0, 0, 418);
    private static readonly Version ReasoningEffortVersion = new(1, 0, 4);
    private static readonly Version AltScreenVersion = new(0, 0, 407);
    private static readonly Version AltScreenRemovedVersion = new(1, 0, 8);
    // All of the Tier 1/2 Copilot flags below are present in current v1.0.x; guard with a conservative gate.
    private static readonly Version ModernFlagsVersion = new(1, 0, 0);
    private static readonly Version SessionIdleTimeoutVersion = new(1, 0, 35);

    // Release numbers from the CLI's own changelog.json, not inferred.
    private static readonly Version SessionNameVersion = new(1, 0, 35);

    /// <summary>
    /// The longest session name the CLI takes. A longer one fails the run before it starts
    /// ("Session name must be 100 characters or less"), and a job's title can be twice that.
    /// </summary>
    internal const int MaxSessionNameLength = 100;
    private static readonly Version SessionIdVersion = new(1, 0, 51);

    // Flags first confirmed present on the verified release (see ProviderVersionReference).
    // Gated conservatively: Copilot rejects unknown flags outright, which would fail the job.
    private static readonly Version UsageOutputFileVersion = new(1, 0, 86);
    private static readonly Version ExtendedReasoningEffortVersion = new(1, 0, 86);
    private static readonly Version ContextTierVersion = new(1, 0, 86);

    private const string WorkspaceTrustEnvironmentVariable = "COPILOT_ALLOW_ALL";
    private UsageLimits? _lastObservedUsageLimits;

    // Path Copilot writes its end-of-session usage JSON to for the current run.
    private string? _usageOutputFilePath;

    // Cached CLI version for feature gating (populated on TestConnectionAsync)
    private Version? _cachedCliVersion;

    // Provider-level stall threshold mirrored into Copilot's --session-idle-timeout (v1.0.35+).
    private readonly int? _stallTimeoutSeconds;

    // System error detection during stream parsing (mirrors ClaudeProvider pattern)
    private bool _systemErrorDetected;
    private string? _systemErrorMessage;
    private readonly Dictionary<string, string> _toolNamesById = new(StringComparer.Ordinal);

    // Accumulated token usage from Claude-format assistant message events
    private int _accumulatedInputTokens;
    private int _accumulatedOutputTokens;
    private bool _hasAccumulatedTokens;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public override ProviderType Type => ProviderType.Copilot;

    // BYOK (Bring Your Own Key) config: when ApiEndpoint + ApiKey are both set, the CLI is run against
    // a non-GitHub provider via the COPILOT_PROVIDER_* env vars.
    private readonly string? _byokProviderEndpoint;
    private readonly string? _byokProviderKey;

    public CopilotProvider(Provider config)
        : base(config.Id, config.Name, ProviderConnectionMode.CLI, config.ExecutablePath, config.WorkingDirectory)
    {
        // Copilot CLI only supports CLI mode (no REST API)
        ConnectionMode = ProviderConnectionMode.CLI;

        var isByok = !string.IsNullOrWhiteSpace(config.ApiEndpoint) && !string.IsNullOrWhiteSpace(config.ApiKey);

        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            BaseEnvironmentVariables = new Dictionary<string, string>
            {
                ["GH_TOKEN"] = config.ApiKey,
                ["GITHUB_TOKEN"] = config.ApiKey
            };
        }

        if (isByok)
        {
            _byokProviderEndpoint = config.ApiEndpoint;
            _byokProviderKey = config.ApiKey;
        }

        _stallTimeoutSeconds = config.StallTimeoutSeconds;
    }

    private string GetExecutablePath() => ResolveExecutablePath(DefaultExecutable);
    protected override string? GetUpdateCommand() => GetExecutablePath();
    protected override string GetUpdateArguments() => "update";
    protected override string? GetDefaultExecutablePath() => GetExecutablePath();

    public override async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var connected = await TestCliConnectionAsync(GetExecutablePath(), "GitHub Copilot", VersionArguments, cancellationToken);
            if (connected && _cachedCliVersion == null)
            {
                var versionString = await GetCliVersionAsync(GetExecutablePath(), VersionArguments, cancellationToken);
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

    /// <summary>
    /// Parses a Copilot CLI version string into a <see cref="Version"/>. Accepts a bare version
    /// ("0.0.418", "v0.0.418-beta.1"), --version output ("GitHub Copilot CLI 1.0.125.") and the
    /// removed --binary-version output ("Copilot binary version: 1.0.91").
    /// Returns null if no version is found.
    /// </summary>
    internal static Version? ParseCliVersion(string? versionString)
    {
        if (string.IsNullOrWhiteSpace(versionString))
            return null;
        var match = Regex.Match(versionString, @"\d+\.\d+\.\d+");
        return match.Success && Version.TryParse(match.Value, out var version) ? version : null;
    }

    /// <summary>
    /// Every version-gated flag (JSON output, session ids, reasoning effort) depends on this, so
    /// it is loaded before each run rather than only by a connection test.
    /// </summary>
    private async Task EnsureCachedCliVersionAsync(CancellationToken cancellationToken)
    {
        if (_cachedCliVersion != null)
        {
            return;
        }

        var versionString = await GetCliVersionAsync(GetExecutablePath(), VersionArguments, cancellationToken);
        _cachedCliVersion = ParseCliVersion(versionString);
    }

    /// <summary>
    /// Disallowed tools are named the Claude Code way (Bash, Edit, Write). Copilot ignores names
    /// it doesn't know, so without this its planning stage could still edit files and run commands.
    /// </summary>
    internal static string MapToCopilotToolName(string tool) => tool switch
    {
        "Bash" => "shell",
        "Edit" or "Write" or "MultiEdit" or "NotebookEdit" => "write",
        _ => tool
    };

    /// <summary>
    /// Exposes the cached CLI version for unit testing.
    /// </summary>
    internal Version? CachedCliVersion
    {
        get => _cachedCliVersion;
        set => _cachedCliVersion = value;
    }

    public override async Task<string> ExecuteAsync(string prompt, CancellationToken cancellationToken = default)
    {
        return await ExecuteCliAsync(prompt, cancellationToken);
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
        EnsureBashEnvEnvironmentVariable();
        EnsureByokEnvironmentVariables();
        await EnsureCachedCliVersionAsync(cancellationToken);
        EnsureWorkspaceTrustEnvironmentVariable();

        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            return new ExecutionResult
            {
                Success = false,
                ErrorMessage = "GitHub Copilot CLI executable path is not configured."
            };
        }

        var result = new ExecutionResult { Messages = new List<ExecutionMessage>() };
        var effectiveWorkingDir = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory;

        // Reset system error and token accumulation state for this execution
        _systemErrorDetected = false;
        _systemErrorMessage = null;
        _accumulatedInputTokens = 0;
        _accumulatedOutputTokens = 0;
        _hasAccumulatedTokens = false;
        _toolNamesById.Clear();

        var args = BuildCliArgs(prompt, sessionId);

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
                ErrorMessage = $"Failed to start GitHub Copilot CLI process: {ex.Message}. " +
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

            // Check for premium request limit messages
            if (e.Data.Contains("premium request", StringComparison.OrdinalIgnoreCase) ||
                e.Data.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
                e.Data.Contains("limit exceeded", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = "Premium request limit detected",
                    IsStreaming = false
                });
            }

            try
            {
                var jsonEvent = ParseStreamEvent(e.Data);
                if (jsonEvent != null)
                {
                    ProcessStreamEvent(jsonEvent, result, currentAssistantMessage, progress, _toolNamesById);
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

                if (e.Data.Contains("premium", StringComparison.OrdinalIgnoreCase) ||
                    e.Data.Contains("limit", StringComparison.OrdinalIgnoreCase))
                {
                    result.ErrorMessage = e.Data;
                }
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
        if (!result.Success && !string.IsNullOrEmpty(error))
        {
            result.ErrorMessage = error;
        }

        // Parse usage data from stderr
        if (!string.IsNullOrEmpty(error))
        {
            ParseCopilotUsageFromStderr(error, result);
        }

        // Structured usage overrides anything scraped from stderr.
        ApplyUsageOutputFile(result);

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
    /// Builds the CLI argument list for GitHub Copilot execution.
    /// Internal for unit testing — validates only supported flags are emitted.
    /// </summary>
    internal List<string> BuildCliArgs(string prompt, string? sessionId)
    {
        // Copilot CLI does not support --system-prompt or --append-system-prompt flags.
        // Prepend any system prompt content into the main prompt using XML tags so the
        // agent still receives efficiency rules, build verification, and project memory.
        var effectivePrompt = FoldSystemPromptIntoPrompt(prompt, CurrentSystemPrompt, CurrentAppendSystemPrompt);

        // Build arguments for non-interactive execution
        // Reference: https://github.com/github/copilot-cli/blob/main/changelog.md
        var supportsJsonOutput = _cachedCliVersion != null && _cachedCliVersion >= JsonOutputVersion;
        var supportsModernFlags = _cachedCliVersion != null && _cachedCliVersion >= ModernFlagsVersion;

        var args = new List<string>
        {
            "-p",
            effectivePrompt,
        };

        // Permission strategy:
        //  - Default (no CopilotMode): preserve existing behavior (--yolo --autopilot) for backwards compatibility.
        //  - CopilotMode explicitly set → --mode <value> and --allow-all-tools --allow-all-paths so non-interactive
        //    dispatch still runs without prompts. Callers who want a stricter allowlist should use --available-tools
        //    (via CurrentAllowedTools) or additional args.
        if (!string.IsNullOrEmpty(CurrentCopilotMode))
        {
            args.Add("--mode");
            args.Add(CurrentCopilotMode);
            if (supportsModernFlags)
            {
                args.Add("--allow-all-tools");
                args.Add("--allow-all-paths");
            }
        }
        else
        {
            args.Add("--yolo");
            args.Add("--autopilot");
        }

        if (!supportsJsonOutput)
        {
            args.Add("--silent");
        }

        // Structured JSON output in prompt mode (v0.0.422+).
        // Skip on older or unknown versions to avoid passing an unsupported flag.
        if (supportsJsonOutput)
        {
            args.Add("--output-format");
            args.Add("json");
        }

        // Session resume support (v0.0.372+)
        if (!string.IsNullOrEmpty(sessionId))
        {
            args.Add("--resume");
            args.Add(sessionId);
        }
        else if (CurrentContinueLastSession)
        {
            args.Add("--continue");
        }
        else
        {
            // Fresh session with a UUID pre-assigned by VibeSwarm (v1.0.51+), so the job knows
            // its session before the first event and an interrupted run can still be resumed.
            if (!string.IsNullOrEmpty(CurrentPreassignedSessionId)
                && _cachedCliVersion != null
                && _cachedCliVersion >= SessionIdVersion)
            {
                args.Add("--session-id");
                args.Add(CurrentPreassignedSessionId);
            }

            // Name for `copilot --resume=<name>` (v1.0.35+). New sessions only: since 1.0.71
            // the CLI rejects --name alongside an existing session.
            if (!string.IsNullOrWhiteSpace(CurrentSessionName)
                && _cachedCliVersion != null
                && _cachedCliVersion >= SessionNameVersion)
            {
                var sessionName = CurrentSessionName.Trim();
                args.Add("--name");
                args.Add(sessionName.Length <= MaxSessionNameLength ? sessionName : sessionName[..MaxSessionNameLength].TrimEnd());
            }
        }

        // Model selection (v0.0.329+)
        if (!string.IsNullOrEmpty(CurrentModel))
        {
            args.Add("--model");
            args.Add(CurrentModel);
        }

        // Agent selection (v0.0.353+ for custom agents, v0.0.380+ in interactive)
        if (!string.IsNullOrEmpty(CurrentAgent))
        {
            args.Add("--agent");
            args.Add(CurrentAgent);
        }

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

        // Max autopilot continues limit
        if (CurrentMaxTurns.HasValue)
        {
            args.Add("--max-autopilot-continues");
            args.Add(CurrentMaxTurns.Value.ToString());
        }

        // Reasoning effort level (v1.0.4+). The value set widened to add none/minimal/max;
        // older CLIs only accept low/medium/high/xhigh and reject the rest, so the extra
        // values are gated separately.
        var supportsExtendedEffort = _cachedCliVersion != null && _cachedCliVersion >= ExtendedReasoningEffortVersion;
        var allowedEfforts = supportsExtendedEffort
            ? new[] { "none", "minimal", "low", "medium", "high", "xhigh", "max" }
            : ["low", "medium", "high", "xhigh"];

        var reasoningEffort = NormalizeReasoningEffort(CurrentReasoningEffort, allowedEfforts);
        if (!string.IsNullOrEmpty(reasoningEffort)
            && _cachedCliVersion != null
            && _cachedCliVersion >= ReasoningEffortVersion)
        {
            args.Add("--reasoning-effort");
            args.Add(reasoningEffort);
        }

        // Context window tier (v1.0.86+). Only pin the tier when the caller explicitly asked
        // to avoid large context; otherwise leave the user's persisted setting alone.
        if (CurrentDisableLargeContext
            && _cachedCliVersion != null
            && _cachedCliVersion >= ContextTierVersion)
        {
            args.Add("--context");
            args.Add("default");
        }

        // Structured end-of-session usage (v1.0.86+). Far more reliable than scraping the
        // "Est. N Premium requests" line off stderr, which only appears in some output modes.
        if (_cachedCliVersion != null && _cachedCliVersion >= UsageOutputFileVersion)
        {
            _usageOutputFilePath = Path.Combine(
                Path.GetTempPath(),
                $"vibeswarm-copilot-usage-{Guid.NewGuid():N}.json");
            args.Add("--usage-output-file");
            args.Add(_usageOutputFilePath);
        }

        // Alt-screen buffer mode existed from v0.0.407 through v1.0.7 and was removed in v1.0.8
        // ("alt screen always enabled" — passing the flag on later versions is rejected).
        if (CurrentUseAltScreen
            && _cachedCliVersion != null
            && _cachedCliVersion >= AltScreenVersion
            && _cachedCliVersion < AltScreenRemovedVersion)
        {
            args.Add("--alt-screen");
            args.Add("on");
        }

        // Mirror the provider-level stall threshold into Copilot's idle timeout (v1.0.35+).
        if (_stallTimeoutSeconds is > 0
            && _cachedCliVersion != null
            && _cachedCliVersion >= SessionIdleTimeoutVersion)
        {
            args.Add("--session-idle-timeout");
            args.Add(_stallTimeoutSeconds.Value.ToString());
        }

        // Copilot 1.0.15 accepts only "on"/"off" for --bash-env.
        // Inject the generated file path through the standard BASH_ENV environment variable and
        // enable loading with "--bash-env on" on versions where the flag is known to exist.
        if (!string.IsNullOrEmpty(CurrentBashEnvPath)
            && _cachedCliVersion != null
            && _cachedCliVersion >= BashEnvFlagVersion)
        {
            args.Add("--bash-env");
            args.Add("on");
        }

        // Disable mouse input for headless/non-interactive jobs
        args.Add("--no-mouse");

        // Tool filtering (v0.0.370+)
        if (CurrentAllowedTools != null && CurrentAllowedTools.Count > 0)
        {
            foreach (var tool in CurrentAllowedTools)
            {
                args.Add("--available-tools");
                args.Add(tool);
            }
        }
        if (CurrentExcludedTools != null && CurrentExcludedTools.Count > 0)
        {
            foreach (var tool in CurrentExcludedTools)
            {
                args.Add("--excluded-tools");
                args.Add(tool);
            }
        }

        // Denied tools
        if (CurrentDisallowedTools != null && CurrentDisallowedTools.Count > 0)
        {
            foreach (var tool in CurrentDisallowedTools.Select(MapToCopilotToolName).Distinct(StringComparer.Ordinal))
            {
                args.Add("--deny-tool");
                args.Add(tool);
            }
        }

        // Redact secret env var values from captured output (safer than trusting stdout scrubbing).
        if (supportsModernFlags)
        {
            var secretNames = BuildSecretEnvVarList();
            if (secretNames.Count > 0)
            {
                args.Add("--secret-env-vars");
                args.Add(string.Join(",", secretNames));
            }

            if (CurrentDisableCustomInstructions)
            {
                args.Add("--no-custom-instructions");
            }

            if (CurrentDisableAskUser)
            {
                args.Add("--no-ask-user");
            }

            if (CurrentDisableBuiltinMcps)
            {
                args.Add("--disable-builtin-mcps");
            }

            if (CurrentDisabledMcpServers != null)
            {
                foreach (var name in CurrentDisabledMcpServers
                    .Where(static n => !string.IsNullOrWhiteSpace(n))
                    .Select(static n => n.Trim()))
                {
                    args.Add("--disable-mcp-server");
                    args.Add(name);
                }
            }

            if (CurrentAllowedUrls != null)
            {
                foreach (var url in CurrentAllowedUrls
                    .Where(static u => !string.IsNullOrWhiteSpace(u))
                    .Select(static u => u.Trim()))
                {
                    args.Add("--allow-url");
                    args.Add(url);
                }
            }

            if (CurrentDeniedUrls != null)
            {
                foreach (var url in CurrentDeniedUrls
                    .Where(static u => !string.IsNullOrWhiteSpace(u))
                    .Select(static u => u.Trim()))
                {
                    args.Add("--deny-url");
                    args.Add(url);
                }
            }

            if (CurrentGitHubMcpToolsets != null)
            {
                foreach (var toolset in CurrentGitHubMcpToolsets
                    .Where(static t => !string.IsNullOrWhiteSpace(t))
                    .Select(static t => t.Trim()))
                {
                    args.Add("--add-github-mcp-toolset");
                    args.Add(toolset);
                }
            }

            if (CurrentGitHubMcpTools != null)
            {
                foreach (var tool in CurrentGitHubMcpTools
                    .Where(static t => !string.IsNullOrWhiteSpace(t))
                    .Select(static t => t.Trim()))
                {
                    args.Add("--add-github-mcp-tool");
                    args.Add(tool);
                }
            }

            if (CurrentStreamOutput.HasValue)
            {
                args.Add("--stream");
                args.Add(CurrentStreamOutput.Value ? "on" : "off");
            }
        }

        if (!string.IsNullOrEmpty(CurrentMcpConfigPath))
        {
            args.Add("--additional-mcp-config");
            args.Add($"@{CurrentMcpConfigPath}");
        }

        if (CurrentAdditionalArgs != null)
        {
            args.AddRange(CurrentAdditionalArgs);
        }

        return args;
    }

    /// <summary>
    /// Builds the consolidated list of env var names to pass to --secret-env-vars. Merges:
    /// - The caller's explicit <c>ExecutionOptions.SecretEnvVars</c> list
    /// - Auth tokens the provider injects (GH_TOKEN, GITHUB_TOKEN when ApiKey is configured)
    /// - BYOK credentials (COPILOT_PROVIDER_API_KEY) when configured
    /// Returns an empty list when no secrets are known.
    /// </summary>
    private List<string> BuildSecretEnvVarList()
    {
        var names = new List<string>();

        void AddIfUnique(string name)
        {
            if (!names.Contains(name, StringComparer.Ordinal)) names.Add(name);
        }

        if (CurrentSecretEnvVars != null)
        {
            foreach (var name in CurrentSecretEnvVars
                .Where(static n => !string.IsNullOrWhiteSpace(n))
                .Select(static n => n.Trim()))
            {
                AddIfUnique(name);
            }
        }

        if (BaseEnvironmentVariables != null && BaseEnvironmentVariables.Count > 0)
        {
            // Any value the provider itself injects (currently GH_TOKEN / GITHUB_TOKEN) is a secret.
            foreach (var key in BaseEnvironmentVariables.Keys)
            {
                AddIfUnique(key);
            }
        }

        if (!string.IsNullOrEmpty(_byokProviderKey))
        {
            AddIfUnique("COPILOT_PROVIDER_API_KEY");
        }

        return names;
    }

    private void EnsureBashEnvEnvironmentVariable()
    {
        if (string.IsNullOrWhiteSpace(CurrentBashEnvPath))
        {
            return;
        }

        CurrentEnvironmentVariables = CurrentEnvironmentVariables != null
            ? new Dictionary<string, string>(CurrentEnvironmentVariables, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        CurrentEnvironmentVariables["BASH_ENV"] = CurrentBashEnvPath;
    }

    /// <summary>
    /// Trusts the job's checkout so prompt mode loads the repository's .mcp.json servers and
    /// hooks. Without it, a folder missing from the user's trustedFolders has them skipped with
    /// only a warning. --trust-folder (1.0.100+) can't be used: it refuses --session-id,
    /// --resume and --continue. COPILOT_ALLOW_ALL=true also approves every tool, so it is set
    /// only when the arguments already allow all tools. A caller's own value is kept.
    /// Internal for unit testing.
    /// </summary>
    internal void EnsureWorkspaceTrustEnvironmentVariable()
    {
        var allowsAllTools = string.IsNullOrEmpty(CurrentCopilotMode)
            || (_cachedCliVersion != null && _cachedCliVersion >= ModernFlagsVersion);
        if (!allowsAllTools
            || CurrentEnvironmentVariables?.ContainsKey(WorkspaceTrustEnvironmentVariable) == true
            || BaseEnvironmentVariables?.ContainsKey(WorkspaceTrustEnvironmentVariable) == true)
        {
            return;
        }

        CurrentEnvironmentVariables = CurrentEnvironmentVariables != null
            ? new Dictionary<string, string>(CurrentEnvironmentVariables, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        CurrentEnvironmentVariables[WorkspaceTrustEnvironmentVariable] = "true";
    }

    /// <summary>
    /// Injects COPILOT_PROVIDER_* env vars so the Copilot CLI routes model requests to a
    /// non-GitHub endpoint (Azure / Anthropic / OpenAI-compatible) using the provider's ApiEndpoint + ApiKey.
    /// Does not override values the caller has already set via ExecutionOptions.EnvironmentVariables.
    /// </summary>
    private void EnsureByokEnvironmentVariables()
    {
        if (string.IsNullOrWhiteSpace(_byokProviderEndpoint) || string.IsNullOrWhiteSpace(_byokProviderKey))
        {
            return;
        }

        CurrentEnvironmentVariables = CurrentEnvironmentVariables != null
            ? new Dictionary<string, string>(CurrentEnvironmentVariables, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        if (!CurrentEnvironmentVariables.ContainsKey("COPILOT_PROVIDER_BASE_URL"))
        {
            CurrentEnvironmentVariables["COPILOT_PROVIDER_BASE_URL"] = _byokProviderEndpoint!;
        }

        if (!CurrentEnvironmentVariables.ContainsKey("COPILOT_PROVIDER_API_KEY"))
        {
            CurrentEnvironmentVariables["COPILOT_PROVIDER_API_KEY"] = _byokProviderKey!;
        }

        if (!CurrentEnvironmentVariables.ContainsKey("COPILOT_PROVIDER_TYPE"))
        {
            CurrentEnvironmentVariables["COPILOT_PROVIDER_TYPE"] = "openai";
        }

        if (!CurrentEnvironmentVariables.ContainsKey("COPILOT_PROVIDER_WIRE_API"))
        {
            CurrentEnvironmentVariables["COPILOT_PROVIDER_WIRE_API"] = "completions";
        }
    }

    /// <summary>
    /// Parses usage information from Copilot CLI stderr output.
    /// Example format:
    /// [ERR]  claude-opus-4.5         49.0k in, 301 out, 32.0k cached (Est. 3 Premium requests)
    /// </summary>
    private void ParseCopilotUsageFromStderr(string stderr, ExecutionResult result)
    {
        CopilotUsageParser.ApplyToExecutionResult(stderr, result);
        _lastObservedUsageLimits = result.DetectedUsageLimits ?? _lastObservedUsageLimits;
    }

    /// <summary>
    /// Runs after every execution, including failed ones, so an unread usage report is
    /// never left behind in the temp directory.
    /// </summary>
    protected override void ClearExecutionContext()
    {
        DeleteUsageOutputFile();
        base.ClearExecutionContext();
    }

    protected override IEnumerable<string?> GetSandboxWritablePaths()
    {
        if (_usageOutputFilePath != null && !File.Exists(_usageOutputFilePath))
        {
            // A sandbox can only show a file that is already there.
            File.WriteAllText(_usageOutputFilePath, string.Empty);
        }

        return [_usageOutputFilePath];
    }

    private void DeleteUsageOutputFile()
    {
        var path = _usageOutputFilePath;
        _usageOutputFilePath = null;

        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // A leftover temp file is harmless.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Applies the structured usage report Copilot wrote for this run, then removes it.
    /// Silently does nothing when the CLI is too old to write one or the schema is
    /// unrecognised, leaving the stderr-derived values in place.
    /// </summary>
    private void ApplyUsageOutputFile(ExecutionResult result)
    {
        var path = _usageOutputFilePath;
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (CopilotUsageFileReader.TryApply(path, result))
            {
                _lastObservedUsageLimits = result.DetectedUsageLimits ?? _lastObservedUsageLimits;
            }
        }
        finally
        {
            DeleteUsageOutputFile();
        }
    }

    /// <summary>
    /// Deserializes one stdout line. Throws on non-JSON, which the caller treats as plain text.
    /// Internal for unit testing.
    /// </summary>
    internal static CopilotStreamEvent? ParseStreamEvent(string line)
        => JsonSerializer.Deserialize<CopilotStreamEvent>(line, JsonOptions);

    /// <summary>
    /// Applies one stream event to the run's result. Internal for unit testing.
    /// </summary>
    internal void ProcessStreamEvent(
        CopilotStreamEvent evt,
        ExecutionResult result,
        System.Text.StringBuilder currentMessage,
        IProgress<ExecutionProgress>? progress,
        Dictionary<string, string> toolNamesById)
    {
        // Capture session ID from any event that includes it (v0.0.372+)
        var eventSessionId = evt.SessionId ?? evt.CliSessionId;
        if (!string.IsNullOrEmpty(eventSessionId) && string.IsNullOrEmpty(result.SessionId))
        {
            result.SessionId = eventSessionId;
            progress?.Report(new ExecutionProgress
            {
                SessionId = eventSessionId,
                IsStreaming = false
            });
        }

        if (evt.Data is { ValueKind: JsonValueKind.Object } data
            && ProcessSessionEvent(evt.Type, data, result, progress, toolNamesById))
        {
            return;
        }

        // Track premium request usage
        if (evt.PremiumRequests.HasValue)
        {
            result.PremiumRequestsConsumed = evt.PremiumRequests;
        }

        if (!string.IsNullOrEmpty(evt.Model))
        {
            result.ModelUsed = evt.Model;
        }

        ReportStructuredEvent(evt.ReasoningSummary, "reasoning_summary", result, progress, true);
        ReportStructuredEvent(evt.Reasoning, "reasoning", result, progress, true);
        ReportStructuredEvent(evt.Plan, "plan", result, progress, false);

        switch (evt.Type?.ToLowerInvariant())
        {
            case "system":
                // Claude Code format init event - session ID already captured above
                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = "Initializing...",
                    IsStreaming = false
                });
                break;

            case "message":
            case "response":
            case "assistant":
                // Check for root-level error on assistant events (Claude Code format:
                // model unavailable, upstream outages produce error: "invalid_request")
                if (!string.IsNullOrEmpty(evt.Error))
                {
                    _systemErrorDetected = true;
                    _systemErrorMessage = $"System error: {evt.Error}";

                    // Try to extract a more descriptive error from content blocks.
                    // Content can be at root level (evt.ParseContentBlocks) or inside
                    // the message object (evt.ParseClaudeMessage).
                    var rootContent = evt.ParseContentBlocks();
                    var msgContent = evt.ParseClaudeMessage()?.Content;
                    var contentBlocks = rootContent ?? msgContent;
                    if (contentBlocks != null)
                    {
                        var errorText = contentBlocks
                            .Where(c => c.Type == "text" && !string.IsNullOrEmpty(c.Text))
                            .Select(c => c.Text)
                            .FirstOrDefault();
                        if (errorText != null)
                            _systemErrorMessage = errorText;
                    }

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
                        CurrentMessage = _systemErrorMessage,
                        IsStreaming = false
                    });
                    break;
                }

                // Extract usage and content from Claude-format message object
                var parsedMessage = evt.ParseClaudeMessage();
                if (parsedMessage != null)
                {
                    // Accumulate token usage from Claude-format assistant messages
                    if (parsedMessage.Usage != null)
                    {
                        if (parsedMessage.Usage.InputTokens.HasValue)
                        {
                            _accumulatedInputTokens += parsedMessage.Usage.InputTokens.Value;
                            _hasAccumulatedTokens = true;
                        }
                        if (parsedMessage.Usage.OutputTokens.HasValue)
                        {
                            _accumulatedOutputTokens += parsedMessage.Usage.OutputTokens.Value;
                            _hasAccumulatedTokens = true;
                        }
                    }

                    if (!string.IsNullOrEmpty(parsedMessage.Model))
                    {
                        result.ModelUsed = parsedMessage.Model;
                    }

                    // Extract text content from Claude-format message
                    if (parsedMessage.Content != null)
                    {
                        foreach (var content in parsedMessage.Content)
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
                }
                else if (!string.IsNullOrEmpty(evt.ContentText))
                {
                    // Native Copilot format - content is a direct string
                    currentMessage.Append(evt.ContentText);
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = evt.ContentText.Length > 100
                            ? evt.ContentText[..100] + "..."
                            : evt.ContentText,
                        IsStreaming = true
                    });
                }
                break;

            case "user":
                // Claude Code format user events (tool results)
                var userMsg = evt.ParseClaudeMessage();
                if (userMsg?.Content != null)
                {
                    foreach (var content in userMsg.Content)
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

            case "suggestion":
                if (!string.IsNullOrEmpty(evt.Suggestion))
                {
                    currentMessage.AppendLine(evt.Suggestion);
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = "Suggestion received",
                        IsStreaming = false
                    });
                }
                break;

            case "error":
                if (!string.IsNullOrEmpty(evt.Error))
                {
                    result.ErrorMessage = evt.Error;
                    // Classify system-level errors (model unavailable, auth, upstream outages)
                    if (IsSystemLevelError(evt.Error))
                    {
                        _systemErrorDetected = true;
                        _systemErrorMessage = evt.Error;
                        result.IsSystemError = true;
                    }
                    result.Messages.Add(new ExecutionMessage
                    {
                        Role = "system",
                        Content = $"[Error] {evt.Error}",
                        Timestamp = DateTime.UtcNow
                    });
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = $"Error: {evt.Error}",
                        IsStreaming = false
                    });
                }
                break;

            case "limit":
            case "rate_limit":
                var limitMessage = evt.MessageText ?? "Premium request limit reached";
                result.ErrorMessage = limitMessage;
                result.IsSystemError = true;
                _systemErrorDetected = true;
                _systemErrorMessage = limitMessage;
                result.DetectedUsageLimits = new UsageLimits
                {
                    LimitType = UsageLimitType.PremiumRequests,
                    IsLimitReached = true,
                    Message = limitMessage
                };
                _lastObservedUsageLimits = result.DetectedUsageLimits;
                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = "Premium request limit reached",
                    IsStreaming = false
                });
                break;

            case "usage":
            case "metrics":
            case "stats":
                if (evt.InputTokens.HasValue)
                {
                    result.InputTokens = evt.InputTokens;
                }
                if (evt.OutputTokens.HasValue)
                {
                    result.OutputTokens = evt.OutputTokens;
                }
                if (evt.CostUsd.HasValue)
                {
                    result.CostUsd = evt.CostUsd;
                }
                else if (evt.TotalCostUsd.HasValue)
                {
                    result.CostUsd = evt.TotalCostUsd;
                }
                if (evt.Usage != null)
                {
                    result.InputTokens = evt.Usage.InputTokens ?? result.InputTokens;
                    result.OutputTokens = evt.Usage.OutputTokens ?? result.OutputTokens;
                }
                break;

            case "done":
            case "complete":
            case "result":
                // Check for system-level errors (Claude Code format: is_error with zero tokens)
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
                    result.InputTokens = evt.Usage.InputTokens ?? result.InputTokens;
                    result.OutputTokens = evt.Usage.OutputTokens ?? result.OutputTokens;
                }
                // Fall back to flat token fields
                if (!result.InputTokens.HasValue && evt.InputTokens.HasValue)
                {
                    result.InputTokens = evt.InputTokens;
                }
                if (!result.OutputTokens.HasValue && evt.OutputTokens.HasValue)
                {
                    result.OutputTokens = evt.OutputTokens;
                }
                // Fall back to accumulated tokens from Claude-format assistant messages
                if (!result.InputTokens.HasValue && _hasAccumulatedTokens)
                {
                    result.InputTokens = _accumulatedInputTokens;
                }
                if (!result.OutputTokens.HasValue && _hasAccumulatedTokens)
                {
                    result.OutputTokens = _accumulatedOutputTokens;
                }
                if (!string.IsNullOrEmpty(evt.Result))
                {
                    result.Output = evt.Result;
                }
                break;
        }
    }

    /// <summary>
    /// Handles the session events <c>--output-format json</c> emits on current CLIs: dotted
    /// types (<c>assistant.message</c>, <c>tool.execution_start</c>, ...) with their fields in
    /// <c>data</c>. Shapes verified against a captured 1.0.91 run; they match the SDK's typed
    /// events, so this reports a job the same way <c>CopilotSdkProvider</c> does.
    /// </summary>
    /// <returns>True when the event was a session event, handled or deliberately ignored.</returns>
    private bool ProcessSessionEvent(
        string? type,
        JsonElement data,
        ExecutionResult result,
        IProgress<ExecutionProgress>? progress,
        Dictionary<string, string> toolNamesById)
    {
        if (string.IsNullOrEmpty(type) || !type.Contains('.'))
        {
            return false;
        }

        // Deltas (assistant.message_delta, assistant.tool_call_delta) are not handled: they are
        // token-sized and the closing assistant.message / tool.execution_start repeat them whole.
        switch (type)
        {
            case "assistant.message":
                var model = ReadString(data, "model");
                if (!string.IsNullOrEmpty(model))
                {
                    result.ModelUsed = model;
                }

                // The full text of the turn; the deltas before it were only progress.
                var content = ReadString(data, "content");
                if (!string.IsNullOrWhiteSpace(content))
                {
                    result.Messages.Add(new ExecutionMessage
                    {
                        Role = "assistant",
                        Content = content,
                        Timestamp = DateTime.UtcNow
                    });
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = content.Length > 100 ? content[..100] + "..." : content,
                        IsStreaming = false
                    });
                }
                break;

            case "assistant.reasoning":
                ReportStructuredEvent(ReadString(data, "content"), "reasoning", result, progress, true);
                break;

            case "tool.execution_start":
                var toolName = ReadString(data, "toolName") ?? "unknown";
                var toolCallId = ReadString(data, "toolCallId");
                if (!string.IsNullOrEmpty(toolCallId))
                {
                    toolNamesById[toolCallId] = toolName;
                }

                result.Messages.Add(new ExecutionMessage
                {
                    Role = "tool_use",
                    Content = toolName,
                    ToolName = toolName,
                    ToolInput = data.TryGetProperty("arguments", out var arguments)
                        && arguments.ValueKind != JsonValueKind.Null
                            ? arguments.GetRawText()
                            : null,
                    Timestamp = DateTime.UtcNow
                });
                progress?.Report(new ExecutionProgress
                {
                    ToolName = toolName,
                    IsStreaming = false
                });
                break;

            case "tool.execution_complete":
                var completedId = ReadString(data, "toolCallId");
                var completedName = !string.IsNullOrEmpty(completedId)
                    && toolNamesById.TryGetValue(completedId, out var knownName)
                        ? knownName
                        : completedId;
                var succeeded = !data.TryGetProperty("success", out var success)
                    || success.ValueKind != JsonValueKind.False;
                var completedResult = ToolResultReader.ReadCopilot(data);

                result.Messages.Add(new ExecutionMessage
                {
                    Role = succeeded ? "tool_result" : "tool_error",
                    Content = completedResult.Text ?? "",
                    ToolName = completedName,
                    ToolOutput = completedResult.Text,
                    Images = completedResult.Images,
                    Timestamp = DateTime.UtcNow
                });
                break;

            case "session.usage_checkpoint":
                // Running total, so a killed run still reports what it spent. The usage file
                // written at exit supersedes it.
                if (data.TryGetProperty("totalPremiumRequests", out var premium)
                    && premium.TryGetDouble(out var premiumRequests))
                {
                    result.PremiumRequestsConsumed = (int)Math.Ceiling(premiumRequests);
                }
                break;

            // session.start carries the session ID up front, which a --continue run otherwise
            // learns only from the closing result record. Seen on a 1.0.112 run.
            case "session.start":
                var startedSessionId = ReadString(data, "sessionId");
                if (!string.IsNullOrEmpty(startedSessionId) && string.IsNullOrEmpty(result.SessionId))
                {
                    result.SessionId = startedSessionId;
                    progress?.Report(new ExecutionProgress
                    {
                        SessionId = startedSessionId,
                        IsStreaming = false
                    });
                }
                ApplySelectedModel(ReadString(data, "selectedModel"), result);
                break;

            case "session.resume":
                ApplySelectedModel(ReadString(data, "selectedModel"), result);
                break;

            case "session.model_change":
                var newModel = ReadString(data, "newModel");
                if (!string.IsNullOrEmpty(newModel))
                {
                    result.ModelUsed = newModel;
                }
                break;

            // Problems the run carries on past, such as an MCP config that could not be read or
            // repository MCP servers skipped in an untrusted folder.
            case "session.warning":
                AddWarning(ReadString(data, "message"), result, progress);
                break;

            // A server that fails to start is reported only here, never as a warning.
            case "session.mcp_server_status_changed":
                if (ReadString(data, "status") == "failed")
                {
                    var serverName = ReadString(data, "serverName") ?? "unknown";
                    var reason = ReadString(data, "error");
                    AddWarning(
                        string.IsNullOrWhiteSpace(reason)
                            ? $"MCP server {serverName} failed to start."
                            : $"MCP server {serverName} failed to start: {reason}",
                        result,
                        progress);
                }
                break;

            case "session.error":
                var errorMessage = ReadString(data, "message")
                    ?? ReadString(data, "errorType")
                    ?? "Copilot reported a session error";
                result.ErrorMessage = errorMessage;
                if (IsSystemLevelError(errorMessage))
                {
                    _systemErrorDetected = true;
                    _systemErrorMessage = errorMessage;
                    result.IsSystemError = true;
                }
                result.Messages.Add(new ExecutionMessage
                {
                    Role = "system",
                    Content = $"[Error] {errorMessage}",
                    Timestamp = DateTime.UtcNow
                });
                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = $"Error: {errorMessage}",
                    IsStreaming = false
                });
                break;
        }

        return true;
    }

    private static string? ReadString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void AddWarning(string? warning, ExecutionResult result, IProgress<ExecutionProgress>? progress)
    {
        if (string.IsNullOrWhiteSpace(warning))
        {
            return;
        }

        result.Messages.Add(new ExecutionMessage
        {
            Role = "system",
            Content = $"[Warning] {warning}",
            Timestamp = DateTime.UtcNow
        });
        progress?.Report(new ExecutionProgress
        {
            CurrentMessage = $"Warning: {warning}",
            IsStreaming = false
        });
    }

    // The model a session opens on; a later assistant.message or model change names the one used.
    private static void ApplySelectedModel(string? model, ExecutionResult result)
    {
        if (!string.IsNullOrEmpty(model) && string.IsNullOrEmpty(result.ModelUsed))
        {
            result.ModelUsed = model;
        }
    }

    private static void ReportStructuredEvent(
        string? content,
        string role,
        ExecutionResult result,
        IProgress<ExecutionProgress>? progress,
        bool isThinking)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        result.Messages.Add(new ExecutionMessage
        {
            Role = role,
            Content = content,
            Timestamp = DateTime.UtcNow
        });

        progress?.Report(new ExecutionProgress
        {
            CurrentMessage = content.Length > 100 ? content[..100] + "..." : content,
            IsStreaming = true,
            IsThinkingContent = isThinking,
            ContentCategory = isThinking ? "reasoning" : role
        });
    }

    /// <summary>
    /// Determines if an error message indicates a system-level issue (model unavailable,
    /// upstream outage, auth failure) rather than a task-level error.
    /// </summary>
    private static bool IsSystemLevelError(string error)
    {
        return error.Contains("model", StringComparison.OrdinalIgnoreCase) &&
                   (error.Contains("not exist", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("not available", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("not have access", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("unavailable", StringComparison.OrdinalIgnoreCase)) ||
               error.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("upstream", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("service unavailable", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("internal server error", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("invalid_request", StringComparison.OrdinalIgnoreCase);
    }

    private CopilotClientOptions BuildMetadataClientOptions()
    {
        var cwd = WorkingDirectory ?? PlatformHelper.NeutralDirectory;
        return new CopilotClientOptions
        {
            Mode = CopilotClientMode.CodingAgent,
            Observability = new() { LogLevel = CopilotLogLevel.Warning },
            Runtime = CopilotSdkProvider.BuildRuntimeConnection(
                ExecutablePath,
                workingDirectory: string.IsNullOrWhiteSpace(cwd) ? null : cwd)
        };
    }

    /// <summary>
    /// Heuristic fallback for model multipliers when CLI detection is unavailable.
    /// Values are best-effort estimates; prefer CLI-discovered values when possible.
    /// </summary>
    internal static decimal GetDefaultModelMultiplier(string modelId)
    {
        var normalized = modelId.ToLowerInvariant();

        // Fast/preview variants of premium models (e.g., claude-opus-4.6-fast = 30x)
        if (normalized.Contains("fast") && normalized.Contains("opus"))
        {
            return 30.0m;
        }

        // Codex-max variants (e.g., gpt-5.1-codex-max = 1x)
        if (normalized.Contains("codex-max"))
        {
            return 1.0m;
        }

        // Codex LTS variants (e.g., gpt-5.3-codex-lts = 1x)
        if (normalized.Contains("codex-lts"))
        {
            return 1.0m;
        }

        // Opus models (3x premium requests)
        if (normalized.Contains("opus"))
        {
            return 3.0m;
        }

        // Free-tier models (0x - no premium request cost)
        if (normalized.Contains("gpt-4.1") || normalized.Contains("gpt-5-mini"))
        {
            return 0m;
        }

        // Mini/Haiku models (0.33x premium requests)
        // Use "-mini" to avoid matching "gemini" model family
        if (normalized.Contains("haiku") || normalized.Contains("-mini"))
        {
            return 0.33m;
        }

        // Default: 1x for standard models (sonnet, gpt-5.x, codex, gemini-pro, etc.)
        return 1.0m;
    }

    /// <summary>
    /// Discovers available models by triggering the CLI's --model validation error,
    /// which lists all valid model choices in the error message.
    /// </summary>
    private async Task<List<string>?> TryGetAvailableModelsFromCliAsync(CancellationToken cancellationToken)
    {
        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
            return null;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            var startInfo = new ProcessStartInfo
            {
                FileName = execPath,
                Arguments = "--model __invalid_model_probe__"
            };

            PlatformHelper.ConfigureForCrossPlatform(startInfo);

            using var process = new Process { StartInfo = startInfo };
            process.Start();

            // The error message with valid choices comes on stderr
            var stderr = await process.StandardError.ReadToEndAsync(cts.Token);
            await process.StandardOutput.ReadToEndAsync(cts.Token);

            try { await process.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { process.Kill(true); } catch { } }

            return CopilotModelParser.ParseModelChoicesFromError(stderr);
        }
        catch
        {
            return null;
        }
    }

    private async Task<List<string>?> TryGetAvailableModelsAsync(CancellationToken cancellationToken)
    {
        CopilotClient? client = null;

        try
        {
            client = new CopilotClient(BuildMetadataClientOptions());
            await client.StartAsync(cancellationToken);

            var models = await client.ListModelsAsync(cancellationToken);
            return models?
                .Select(model => model.Id)
                .Where(modelId => !string.IsNullOrWhiteSpace(modelId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (client != null)
            {
                try { await client.StopAsync(); } catch { }
                try { await client.DisposeAsync(); } catch { }
            }
        }
    }

    private async Task<string> ExecuteCliAsync(string prompt, CancellationToken cancellationToken)
    {
        EnsureBashEnvEnvironmentVariable();

        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            throw new InvalidOperationException("GitHub Copilot CLI executable path is not configured.");
        }

        var args = $"-p \"{EscapeCliArgument(prompt)}\" --yolo --silent --autopilot";

        var startInfo = new ProcessStartInfo
        {
            FileName = execPath,
            Arguments = args
        };

        PlatformHelper.ConfigureForCrossPlatform(startInfo);

        if (GetEffectiveEnvironmentVariables() is { Count: > 0 } environmentVariables)
        {
            foreach (var kvp in environmentVariables)
            {
                startInfo.Environment[kvp.Key] = kvp.Value;
            }
        }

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
            throw new InvalidOperationException($"GitHub Copilot execution failed: {error}");
        }

        return output;
    }

    public override async Task<ProviderInfo> GetProviderInfoAsync(CancellationToken cancellationToken = default)
    {
        var info = new ProviderInfo
        {
            AvailableModels = new List<string>(),
            AvailableAgents = new List<AgentInfo>
            {
                new() { Name = "default", Description = "Default coding agent with full capabilities", IsDefault = true }
            },
            Pricing = new PricingInfo
            {
                Currency = "USD",
                ModelMultipliers = new Dictionary<string, decimal>()
            },
            ModelRetirementDates = new Dictionary<string, DateTime>
            {
                ["claude-sonnet-4"] = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
            },
            AdditionalInfo = new Dictionary<string, object>
            {
                ["isAvailable"] = true,
                ["hasPremiumRequestLimit"] = true
            }
        };

        try
        {
            info.Version = await GetCliVersionAsync(GetExecutablePath(), VersionArguments, cancellationToken);

            // Prefer CLI-based model discovery (includes all models the CLI actually supports)
            var cliModels = await TryGetAvailableModelsFromCliAsync(cancellationToken);
            if (cliModels is { Count: > 0 })
            {
                info.AvailableModels = cliModels;
            }
            else
            {
                // Fall back to SDK-based discovery
                var sdkModels = await TryGetAvailableModelsAsync(cancellationToken);
                if (sdkModels is { Count: > 0 })
                {
                    info.AvailableModels = sdkModels;
                }
                else
                {
                    info.AdditionalInfo["modelsWarning"] = "Unable to query Copilot CLI for model metadata.";
                }
            }

            // Apply heuristic multipliers for discovered models
            foreach (var modelId in info.AvailableModels)
            {
                info.Pricing!.ModelMultipliers![modelId] = GetDefaultModelMultiplier(modelId);
            }

            var limits = await GetUsageLimitsAsync(cancellationToken);
            if (limits.IsLimitReached)
            {
                info.AdditionalInfo["isAvailable"] = false;
                info.AdditionalInfo["unavailableReason"] = limits.Message ?? "Premium request limit reached";
            }

            if (limits.CurrentUsage.HasValue)
            {
                info.AdditionalInfo["currentUsage"] = limits.CurrentUsage.Value;
            }
            if (limits.MaxUsage.HasValue)
            {
                info.AdditionalInfo["maxUsage"] = limits.MaxUsage.Value;
            }
            if (limits.ResetTime.HasValue)
            {
                info.AdditionalInfo["resetTime"] = limits.ResetTime.Value;
            }
        }
        catch (OperationCanceledException)
        {
            info.Version = "unknown (timeout)";
            info.AdditionalInfo["error"] = "Operation was cancelled or timed out";
        }
        catch (Exception ex)
        {
            info.Version = "unknown";
            info.AdditionalInfo["error"] = ex.Message;
        }

        return info;
    }

    /// <summary>
    /// Reads the account's premium-request quota from the Copilot runtime. It makes no model
    /// request, so it is free, and VibeSwarm reads it before each job: jobs then stop short of the
    /// plan's allowance without the user entering it. Returns null when the quota can't be read or
    /// the plan is unlimited.
    /// </summary>
    public override async Task<UsageLimits?> RefreshUsageLimitsAsync(CancellationToken cancellationToken = default)
    {
        CopilotClient? client = null;
        try
        {
            client = new CopilotClient(BuildMetadataClientOptions());
            await client.StartAsync(cancellationToken);
#pragma warning disable MCPSDK001 // The account quota RPC is marked experimental in the SDK
            var quota = await client.Rpc.Account.GetQuotaAsync(cancellationToken);
            var limits = CopilotQuotaReader.ToUsageLimits(quota?.QuotaSnapshots, DateTime.UtcNow);
#pragma warning restore MCPSDK001
            if (limits != null)
            {
                _lastObservedUsageLimits = limits;
            }

            return limits;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (client != null)
            {
                try { await client.StopAsync(); } catch { }
                try { await client.DisposeAsync(); } catch { }
            }
        }
    }

    public override Task<UsageLimits> GetUsageLimitsAsync(CancellationToken cancellationToken = default)
    {
        if (_lastObservedUsageLimits != null)
        {
            return Task.FromResult(_lastObservedUsageLimits);
        }

        // Copilot CLI is a standalone binary and doesn't have an API to query usage limits.
        // Usage tracking is done by parsing stderr output during job execution.
        // The user can configure their plan's limit (e.g., 300 premium requests/month for Copilot Pro)
        // in the provider settings, and we track against that.
        var limits = new UsageLimits
        {
            LimitType = UsageLimitType.PremiumRequests,
            IsLimitReached = false,
            Message = "Premium request usage is tracked per-job execution. Configure your plan's limit in provider settings."
        };

        return Task.FromResult(limits);
    }

    // Copilot CLI has supported sessions since v0.0.372 (--resume) and v0.0.333 (--continue).
    protected internal override string? BuildSessionSummaryArgs(string sessionId)
        => $"--resume {sessionId} -p \"{EscapeCliArgument(SessionSummaryPrompt)}\" --yolo --silent";

    public override async Task<PromptResponse> GetPromptResponseAsync(
        string prompt,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            return PromptResponse.Fail("GitHub Copilot CLI executable path is not configured.");
        }

        var args = $"-p \"{EscapeCliArgument(prompt)}\"";
        return await ExecuteSimplePromptAsync(execPath, args, "GitHub Copilot", workingDirectory, cancellationToken);
    }
}

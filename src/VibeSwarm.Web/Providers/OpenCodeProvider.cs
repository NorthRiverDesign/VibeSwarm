using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using VibeSwarm.Shared.Providers.OpenCode;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Shared.Providers;

/// <summary>
/// Provider implementation for OpenCode CLI and REST API.
/// </summary>
public class OpenCodeProvider : CliProviderBase
{
    private static readonly Version DirectoryVersion = new(1, 2, 0);
    private static readonly Version VariantVersion = new(1, 3, 0);
    private static readonly Version ForkSessionVersion = new(1, 2, 6);
    private static readonly Version SkipPermissionsVersion = new(1, 4, 0);
    private static readonly Version AutoApproveVersion = new(1, 17, 12);
    private static readonly Version ThinkingVersion = new(1, 4, 0);
    private static readonly Version OpenCode2Version = new(2, 0, 0);

    private readonly string? _apiEndpoint;
    private readonly string? _apiKey;
    private readonly HttpClient? _httpClient;
    private Version? _cachedCliVersion;

    private const string DefaultExecutable = "opencode";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public override ProviderType Type => ProviderType.OpenCode;

    public OpenCodeProvider(Provider config)
        : base(config.Id, config.Name, config.ConnectionMode, config.ExecutablePath, config.WorkingDirectory)
    {
        _apiEndpoint = config.ApiEndpoint;
        _apiKey = config.ApiKey;

        // OpenCode 2 imports auth.json once, when it first migrates v1 credentials, and ignores it
        // after that. Both majors read the OpenCode Zen key from OPENCODE_API_KEY.
        if (ConnectionMode == ProviderConnectionMode.CLI && !string.IsNullOrWhiteSpace(_apiKey))
        {
            BaseEnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["OPENCODE_API_KEY"] = _apiKey
            };
        }

        if (ConnectionMode == ProviderConnectionMode.REST && !string.IsNullOrEmpty(_apiEndpoint))
        {
            _httpClient = new HttpClient
            {
                BaseAddress = new Uri(_apiEndpoint),
                Timeout = TimeSpan.FromMinutes(30)
            };

            if (!string.IsNullOrEmpty(_apiKey))
            {
                _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");
            }
        }
    }

    private string GetExecutablePath() => ResolveExecutablePath(DefaultExecutable);

    protected override string? GetUpdateCommand() => GetExecutablePath();
    protected override string GetUpdateArguments() => "upgrade";
    protected override string? GetDefaultExecutablePath() => GetExecutablePath();

    internal Version? CachedCliVersion
    {
        get => _cachedCliVersion;
        set => _cachedCliVersion = value;
    }

    public override async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (ConnectionMode == ProviderConnectionMode.CLI)
            {
                await EnsureCliAuthenticationReadyAsync(cancellationToken);
                var isConnected = await TestCliConnectionAsync(GetExecutablePath(), "OpenCode", cancellationToken: cancellationToken);
                if (isConnected)
                {
                    var versionString = await GetCliVersionAsync(GetExecutablePath(), cancellationToken: cancellationToken);
                    _cachedCliVersion = ParseCliVersion(versionString);
                }

                return isConnected;
            }
            else
            {
                return await TestRestConnectionAsync(cancellationToken);
            }
        }
        catch
        {
            IsConnected = false;
            return false;
        }
    }

    private async Task<bool> TestRestConnectionAsync(CancellationToken cancellationToken)
    {
        if (_httpClient == null)
        {
            IsConnected = false;
            LastConnectionError = "REST API client is not configured. Check API endpoint and key settings.";
            return false;
        }

        try
        {
            var response = await _httpClient.GetAsync("/health", cancellationToken);
            IsConnected = response.IsSuccessStatusCode;

            if (!IsConnected)
            {
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                LastConnectionError = $"REST API test failed. Status: {(int)response.StatusCode} {response.ReasonPhrase}. " +
                    $"Endpoint: {_apiEndpoint}/health. Response: {responseBody}";
            }
            else
            {
                LastConnectionError = null;
            }

            return IsConnected;
        }
        catch (HttpRequestException ex)
        {
            IsConnected = false;
            LastConnectionError = $"Failed to connect to OpenCode API at {_apiEndpoint}: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            IsConnected = false;
            LastConnectionError = $"Unexpected error testing OpenCode REST API: {ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    public override async Task<string> ExecuteAsync(string prompt, CancellationToken cancellationToken = default)
    {
        if (ConnectionMode == ProviderConnectionMode.CLI)
        {
            return await ExecuteCliAsync(prompt, null, cancellationToken);
        }
        else
        {
            return await ExecuteRestAsync(prompt, cancellationToken);
        }
    }

    public override async Task<ExecutionResult> ExecuteWithSessionAsync(
        string prompt,
        string? sessionId = null,
        string? workingDirectory = null,
        IProgress<ExecutionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (ConnectionMode == ProviderConnectionMode.CLI)
        {
            return await ExecuteCliWithSessionAsync(prompt, sessionId, workingDirectory, progress, cancellationToken);
        }
        else
        {
            return await ExecuteRestWithSessionAsync(
                FoldSystemPromptIntoPrompt(prompt, CurrentSystemPrompt, CurrentAppendSystemPrompt),
                sessionId, progress, cancellationToken);
        }
    }

    /// <summary>
    /// Builds the CLI arguments for the OpenCode 'run' command.
    /// Reference: https://opencode.ai/docs/cli#run
    /// 
    /// Available flags for 'run' command:
    /// --command       The command to run, use message for args
    /// --continue, -c  Continue the last session
    /// --session, -s   Session ID to continue
    /// --share         Share the session
    /// --model, -m     Model to use in the form of provider/model
    /// --agent         Agent to use
    /// --file, -f      File(s) to attach to message
    /// --format        Format: default (formatted) or json (raw JSON events)
    /// --title         Title for the session
    /// --attach        Attach to a running opencode server
    /// --port          Port for the local server
    /// --dir           Working directory for the session (v1.2.0+)
    /// --variant       Provider-specific model variant / reasoning preset (v1.3.0+)
    ///
    /// OpenCode 2 (npm package @opencode/cli) rewrote the CLI and rejects --dir and --variant.
    /// It takes the variant as provider/model#variant and adds --standalone.
    ///
    /// <paramref name="defaultOutputFormat"/> applies when the caller set no OutputFormat.
    /// </summary>
    /// <summary>
    /// A repository's opencode.json and .opencode/ can start plugins and MCP servers and move a
    /// model provider's address. The switch also leaves out AGENTS.md, so the job's rules ask for it.
    /// </summary>
    protected override void IgnoreRepositorySettings(System.Diagnostics.ProcessStartInfo startInfo)
    {
        startInfo.Environment["OPENCODE_DISABLE_PROJECT_CONFIG"] = "1";
        startInfo.Environment["OPENCODE_PURE"] = "1";
    }

    internal List<string> BuildRunCommandArgs(string prompt, string? sessionId, string? defaultOutputFormat = null)
    {
        var args = new List<string> { "run" };
        var isOpenCode2 = SupportsCliVersion(OpenCode2Version);
        var supportsDirectory = SupportsCliVersion(DirectoryVersion) && !isOpenCode2;
        var supportsVariant = SupportsCliVersion(VariantVersion) && !isOpenCode2;
        var supportsForkSession = SupportsCliVersion(ForkSessionVersion);

        // OpenCode 2 runs through a shared background service by default. It outlives the job and
        // keeps the environment of whichever run started it, so this run's OPENCODE_CONFIG (MCP
        // servers) and API key would be ignored. A private server per run exits with it.
        if (isOpenCode2)
        {
            args.Add("--standalone");
        }

        var reasoningEffort = NormalizeReasoningEffort(CurrentReasoningEffort, "minimal", "low", "medium", "high", "xhigh", "max");

        // Session continuation options (--session takes precedence over --continue)
        var isContinuingSession = !string.IsNullOrEmpty(sessionId) || CurrentContinueLastSession;
        if (!string.IsNullOrEmpty(sessionId))
        {
            args.AddRange(new[] { "--session", sessionId });
        }
        else if (CurrentContinueLastSession)
        {
            args.Add("--continue");
        }

        // Model selection (required for proper operation)
        // Priority: CurrentModel > Environment variable > None
        var model = CurrentModel;
        if (string.IsNullOrEmpty(model) && CurrentEnvironmentVariables != null)
        {
            CurrentEnvironmentVariables.TryGetValue("OPENCODE_MODEL", out model);
        }
        if (!string.IsNullOrEmpty(model))
        {
            // OpenCode 2 has no --variant; the variant rides on the model. Without a model there is
            // nothing to attach it to, so the CLI's default variant applies.
            if (isOpenCode2 && !string.IsNullOrEmpty(reasoningEffort) && !model.Contains('#'))
            {
                model = $"{model}#{reasoningEffort}";
            }

            args.AddRange(new[] { "--model", model });
        }

        // Agent selection
        if (!string.IsNullOrEmpty(CurrentAgent))
        {
            args.AddRange(new[] { "--agent", CurrentAgent });
        }

        // Session title
        if (!string.IsNullOrEmpty(CurrentTitle))
        {
            args.AddRange(new[] { "--title", CurrentTitle });
        }

        // Working directory override (v1.2.0+). OpenCode 2 opens the session in the process's
        // working directory instead.
        if (supportsDirectory
            && CurrentAdditionalDirectories != null
            && CurrentAdditionalDirectories.Count > 0)
        {
            // OpenCode uses --dir for the working directory
            args.AddRange(new[] { "--dir", CurrentAdditionalDirectories[0] });
        }

        // Output format (default or json)
        var outputFormat = string.IsNullOrEmpty(CurrentOutputFormat) ? defaultOutputFormat : CurrentOutputFormat;
        if (!string.IsNullOrEmpty(outputFormat))
        {
            args.AddRange(new[] { "--format", outputFormat });
        }

        // File attachments
        if (CurrentAttachedFiles != null && CurrentAttachedFiles.Count > 0)
        {
            foreach (var file in CurrentAttachedFiles)
            {
                args.AddRange(new[] { "--file", file });
            }
        }

        // Fork an existing session into a new branch (v1.2.6+, requires --continue or --session)
        if (supportsForkSession && CurrentForkSession && isContinuingSession)
        {
            args.Add("--fork");
        }

        // Reasoning effort / model variant — opencode 1.x run accepts only --variant (v1.3.0+).
        // The legacy --reasoning flag was renamed at v1.3.0; passing it on current CLIs is rejected.
        if (supportsVariant && !string.IsNullOrEmpty(reasoningEffort))
        {
            args.AddRange(new[] { "--variant", reasoningEffort });
        }

        // Note: opencode run does not accept a --config / MCP config path flag.
        // The generated MCP config reaches it through OPENCODE_CONFIG (ApplyMcpConfigEnvironmentVariable).

        // Skip permission prompts in `opencode run` (v1.4.0+). Brings OpenCode dispatch to parity with
        // Claude/Copilot headless modes so tool calls don't block for a TTY confirm.
        // v1.17.12 renamed it --auto and kept the old name only as a hidden alias.
        if (CurrentSkipPermissions && SupportsCliVersion(AutoApproveVersion))
        {
            args.Add("--auto");
        }
        else if (CurrentSkipPermissions && SupportsCliVersion(SkipPermissionsVersion))
        {
            args.Add("--dangerously-skip-permissions");
        }

        // Surface thinking/reasoning blocks in the output stream (v1.4.0+).
        if (CurrentShowThinking && SupportsCliVersion(ThinkingVersion))
        {
            args.Add("--thinking");
        }

        // Additional custom arguments (provider-specific or user-defined)
        if (CurrentAdditionalArgs != null)
        {
            args.AddRange(CurrentAdditionalArgs);
        }

        // The prompt message must be the final argument. `opencode run` has no system prompt
        // flag, so the job rules travel in it.
        args.Add(FoldSystemPromptIntoPrompt(prompt, CurrentSystemPrompt, CurrentAppendSystemPrompt));

        return args;
    }

    /// <summary>
    /// Layers the job's generated MCP config (Playwright, the repo's .mcp.json servers) over the user's
    /// own OpenCode config. OpenCode merges OPENCODE_CONFIG between the global and project configs.
    /// </summary>
    internal void ApplyMcpConfigEnvironmentVariable()
    {
        if (string.IsNullOrWhiteSpace(CurrentMcpConfigPath))
        {
            return;
        }

        // Copy first so the setting stays with this run instead of leaking into the caller's dictionary.
        CurrentEnvironmentVariables = CurrentEnvironmentVariables != null
            ? new Dictionary<string, string>(CurrentEnvironmentVariables, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        CurrentEnvironmentVariables["OPENCODE_CONFIG"] = CurrentMcpConfigPath;
    }

    public override async Task<CliUpdateResult> UpdateCliAsync(CancellationToken cancellationToken = default)
    {
        var updateCommand = GetExecutablePath();
        if (string.IsNullOrEmpty(updateCommand))
        {
            return CliUpdateResult.Fail("Update command not configured for this provider");
        }

        string? previousVersion = null;

        try
        {
            previousVersion = await GetCliVersionAsync(updateCommand, cancellationToken: cancellationToken);
            _cachedCliVersion = ParseCliVersion(previousVersion);

            var updatePlan = BuildUpdatePlan(updateCommand);
            var startInfo = new ProcessStartInfo
            {
                FileName = updateCommand,
                Arguments = updatePlan.Arguments
            };

            PlatformHelper.ConfigureForCrossPlatform(startInfo);

            if (!string.IsNullOrWhiteSpace(updatePlan.NpmConfigPrefix))
            {
                startInfo.Environment["npm_config_prefix"] = updatePlan.NpmConfigPrefix;
            }

            var (exitCode, output, error, timedOut) = await RunUpdateProcessAsync(startInfo, cancellationToken);
            if (timedOut)
            {
                return CliUpdateResult.Fail("Update command timed out", previousVersion);
            }

            if (exitCode != 0)
            {
                var errorMsg = !string.IsNullOrEmpty(error) ? error.Trim() : $"Exit code: {exitCode}";
                return CliUpdateResult.Fail($"Update failed: {errorMsg}", previousVersion);
            }

            var newVersion = await GetCliVersionAsync(updateCommand, cancellationToken: cancellationToken);
            _cachedCliVersion = ParseCliVersion(newVersion);

            var combinedOutputParts = new[] { output.Trim(), error.Trim() }
                .Where(value => !string.IsNullOrWhiteSpace(value));
            var combinedOutput = string.Join(Environment.NewLine, combinedOutputParts);

            return CliUpdateResult.Ok(previousVersion, newVersion, string.IsNullOrWhiteSpace(combinedOutput) ? null : combinedOutput);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return CliUpdateResult.Fail($"Update command not found: {ex.Message}", previousVersion);
        }
        catch (Exception ex)
        {
            return CliUpdateResult.Fail($"Update failed: {ex.Message}", previousVersion);
        }
    }

    private async Task<ExecutionResult> ExecuteCliWithSessionAsync(
        string prompt,
        string? sessionId,
        string? workingDirectory,
        IProgress<ExecutionProgress>? progress,
        CancellationToken cancellationToken)
    {
        await EnsureCliAuthenticationReadyAsync(cancellationToken);
        await EnsureCachedCliVersionAsync(cancellationToken);

        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            return new ExecutionResult
            {
                Success = false,
                ErrorMessage = "OpenCode executable path is not configured."
            };
        }

        var result = new ExecutionResult { Messages = new List<ExecutionMessage>() };
        var effectiveWorkingDir = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory;

        // Build the full command using the centralized argument builder
        // Reference: https://opencode.ai/docs/cli#run
        // JSON events are the only output that carries the session ID (needed to resume a
        // follow-up), tool calls, and token and cost totals.
        var args = BuildRunCommandArgs(prompt, sessionId, defaultOutputFormat: "json");
        ApplyMcpConfigEnvironmentVariable();

        var fullCommand = FormatCommandForDisplay(execPath, args);

        using var process = CreateCliProcess(execPath, args, effectiveWorkingDir);

        var outputBuilder = new List<string>();
        var errorBuilder = new System.Text.StringBuilder();
        var currentAssistantMessage = new System.Text.StringBuilder();

        var outputComplete = new TaskCompletionSource<bool>();
        var errorComplete = new TaskCompletionSource<bool>();
        var earlyErrorDetected = false;

        // Track if we've received ANY meaningful output (from stdout OR stderr)
        // This is used to stop the "waiting for response" messages once the CLI starts working
        var hasReceivedMeaningfulOutput = false;
        var outputLock = new object();

        process.OutputDataReceived += (sender, e) =>
        {
            if (e.Data == null)
            {
                outputComplete.TrySetResult(true);
                return;
            }

            if (string.IsNullOrEmpty(e.Data)) return;

            // Strip ANSI codes for storage and parsing
            var cleanedData = OutputCleaner.StripAnsiCodes(e.Data);

            lock (outputLock)
            {
                outputBuilder.Add(cleanedData);
                hasReceivedMeaningfulOutput = true;
            }

            // A JSON event embeds the agent's prose and tool output, so the plain-text error
            // patterns below would misfire on it ("not found" in a reply, "error" in a build log).
            if (TryProcessStreamLine(cleanedData, result, currentAssistantMessage, progress))
            {
                progress?.Report(new ExecutionProgress
                {
                    OutputLine = cleanedData,
                    IsStreaming = true
                });
                return;
            }

            // Check for early error patterns in the output
            // This allows us to detect errors like "model 'x' not found" immediately
            if (!earlyErrorDetected && IsCliErrorLine(cleanedData))
            {
                earlyErrorDetected = true;
                result.Success = false;
                progress?.Report(new ExecutionProgress
                {
                    OutputLine = cleanedData,
                    IsErrorOutput = true,
                    IsStreaming = true,
                    CurrentMessage = $"CLI Error: {cleanedData}"
                });
                return;
            }

            // Plain text output
            currentAssistantMessage.AppendLine(cleanedData);
            progress?.Report(new ExecutionProgress
            {
                OutputLine = cleanedData,
                IsStreaming = true
            });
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
                // Strip ANSI codes from stderr as well
                var cleanedError = OutputCleaner.StripAnsiCodes(e.Data);
                errorBuilder.AppendLine(cleanedError);

                // OpenCode outputs tool progress (Read, Edit, Write, etc.) to stderr
                // These are NOT errors - they're progress indicators
                var isToolProgress = IsOpenCodeToolProgress(cleanedError);

                // Only mark as error if it's a real CLI error, not tool progress
                if (!earlyErrorDetected && !isToolProgress && IsCliErrorLine(cleanedError))
                {
                    earlyErrorDetected = true;
                    result.Success = false;
                }

                // Mark that we've received meaningful output (tool progress counts!)
                lock (outputLock)
                {
                    hasReceivedMeaningfulOutput = true;
                }

                // Report with appropriate labeling
                if (isToolProgress)
                {
                    // Tool progress - show as normal output with tool indicator
                    progress?.Report(new ExecutionProgress
                    {
                        OutputLine = cleanedError,
                        IsErrorOutput = false, // Don't mark tool progress as error
                        IsStreaming = true,
                        ToolName = ExtractToolNameFromProgress(cleanedError)
                    });
                }
                else
                {
                    // Actual stderr content
                    progress?.Report(new ExecutionProgress
                    {
                        OutputLine = cleanedError,
                        IsErrorOutput = true,
                        IsStreaming = true,
                        CurrentMessage = earlyErrorDetected ? $"CLI Error: {cleanedError}" : null
                    });
                }
            }
        };

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new ExecutionResult
            {
                Success = false,
                ErrorMessage = $"Failed to start OpenCode CLI process: {ex.Message}. " +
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

        // Close stdin to signal the CLI that no interactive input is coming.
        // Many CLI tools (including OpenCode) wait for stdin to close before processing.
        try
        {
            process.StandardInput.Close();
        }
        catch
        {
            // Ignore if stdin is already closed
        }

        result.ProcessId = process.Id;
        result.CommandUsed = fullCommand;
        ReportProcessStarted(process.Id, progress, fullCommand);

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // Start initialization monitor - checks BOTH stdout and stderr for output
        using var initMonitorCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var initializationMonitorTask = CreateInitializationMonitorAsync(
            () => { lock (outputLock) { return hasReceivedMeaningfulOutput; } },
            progress,
            initMonitorCts.Token);

        await WaitForProcessExitAsync(process, initMonitorCts, cancellationToken);

        try { await initializationMonitorTask; } catch (OperationCanceledException) { }

        await WaitForOutputStreamsAsync(outputComplete, errorComplete);

        FlushAssistantMessage(result, currentAssistantMessage);

        if (process.ExitCode != 0)
        {
            result.Success = false;
        }

        // Strip ANSI codes from output for cleaner parsing
        List<string> cleanedOutput;
        lock (outputLock)
        {
            cleanedOutput = outputBuilder.Select(OutputCleaner.StripAnsiCodes).ToList();
        }
        result.Output = string.Join("\n", cleanedOutput);

        var stderrContent = OutputCleaner.StripAnsiCodes(errorBuilder.ToString());

        // Check for errors in output even if exit code was 0
        // Some CLIs output errors but still return 0
        var errorFromOutput = OpenCodeOutputParser.ExtractErrorFromOutput(cleanedOutput);
        var errorFromStderr = !string.IsNullOrWhiteSpace(stderrContent)
            ? OpenCodeOutputParser.ExtractErrorFromOutput(stderrContent.Split('\n').ToList())
            : null;

        // Only mark as failed if we found actual error patterns (not just tool progress in stderr)
        // Exit code 0 with only tool progress in stderr is a SUCCESS
        if (!string.IsNullOrWhiteSpace(errorFromOutput) || !string.IsNullOrWhiteSpace(errorFromStderr))
        {
            result.Success = false;
        }

        // If exit code is 0 and no error patterns were found, ensure success is true
        // even if there's content in stderr (likely just tool progress output).
        // An error event (which sets ErrorMessage) still fails the run.
        if (process.ExitCode == 0
            && string.IsNullOrWhiteSpace(errorFromOutput)
            && string.IsNullOrWhiteSpace(errorFromStderr)
            && string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            result.Success = true;
        }

        if (!result.Success)
        {
            var errorMessages = new List<string>();

            // Only include stderr in error if it contains actual errors, not just tool progress
            if (!string.IsNullOrWhiteSpace(errorFromStderr))
            {
                // Include the actual error content, not the full stderr
                errorMessages.Add($"[stderr] {errorFromStderr.Trim()}");
            }
            else if (!string.IsNullOrWhiteSpace(stderrContent) && process.ExitCode != 0)
            {
                // Include full stderr only if exit code indicates failure
                // Filter out tool progress lines for cleaner error display
                var stderrLines = stderrContent.Split('\n')
                    .Where(line => !OpenCodeOutputParser.IsToolProgressLine(line))
                    .ToList();
                var filteredStderr = string.Join("\n", stderrLines).Trim();
                if (!string.IsNullOrWhiteSpace(filteredStderr))
                {
                    errorMessages.Add($"[stderr] {filteredStderr}");
                }
            }

            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                errorMessages.Add(result.ErrorMessage);
            }

            if (!string.IsNullOrWhiteSpace(errorFromOutput))
            {
                errorMessages.Add(errorFromOutput);
            }

            if (errorMessages.Count == 0 && cleanedOutput.Count > 0)
            {
                var lastLines = cleanedOutput.TakeLast(10).ToList();
                var contextOutput = string.Join("\n", lastLines);
                if (!string.IsNullOrWhiteSpace(contextOutput))
                {
                    errorMessages.Add($"Last output:\n{contextOutput}");
                }
            }

            if (errorMessages.Count == 0)
            {
                errorMessages.Add($"OpenCode CLI exited with code {process.ExitCode}. Check the console output for details.");
            }
            else
            {
                errorMessages.Insert(0, $"OpenCode CLI exited with code {process.ExitCode}:");
            }

            result.ErrorMessage = string.Join("\n", errorMessages);
        }

        return result;
    }

    /// <summary>
    /// Determines if a line represents a CLI error that should cause immediate failure.
    /// This helps detect errors early in the streaming output.
    /// </summary>
    private static bool IsCliErrorLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var lowerLine = line.Trim().ToLowerInvariant();

        // Common CLI error patterns
        return lowerLine.StartsWith("error:") ||
               lowerLine.StartsWith("error ") ||
               lowerLine.StartsWith("fatal:") ||
               lowerLine.StartsWith("fatal ") ||
               lowerLine.StartsWith("panic:") ||
               // Model not found errors (e.g., "Error: model 'kimi-k2.5' not found")
               (lowerLine.Contains("model") && lowerLine.Contains("not found")) ||
               // API key errors
               (lowerLine.Contains("api") && (lowerLine.Contains("key") || lowerLine.Contains("invalid") || lowerLine.Contains("missing"))) ||
               // Authentication errors
               (lowerLine.Contains("auth") && (lowerLine.Contains("failed") || lowerLine.Contains("error") || lowerLine.Contains("invalid"))) ||
               // Connection errors
               (lowerLine.Contains("connection") && (lowerLine.Contains("refused") || lowerLine.Contains("failed") || lowerLine.Contains("timeout"))) ||
               // Provider errors
               (lowerLine.Contains("provider") && (lowerLine.Contains("not found") || lowerLine.Contains("unavailable") || lowerLine.Contains("error"))) ||
               // Permission errors
               lowerLine.Contains("permission denied") ||
               lowerLine.Contains("access denied") ||
               // Generic not found that starts the line
               lowerLine.StartsWith("not found:") ||
               // Rate limiting
               lowerLine.Contains("rate limit") ||
               lowerLine.Contains("quota exceeded");
    }

    /// <summary>
    /// Determines if a stderr line is OpenCode tool progress output, not an actual error.
    /// OpenCode outputs tool actions (Read, Edit, Write, Bash, Glob, etc.) to stderr as progress indicators.
    /// These should be displayed to the user but NOT treated as errors.
    /// </summary>
    private static bool IsOpenCodeToolProgress(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var trimmed = line.Trim();

        // OpenCode tool progress format: "|  ToolName    path/to/file" or similar
        // Common tools: Read, Write, Edit, Bash, Glob, Grep, LS, TodoRead, TodoWrite, etc.

        // Check for the pipe character pattern that OpenCode uses
        if (trimmed.StartsWith("|"))
        {
            var afterPipe = trimmed.TrimStart('|').TrimStart();

            // Common OpenCode tool names
            var toolKeywords = new[]
            {
                "Read", "Write", "Edit", "Bash", "Glob", "Grep", "LS", "List",
                "Todo", "TodoRead", "TodoWrite", "Fetch", "Search", "Find",
                "MultiEdit", "Patch", "View", "Cat", "Head", "Tail",
                "Mkdir", "Rm", "Mv", "Cp", "Touch", "Chmod"
            };

            foreach (var tool in toolKeywords)
            {
                if (afterPipe.StartsWith(tool, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        // Also check for thinking/reasoning indicators
        if (trimmed.StartsWith("Thinking", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Planning", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Analyzing", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Extracts the tool name from an OpenCode progress line.
    /// </summary>
    private static string? ExtractToolNameFromProgress(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var trimmed = line.Trim();

        if (trimmed.StartsWith("|"))
        {
            var afterPipe = trimmed.TrimStart('|').TrimStart();

            // Extract the first word as the tool name
            var spaceIndex = afterPipe.IndexOf(' ');
            if (spaceIndex > 0)
            {
                return afterPipe[..spaceIndex];
            }
            else if (afterPipe.Length > 0)
            {
                return afterPipe;
            }
        }

        return null;
    }

    /// <summary>
    /// Handles one line of <c>--format json</c> output. Returns false for anything that isn't an
    /// OpenCode event, so the caller can treat it as plain text.
    /// </summary>
    internal static bool TryProcessStreamLine(
        string line,
        ExecutionResult result,
        System.Text.StringBuilder currentMessage,
        IProgress<ExecutionProgress>? progress)
    {
        if (!line.StartsWith('{'))
        {
            return false;
        }

        OpenCodeStreamEvent? evt;
        try
        {
            evt = JsonSerializer.Deserialize<OpenCodeStreamEvent>(line, JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (evt == null || string.IsNullOrEmpty(evt.Type))
        {
            return false;
        }

        ProcessStreamEvent(evt, result, currentMessage, progress);
        return true;
    }

    private static void ProcessStreamEvent(
        OpenCodeStreamEvent evt,
        ExecutionResult result,
        System.Text.StringBuilder currentMessage,
        IProgress<ExecutionProgress>? progress)
    {
        // Every event carries the session ID; report it once.
        if (!string.IsNullOrEmpty(evt.SessionId) && evt.SessionId != result.SessionId)
        {
            result.SessionId = evt.SessionId;
            progress?.Report(new ExecutionProgress
            {
                SessionId = evt.SessionId,
                IsStreaming = false
            });
        }

        switch (evt.Type)
        {
            // A text part arrives once, when it is complete.
            case "text":
            {
                var text = ReadString(evt.Part, "text")?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    if (currentMessage.Length > 0)
                    {
                        currentMessage.AppendLine().AppendLine();
                    }
                    currentMessage.Append(text);
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = text.Length > 100 ? text[..100] + "..." : text,
                        IsStreaming = true
                    });
                }
                break;
            }

            // Only sent with --thinking.
            case "reasoning":
            {
                var text = ReadString(evt.Part, "text")?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    FlushAssistantMessage(result, currentMessage);
                    result.Messages.Add(new ExecutionMessage
                    {
                        Role = "reasoning",
                        Content = text,
                        Timestamp = DateTime.UtcNow
                    });
                    progress?.Report(new ExecutionProgress
                    {
                        CurrentMessage = text.Length > 100 ? text[..100] + "..." : text,
                        IsStreaming = true,
                        IsThinkingContent = true,
                        ContentCategory = "reasoning"
                    });
                }
                break;
            }

            // Sent when a tool call finishes, with its input and its output or error.
            case "tool_use":
            {
                FlushAssistantMessage(result, currentMessage);

                var toolName = ReadString(evt.Part, "tool") ?? "unknown";
                var state = evt.Part.ValueKind == JsonValueKind.Object
                    && evt.Part.TryGetProperty("state", out var stateProp)
                    && stateProp.ValueKind == JsonValueKind.Object
                        ? stateProp
                        : default;
                var toolInput = state.ValueKind == JsonValueKind.Object
                    && state.TryGetProperty("input", out var inputProp)
                    && inputProp.ValueKind != JsonValueKind.Null
                        ? inputProp.GetRawText()
                        : null;
                var failed = ReadString(state, "status") == "error";
                var toolResult = ToolResultReader.ReadOpenCode(state);

                result.Messages.Add(new ExecutionMessage
                {
                    Role = "tool_use",
                    Content = toolName,
                    ToolName = toolName,
                    ToolInput = toolInput,
                    Timestamp = DateTime.UtcNow
                });
                result.Messages.Add(new ExecutionMessage
                {
                    Role = failed ? "tool_error" : "tool_result",
                    Content = toolResult.Text ?? string.Empty,
                    ToolName = toolName,
                    ToolOutput = toolResult.Text,
                    Images = toolResult.Images,
                    Timestamp = DateTime.UtcNow
                });
                progress?.Report(new ExecutionProgress
                {
                    ToolName = toolName,
                    IsStreaming = false
                });
                break;
            }

            // One per model call: tokens and cost for that step, summed over the run.
            case "step_finish":
            {
                if (evt.Part.ValueKind != JsonValueKind.Object)
                {
                    break;
                }

                if (evt.Part.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object)
                {
                    var input = ReadInt(tokens, "input");
                    var output = ReadInt(tokens, "output") + ReadInt(tokens, "reasoning");
                    result.InputTokens = (result.InputTokens ?? 0) + input;
                    result.OutputTokens = (result.OutputTokens ?? 0) + output;
                }

                if (evt.Part.TryGetProperty("cost", out var cost)
                    && cost.ValueKind == JsonValueKind.Number
                    && cost.TryGetDecimal(out var stepCost))
                {
                    result.CostUsd = (result.CostUsd ?? 0) + stepCost;
                }
                break;
            }

            // 2.2+: a failed model call that will be tried again. Not an error unless retries run out.
            case "retry":
            {
                var retryReason = evt.Error.ValueKind is JsonValueKind.Object or JsonValueKind.String
                    ? ReadErrorMessage(evt.Error)
                    : null;
                var attempt = evt.Attempt is > 0 ? $" (attempt {evt.Attempt})" : string.Empty;
                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = string.IsNullOrWhiteSpace(retryReason)
                        ? $"Retrying{attempt}"
                        : $"Retrying{attempt}: {retryReason}",
                    IsStreaming = false
                });
                break;
            }

            // 2.2+: run waits for the background work its prompt started before it exits.
            case "background_wait":
            {
                var count = evt.Jobs.ValueKind == JsonValueKind.Array ? evt.Jobs.GetArrayLength() : 0;
                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = count == 1
                        ? "Waiting for 1 background job"
                        : $"Waiting for {count} background jobs",
                    IsStreaming = false
                });
                break;
            }

            case "error":
            {
                var errorContent = ReadErrorMessage(evt.Error);
                result.Success = false;
                result.ErrorMessage = string.IsNullOrEmpty(result.ErrorMessage)
                    ? errorContent
                    : $"{result.ErrorMessage}\n{errorContent}";

                FlushAssistantMessage(result, currentMessage);
                result.Messages.Add(new ExecutionMessage
                {
                    Role = "system",
                    Content = errorContent,
                    Timestamp = DateTime.UtcNow
                });

                progress?.Report(new ExecutionProgress
                {
                    CurrentMessage = $"Error: {errorContent}",
                    IsStreaming = false,
                    IsErrorOutput = true
                });
                break;
            }
        }
    }

    private static void FlushAssistantMessage(ExecutionResult result, System.Text.StringBuilder currentMessage)
    {
        if (currentMessage.Length == 0)
        {
            return;
        }

        result.Messages.Add(new ExecutionMessage
        {
            Role = "assistant",
            Content = currentMessage.ToString(),
            Timestamp = DateTime.UtcNow
        });
        currentMessage.Clear();
    }

    private static string ReadErrorMessage(JsonElement error)
    {
        return error.ValueKind switch
        {
            JsonValueKind.String => error.GetString() ?? "Unknown error",
            JsonValueKind.Object =>
                (error.TryGetProperty("data", out var data) ? ReadString(data, "message") : null)
                    ?? ReadString(error, "message")
                    ?? ReadString(error, "name")
                    ?? error.GetRawText(),
            _ => "Unknown error"
        };
    }

    private static string? ReadString(JsonElement element, string propertyName)
        => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

    private static int ReadInt(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
                ? number
                : 0;

    private async Task<ExecutionResult> ExecuteRestWithSessionAsync(
        string prompt,
        string? sessionId,
        IProgress<ExecutionProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (_httpClient == null)
        {
            return new ExecutionResult
            {
                Success = false,
                ErrorMessage = "REST client is not configured."
            };
        }

        var result = new ExecutionResult { Messages = new List<ExecutionMessage>() };

        result.Messages.Add(new ExecutionMessage
        {
            Role = "user",
            Content = prompt,
            Timestamp = DateTime.UtcNow
        });

        var request = new
        {
            prompt,
            session_id = sessionId
        };

        try
        {
            var response = await _httpClient.PostAsJsonAsync("/run", request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var apiResult = await response.Content.ReadFromJsonAsync<OpenCodeApiResponse>(JsonOptions, cancellationToken);

            if (apiResult != null)
            {
                result.SessionId = apiResult.SessionId;
                result.InputTokens = apiResult.InputTokens;
                result.OutputTokens = apiResult.OutputTokens;
                result.CostUsd = apiResult.CostUsd;

                result.Messages.Add(new ExecutionMessage
                {
                    Role = "assistant",
                    Content = apiResult.Output ?? "",
                    Timestamp = DateTime.UtcNow
                });

                result.Output = apiResult.Output;
                result.Success = apiResult.Success;

                if (!apiResult.Success && !string.IsNullOrEmpty(apiResult.Error))
                {
                    result.ErrorMessage = apiResult.Error;
                }
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.ErrorMessage = ex.Message;
        }

        return result;
    }

    private async Task<string> ExecuteCliAsync(string prompt, string? sessionId, CancellationToken cancellationToken)
    {
        await EnsureCachedCliVersionAsync(cancellationToken);

        var execPath = GetExecutablePath();
        if (string.IsNullOrEmpty(execPath))
        {
            throw new InvalidOperationException("OpenCode executable path is not configured.");
        }

        // Build arguments using the centralized command builder
        // Reference: https://opencode.ai/docs/cli#run
        var argsList = BuildRunCommandArgs(prompt, sessionId);

        using var process = CreateCliProcess(execPath, argsList, WorkingDirectory);
        process.Start();

        // Close stdin to signal the CLI that no interactive input is coming.
        // Many CLI tools (including OpenCode) wait for stdin to close before processing.
        try
        {
            process.StandardInput.Close();
        }
        catch
        {
            // Ignore if stdin is already closed
        }

        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = await process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0 && !string.IsNullOrEmpty(error))
        {
            throw new InvalidOperationException($"OpenCode execution failed: {error}");
        }

        return output;
    }

    private async Task<string> ExecuteRestAsync(string prompt, CancellationToken cancellationToken)
    {
        if (_httpClient == null)
        {
            throw new InvalidOperationException("REST client is not configured.");
        }

        var request = new { prompt };
        var response = await _httpClient.PostAsJsonAsync("/run", request, cancellationToken);

        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<OpenCodeApiResponse>(JsonOptions, cancellationToken);
        return result?.Output ?? string.Empty;
    }

    public override async Task<ProviderInfo> GetProviderInfoAsync(CancellationToken cancellationToken = default)
    {
        if (ConnectionMode == ProviderConnectionMode.CLI)
        {
            await EnsureCliAuthenticationReadyAsync(cancellationToken);
        }

        // Shown only when 'opencode models' fails. Every ID is one OpenCode 2.7.0 lists, so a job
        // that picks one of them can run.
        var defaultModels = new List<string>
        {
            "anthropic/claude-opus-5-6",
            "anthropic/claude-sonnet-5-6",
            "anthropic/claude-haiku-5-5",
            "anthropic/claude-fable-5-2",
            "openai/gpt-6.3-astra",
            "openai/gpt-6.2-sol",
            "openai/gpt-6.1-terra",
            "openai/gpt-6-luna"
        };

        var info = new ProviderInfo
        {
            AvailableModels = defaultModels,
            AvailableAgents = new List<AgentInfo>
            {
                new() { Name = "build", Description = "Default, full access agent for development work", IsDefault = true },
                new() { Name = "plan", Description = "Read-only agent for analysis, code exploration, and planning", IsDefault = false }
            },
            Pricing = new PricingInfo
            {
                Currency = "USD",
                ModelMultipliers = new Dictionary<string, decimal>
                {
                    // Multiples of Claude Sonnet 5.6's price, from models.dev.
                    ["anthropic/claude-opus-5-6"] = 2.0m,
                    ["anthropic/claude-sonnet-5-6"] = 1.0m,
                    ["anthropic/claude-haiku-5-5"] = 0.05m,
                    ["anthropic/claude-fable-5-2"] = 4.0m,
                    ["openai/gpt-6.3-astra"] = 4.0m,
                    ["openai/gpt-6.2-sol"] = 1.0m,
                    ["openai/gpt-6.1-terra"] = 0.5m,
                    ["openai/gpt-6-luna"] = 0.05m
                }
            },
            AdditionalInfo = new Dictionary<string, object>
            {
                ["isAvailable"] = true
            }
        };

        if (ConnectionMode == ProviderConnectionMode.CLI)
        {
            var execPath = GetExecutablePath();
            await EnsureCachedCliVersionAsync(cancellationToken);

            // Fetch available models dynamically
            try
            {
                using var modelsTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var modelsLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, modelsTimeoutCts.Token);

                using var modelsProcess = CreateCliProcess(execPath, BuildModelsCommandArgs());
                modelsProcess.Start();

                try
                {
                    var modelsOutput = await modelsProcess.StandardOutput.ReadToEndAsync(modelsLinkedCts.Token);
                    await modelsProcess.WaitForExitAsync(modelsLinkedCts.Token);

                    if (modelsProcess.ExitCode == 0 && !string.IsNullOrWhiteSpace(modelsOutput))
                    {
                        var models = OpenCodeOutputParser.ParseModelsOutput(modelsOutput);
                        if (models.Count > 0)
                        {
                            info.AvailableModels = models;

                            foreach (var model in models)
                            {
                                if (!info.Pricing.ModelMultipliers.ContainsKey(model))
                                {
                                    info.Pricing.ModelMultipliers[model] = OpenCodeOutputParser.GetDefaultModelMultiplier(model);
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    try { modelsProcess.Kill(entireProcessTree: true); } catch { }
                    info.AdditionalInfo["modelsWarning"] = "Timed out while fetching available models, using defaults";
                }
            }
            catch (Exception ex)
            {
                info.AdditionalInfo["modelsWarning"] = $"Failed to fetch models: {ex.Message}, using defaults";
            }

            info.Version = await GetCliVersionAsync(execPath, cancellationToken: cancellationToken);
            _cachedCliVersion = ParseCliVersion(info.Version);
        }

        return info;
    }

    private async Task EnsureCachedCliVersionAsync(CancellationToken cancellationToken)
    {
        if (ConnectionMode != ProviderConnectionMode.CLI || _cachedCliVersion != null)
        {
            return;
        }

        var versionString = await GetCliVersionAsync(GetExecutablePath(), cancellationToken: cancellationToken);
        _cachedCliVersion = ParseCliVersion(versionString);
    }

    private bool SupportsCliVersion(Version minimumVersion)
        => _cachedCliVersion != null && _cachedCliVersion >= minimumVersion;

    internal static Version? ParseCliVersion(string? versionString)
    {
        if (string.IsNullOrWhiteSpace(versionString))
        {
            return null;
        }

        // 1.x prints a bare "1.19.0"; OpenCode 2 prints "opencode v2.0.26".
        return ProviderVersionReference.TryParseVersion(versionString, out var version) ? version : null;
    }

    /// <summary>
    /// Arguments for listing models. OpenCode 2 dropped --refresh and, like run, would otherwise
    /// start the shared background service.
    /// </summary>
    internal List<string> BuildModelsCommandArgs()
        => SupportsCliVersion(OpenCode2Version)
            ? ["models", "--standalone"]
            : ["models", "--refresh"];

    internal static OpenCodeUpdatePlan BuildUpdatePlan(string executablePath, string? homeDirectory = null)
    {
        homeDirectory ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(homeDirectory))
        {
            homeDirectory = Environment.GetEnvironmentVariable("HOME");
        }

        if (string.IsNullOrWhiteSpace(homeDirectory))
        {
            return new OpenCodeUpdatePlan("upgrade", null);
        }

        var localPrefix = Path.GetFullPath(Path.Combine(homeDirectory, ".local"));
        var executableFullPath = ResolveLinkTarget(Path.GetFullPath(executablePath));
        var prefixWithSeparator = EnsureTrailingDirectorySeparator(localPrefix);
        var comparison = PlatformHelper.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var nodeModulesSegment = $"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}";

        // Only an npm install under ~/.local needs npm pointed at that prefix. ~/.local/bin often
        // just links to the curl install in ~/.opencode/bin, which `opencode upgrade` detects itself.
        if (executableFullPath.StartsWith(prefixWithSeparator, comparison) &&
            executableFullPath.Contains(nodeModulesSegment, comparison))
        {
            return new OpenCodeUpdatePlan("upgrade --method npm", localPrefix);
        }

        return new OpenCodeUpdatePlan("upgrade", null);
    }

    private static string ResolveLinkTarget(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (IOException)
        {
            return path;
        }
        catch (UnauthorizedAccessException)
        {
            return path;
        }
    }

    private static string EnsureTrailingDirectorySeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    public override Task<UsageLimits> GetUsageLimitsAsync(CancellationToken cancellationToken = default)
    {
        // OpenCode has no quota of its own; metering belongs to whatever backend serves the
        // model. A self-hosted open-source model has no upstream quota at all, so report it
        // as definitively unmetered rather than "unknown" — that keeps exhaustion and
        // cooldown handling from parking a provider that will never reset.
        var model = CurrentModel ?? LastExecutedModel;
        if (!ProviderMetering.IsMetered(Type, model))
        {
            var runtime = ProviderMetering.GetModelProviderSegment(model);
            return Task.FromResult(ProviderMetering.CreateUnmeteredLimits(
                $"No usage limits. Model runs locally via {runtime}."));
        }

        var limits = new UsageLimits
        {
            LimitType = UsageLimitType.None,
            IsLimitReached = false,
            Message = "No built-in limits. Usage depends on the underlying model provider's API limits and quotas."
        };

        return Task.FromResult(limits);
    }

    // Neither major has a command that summarizes a stored session (there is no
    // "session show"; export dumps the whole transcript), so the summary comes from the job output.
    protected internal override string? BuildSessionSummaryArgs(string sessionId) => null;

    public override async Task<PromptResponse> GetPromptResponseAsync(
        string prompt,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (ConnectionMode == ProviderConnectionMode.CLI)
        {
            await EnsureCliAuthenticationReadyAsync(cancellationToken);
            await EnsureCachedCliVersionAsync(cancellationToken);

            var execPath = GetExecutablePath();
            if (string.IsNullOrEmpty(execPath))
            {
                return PromptResponse.Fail("OpenCode executable path is not configured.");
            }

            // Build arguments for simple prompt execution
            // Reference: https://opencode.ai/docs/cli#run
            var argsList = new List<string> { "run" };

            // See BuildRunCommandArgs: keep OpenCode 2 off the shared background service.
            if (SupportsCliVersion(OpenCode2Version))
            {
                argsList.Add("--standalone");
            }

            // Add model if specified
            if (!string.IsNullOrEmpty(CurrentModel))
            {
                argsList.AddRange(new[] { "--model", CurrentModel });
            }

            // Add the prompt message
            argsList.Add(prompt);

            return await ExecuteSimplePromptAsync(execPath, argsList, "OpenCode", workingDirectory, cancellationToken);
        }
        else
        {
            if (_httpClient == null)
            {
                return PromptResponse.Fail("REST API client is not configured.");
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                var request = new
                {
                    prompt = prompt,
                    max_tokens = 4096
                };

                var response = await _httpClient.PostAsJsonAsync("/v1/prompt", request, cancellationToken);
                response.EnsureSuccessStatusCode();

                var result = await response.Content.ReadFromJsonAsync<OpenCodeApiResponse>(JsonOptions, cancellationToken);

                stopwatch.Stop(); ;

                if (result?.Success == true && !string.IsNullOrEmpty(result.Output))
                {
                    return PromptResponse.Ok(result.Output, stopwatch.ElapsedMilliseconds, "opencode");
                }

                return PromptResponse.Fail(result?.Error ?? "No response content received from OpenCode API.");
            }
            catch (HttpRequestException ex)
            {
                return PromptResponse.Fail($"HTTP error calling OpenCode API: {ex.Message}");
            }
            catch (OperationCanceledException)
            {
                return PromptResponse.Fail("Request was cancelled.");
            }
            catch (Exception ex)
            {
                return PromptResponse.Fail($"Error calling OpenCode API: {ex.Message}");
            }
        }
    }

    private async Task EnsureCliAuthenticationReadyAsync(CancellationToken cancellationToken)
    {
        if (ConnectionMode != ProviderConnectionMode.CLI || string.IsNullOrWhiteSpace(_apiKey))
        {
            return;
        }

        var authPath = GetOpenCodeAuthPath();
        var authDirectory = Path.GetDirectoryName(authPath);
        if (!string.IsNullOrWhiteSpace(authDirectory))
        {
            Directory.CreateDirectory(authDirectory);
        }

        Dictionary<string, JsonElement> existingEntries = [];
        if (File.Exists(authPath))
        {
            try
            {
                await using var existingStream = File.OpenRead(authPath);
                existingEntries = await JsonSerializer.DeserializeAsync<Dictionary<string, JsonElement>>(existingStream, cancellationToken: cancellationToken) ?? [];
            }
            catch
            {
                existingEntries = [];
            }
        }

        var updatedEntries = new Dictionary<string, object?>();
        foreach (var (key, value) in existingEntries)
        {
            updatedEntries[key] = value;
        }

        updatedEntries["opencode"] = new
        {
            type = "api",
            key = _apiKey
        };

        await using var outputStream = File.Create(authPath);
        await JsonSerializer.SerializeAsync(outputStream, updatedEntries, new JsonSerializerOptions
        {
            WriteIndented = true
        }, cancellationToken);
    }

    private static string GetOpenCodeAuthPath()
    {
        var dataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(dataDirectory, "opencode", "auth.json");
    }
}

internal sealed record OpenCodeUpdatePlan(string Arguments, string? NpmConfigPrefix);

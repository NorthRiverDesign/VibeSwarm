using System.Diagnostics;
using System.Linq;
using System.Text;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Shared.Providers;

/// <summary>
/// Base class for CLI-based providers with shared execution logic.
/// Providers that primarily operate through CLI commands should inherit from this class.
/// </summary>
public abstract class CliProviderBase : ProviderBase
{
	protected readonly string? ExecutablePath;
	protected readonly string? WorkingDirectory;

	/// <summary>
	/// Default timeout for CLI test commands (version checks, etc.)
	/// </summary>
	protected virtual TimeSpan TestCommandTimeout => TimeSpan.FromSeconds(10);

	protected virtual TimeSpan PromptTimeout => TimeSpan.FromMinutes(2);

	/// <summary>
	/// Interval for reporting initialization progress while waiting for CLI output
	/// </summary>
	protected virtual TimeSpan InitializationCheckInterval => TimeSpan.FromSeconds(5);

	protected CliProviderBase(Guid id, string name, ProviderConnectionMode connectionMode, string? executablePath, string? workingDirectory)
		: base(id, name, connectionMode)
	{
		ExecutablePath = executablePath;
		WorkingDirectory = workingDirectory;
	}

	/// <summary>
	/// Folds system prompt content into the prompt text, for CLIs that take no system prompt
	/// flag (Copilot, OpenCode), so their jobs still get the build, git and summary rules.
	/// </summary>
	protected static string FoldSystemPromptIntoPrompt(string prompt, string? systemPrompt, string? appendSystemPrompt)
	{
		var instructions = PromptBuilder.JoinRuleSections(systemPrompt, appendSystemPrompt);
		return instructions == null
			? prompt
			: $"<system-instructions>\n{instructions}\n</system-instructions>\n\n{prompt}";
	}

	/// <summary>
	/// Gets the full path to the CLI executable, using platform-specific resolution.
	/// </summary>
	/// <param name="defaultExecutable">The default executable name if no path is configured</param>
	protected string ResolveExecutablePath(string defaultExecutable)
	{
		var basePath = !string.IsNullOrEmpty(ExecutablePath) ? ExecutablePath : defaultExecutable;
		return PlatformHelper.ResolveExecutablePath(basePath, ExecutablePath);
	}

	/// <summary>
	/// Escapes an argument for safe CLI usage using platform-specific escaping.
	/// </summary>
	protected static string EscapeCliArgument(string argument)
	{
		return PlatformHelper.EscapeArgument(argument).Trim('"', '\'');
	}

	/// <summary>
	/// Formats a command for display without relying on shell parsing.
	/// </summary>
	protected static string FormatCommandForDisplay(string executablePath, IEnumerable<string> args)
	{
		var escapedArgs = args.Select(PlatformHelper.EscapeArgument);
		return string.Join(" ", new[] { PlatformHelper.EscapeArgument(executablePath) }.Concat(escapedArgs));
	}

	/// <summary>
	/// Tests CLI connection by executing a version command.
	/// </summary>
	/// <param name="providerName">Name of the provider for error messages</param>
	/// <param name="versionArgs">Arguments to get version (default: --version)</param>
	protected async Task<bool> TestCliConnectionAsync(
		string executablePath,
		string providerName,
		string versionArgs = "--version",
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrEmpty(executablePath))
		{
			IsConnected = false;
			LastConnectionError = $"{providerName} executable path is not configured.";
			return false;
		}

		try
		{
			var startInfo = new ProcessStartInfo
			{
				FileName = executablePath,
				Arguments = versionArgs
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
			using var timeoutCts = new CancellationTokenSource(TestCommandTimeout);
			using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

			process.Start();

			try
			{
				process.StandardInput.Close();
			}
			catch
			{
				// Ignore if stdin is already closed
			}

			try
			{
				await process.WaitForExitAsync(linkedCts.Token);
			}
			catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
			{
				try { process.Kill(entireProcessTree: true); } catch { }
				IsConnected = false;
				LastConnectionError = BuildTimeoutErrorMessage(executablePath, versionArgs, providerName);
				return false;
			}

			var output = await process.StandardOutput.ReadToEndAsync(CancellationToken.None);
			var error = await process.StandardError.ReadToEndAsync(CancellationToken.None);

			IsConnected = process.ExitCode == 0 && !string.IsNullOrEmpty(output);

			if (!IsConnected)
			{
				LastConnectionError = BuildConnectionFailedError(executablePath, versionArgs, process.ExitCode, output, error);
			}
			else
			{
				LastConnectionError = null;
			}

			return IsConnected;
		}
		catch (System.ComponentModel.Win32Exception ex)
		{
			IsConnected = false;
			var envPath = Environment.GetEnvironmentVariable("PATH") ?? "not set";
			LastConnectionError = $"Failed to start {providerName} CLI: {ex.Message}. " +
				$"Executable path: '{executablePath}'. " +
				$"Current PATH: {envPath}. " +
				$"If running as a systemd service, ensure the executable is in a standard location " +
				$"or configure the full path to the executable in the provider settings.";
			return false;
		}
		catch (Exception ex)
		{
			IsConnected = false;
			LastConnectionError = $"Unexpected error testing {providerName} CLI connection: {ex.GetType().Name}: {ex.Message}";
			return false;
		}
	}

	protected virtual string BuildTimeoutErrorMessage(string executablePath, string args, string providerName)
	{
		return $"CLI test timed out after {TestCommandTimeout.TotalSeconds} seconds. Command: {executablePath} {args}\n" +
			"This usually indicates:\n" +
			$"  - The CLI is waiting for authentication (check if '{Path.GetFileNameWithoutExtension(executablePath)}' works in terminal)\n" +
			"  - The CLI is trying to access the network and timing out\n" +
			"  - The process doesn't have access to required environment variables\n" +
			"  - The service account doesn't have permission to run the CLI";
	}

	protected virtual string BuildConnectionFailedError(string executablePath, string args, int exitCode, string output, string error)
	{
		var errorDetails = new StringBuilder();
		errorDetails.AppendLine($"CLI test failed for command: {executablePath} {args}");
		errorDetails.AppendLine($"Exit code: {exitCode}");

		if (!string.IsNullOrEmpty(error))
		{
			errorDetails.AppendLine($"Error output: {error.Trim()}");
		}

		if (string.IsNullOrEmpty(output))
		{
			errorDetails.AppendLine($"No output received from {args} command.");
		}
		else
		{
			errorDetails.AppendLine($"Output: {output.Trim()}");
		}

		return errorDetails.ToString();
	}

	protected async Task<string> GetCliVersionAsync(string executablePath, string versionArgs = "--version", CancellationToken cancellationToken = default)
	{
		try
		{
			using var timeoutCts = new CancellationTokenSource(TestCommandTimeout);
			using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

			var startInfo = new ProcessStartInfo
			{
				FileName = executablePath,
				Arguments = versionArgs
			};

			PlatformHelper.ConfigureForCrossPlatform(startInfo);

			if (GetEffectiveEnvironmentVariables() is { Count: > 0 } environmentVariables)
			{
				foreach (var kvp in environmentVariables)
				{
					startInfo.Environment[kvp.Key] = kvp.Value;
				}
			}

			using var process = new Process { StartInfo = startInfo };
			process.Start();

			var version = await process.StandardOutput.ReadToEndAsync(linkedCts.Token);
			await process.WaitForExitAsync(linkedCts.Token);

			return FirstVersionLine(version);
		}
		catch (OperationCanceledException)
		{
			return "unknown (timeout)";
		}
		catch
		{
			return "unknown";
		}
	}

	/// <summary>
	/// Keeps the line that carries the version. Some CLIs add hints after it (Copilot prints
	/// "Run 'copilot update' to check for updates."), which would overflow the stored version.
	/// </summary>
	internal static string FirstVersionLine(string output)
	{
		var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		return lines.FirstOrDefault(line => line.Any(char.IsAsciiDigit)) ?? lines.FirstOrDefault() ?? string.Empty;
	}

	/// <summary>
	/// Updates the CLI tool to the latest version.
	/// Derived classes should override GetUpdateCommand() and GetUpdateArguments() to specify the update command.
	/// </summary>
	public override async Task<CliUpdateResult> UpdateCliAsync(CancellationToken cancellationToken = default)
	{
		var updateCommand = GetUpdateCommand();
		var updateArgs = GetUpdateArguments();

		if (string.IsNullOrEmpty(updateCommand))
		{
			return CliUpdateResult.Fail("Update command not configured for this provider");
		}

		string? previousVersion = null;

		try
		{
			// Get current version before update
			var execPath = GetDefaultExecutablePath();
			if (!string.IsNullOrEmpty(execPath))
			{
				previousVersion = await GetCliVersionAsync(execPath, cancellationToken: cancellationToken);
			}

			// Execute the update command
			var startInfo = new ProcessStartInfo
			{
				FileName = updateCommand,
				Arguments = updateArgs
			};

			PlatformHelper.ConfigureForCrossPlatform(startInfo);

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

			string? newVersion = null;
			if (!string.IsNullOrEmpty(execPath))
			{
				newVersion = await GetCliVersionAsync(execPath, cancellationToken: cancellationToken);
			}

			var combinedOutput = !string.IsNullOrEmpty(output) ? output.Trim() : null;
			return CliUpdateResult.Ok(previousVersion, newVersion, combinedOutput);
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

	/// <summary>
	/// Runs an update command to completion. Nobody can answer a prompt, so stdin is closed; both
	/// streams are read at once so a chatty stderr can't fill its pipe and stall the updater; and a
	/// run that outlives the timeout is killed rather than left behind.
	/// </summary>
	protected static async Task<(int ExitCode, string Output, string Error, bool TimedOut)> RunUpdateProcessAsync(
		ProcessStartInfo startInfo,
		CancellationToken cancellationToken)
	{
		using var process = new Process { StartInfo = startInfo };
		using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
		using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

		process.Start();
		if (startInfo.RedirectStandardInput)
		{
			process.StandardInput.Close();
		}

		try
		{
			var outputTask = process.StandardOutput.ReadToEndAsync(linkedCts.Token);
			var errorTask = process.StandardError.ReadToEndAsync(linkedCts.Token);
			await process.WaitForExitAsync(linkedCts.Token);
			return (process.ExitCode, await outputTask, await errorTask, false);
		}
		catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
		{
			return (-1, string.Empty, string.Empty, true);
		}
		finally
		{
			if (!process.HasExited)
			{
				try { process.Kill(entireProcessTree: true); } catch { }
			}
		}
	}

	protected virtual string? GetUpdateCommand() => null;
	protected virtual string GetUpdateArguments() => string.Empty;

	/// <summary>
	/// Gets the default executable path for version checking during updates.
	/// Override in derived classes to return the executable path.
	/// </summary>
	protected virtual string? GetDefaultExecutablePath() => null;

	/// <summary>
	/// Executes a simple CLI prompt and returns the response.
	/// </summary>
	protected async Task<PromptResponse> ExecuteSimplePromptAsync(
		string executablePath,
		string args,
		string providerName,
		string? workingDirectory = null,
		CancellationToken cancellationToken = default)
	{
		var stopwatch = System.Diagnostics.Stopwatch.StartNew();
		var effectiveWorkingDir = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory;

		try
		{
			var startInfo = new ProcessStartInfo
			{
				FileName = executablePath,
				Arguments = args,
				WorkingDirectory = effectiveWorkingDir
			};

			PlatformHelper.ConfigureForCrossPlatform(startInfo);
			ProtectCheckout(startInfo);

			using var process = new Process { StartInfo = startInfo };
			using var timeoutCts = new CancellationTokenSource(PromptTimeout);
			using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

			process.Start();
			try { process.StandardInput.Close(); } catch { }

			var output = await process.StandardOutput.ReadToEndAsync(linkedCts.Token);
			var error = await process.StandardError.ReadToEndAsync(linkedCts.Token);

			try
			{
				await process.WaitForExitAsync(linkedCts.Token);
			}
			catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
			{
				try { process.Kill(entireProcessTree: true); } catch { }
				return PromptResponse.Fail($"Request timed out after {PromptTimeout.TotalMinutes} minutes.");
			}

			stopwatch.Stop();

			if (process.ExitCode != 0 && !string.IsNullOrEmpty(error))
			{
				return PromptResponse.Fail($"{providerName} CLI returned error: {error}");
			}

			// Clean the output to remove tool usage lines and ANSI codes
			var cleanedOutput = OutputCleaner.CleanCliOutput(output);

			return PromptResponse.Ok(cleanedOutput, stopwatch.ElapsedMilliseconds, providerName.ToLowerInvariant());
		}
		catch (System.ComponentModel.Win32Exception ex)
		{
			return PromptResponse.Fail($"Failed to start {providerName} CLI: {ex.Message}");
		}
		catch (OperationCanceledException)
		{
			return PromptResponse.Fail("Request was cancelled.");
		}
		catch (Exception ex)
		{
			return PromptResponse.Fail($"Error executing {providerName} CLI: {ex.Message}");
		}
	}

	/// <summary>
	/// Executes a simple CLI prompt with raw arguments to avoid shell re-parsing issues.
	/// </summary>
	protected async Task<PromptResponse> ExecuteSimplePromptAsync(
		string executablePath,
		IReadOnlyList<string> args,
		string providerName,
		string? workingDirectory = null,
		CancellationToken cancellationToken = default)
	{
		var stopwatch = System.Diagnostics.Stopwatch.StartNew();
		var effectiveWorkingDir = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory;

		try
		{
			using var process = CreateCliProcess(executablePath, args, effectiveWorkingDir);
			using var timeoutCts = new CancellationTokenSource(PromptTimeout);
			using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

			process.Start();
			try { process.StandardInput.Close(); } catch { }

			var output = await process.StandardOutput.ReadToEndAsync(linkedCts.Token);
			var error = await process.StandardError.ReadToEndAsync(linkedCts.Token);

			try
			{
				await process.WaitForExitAsync(linkedCts.Token);
			}
			catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
			{
				try { process.Kill(entireProcessTree: true); } catch { }
				return PromptResponse.Fail($"Request timed out after {PromptTimeout.TotalMinutes} minutes.");
			}

			stopwatch.Stop();

			if (process.ExitCode != 0 && !string.IsNullOrEmpty(error))
			{
				return PromptResponse.Fail($"{providerName} CLI returned error: {error}");
			}

			var cleanedOutput = OutputCleaner.CleanCliOutput(output);
			return PromptResponse.Ok(cleanedOutput, stopwatch.ElapsedMilliseconds, providerName.ToLowerInvariant());
		}
		catch (System.ComponentModel.Win32Exception ex)
		{
			return PromptResponse.Fail($"Failed to start {providerName} CLI: {ex.Message}");
		}
		catch (OperationCanceledException)
		{
			return PromptResponse.Fail("Request was cancelled.");
		}
		catch (Exception ex)
		{
			return PromptResponse.Fail($"Error executing {providerName} CLI: {ex.Message}");
		}
	}

	/// <summary>
	/// Creates and starts a CLI process with standard configuration.
	/// </summary>
	protected Process CreateCliProcess(string executablePath, string args, string? workingDirectory = null)
	{
		var effectiveWorkingDir = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory;

		var startInfo = new ProcessStartInfo
		{
			FileName = executablePath,
			Arguments = args,
			WorkingDirectory = effectiveWorkingDir
		};

		PlatformHelper.ConfigureForCrossPlatform(startInfo);

		if (GetEffectiveEnvironmentVariables() is { Count: > 0 } environmentVariables)
		{
			foreach (var kvp in environmentVariables)
			{
				startInfo.Environment[kvp.Key] = kvp.Value;
			}
		}

		ProtectCheckout(startInfo);
		return new Process { StartInfo = startInfo };
	}

	/// <summary>
	/// Creates and starts a CLI process with raw arguments to avoid shell re-parsing issues.
	/// </summary>
	protected Process CreateCliProcess(string executablePath, IReadOnlyList<string> args, string? workingDirectory = null)
	{
		var effectiveWorkingDir = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory;

		var startInfo = new ProcessStartInfo
		{
			FileName = executablePath,
			WorkingDirectory = effectiveWorkingDir
		};

		PlatformHelper.ConfigureForCrossPlatform(startInfo);

		foreach (var arg in args)
		{
			startInfo.ArgumentList.Add(arg);
		}

		if (GetEffectiveEnvironmentVariables() is { Count: > 0 } environmentVariables)
		{
			foreach (var kvp in environmentVariables)
			{
				startInfo.Environment[kvp.Key] = kvp.Value;
			}
		}

		ProtectCheckout(startInfo);
		return new Process { StartInfo = startInfo };
	}

	/// <summary>
	/// Puts the CLI in the sandbox when it works in a protected project. Keyed on the folder rather
	/// than on an option, so a caller that forgets to say what the project is still gets one.
	/// </summary>
	protected void ProtectCheckout(ProcessStartInfo startInfo)
	{
		if (CheckoutSafety.Find(startInfo.WorkingDirectory) is not { } checkout)
		{
			return;
		}

		foreach (var (name, value) in SandboxInstallScriptSettings)
		{
			startInfo.Environment[name] = value;
		}

		IgnoreRepositorySettings(startInfo);
		Sandbox.Wrap(startInfo, checkout, new SandboxOptions
		{
			Provider = Type,
			KeepEnvironment = [.. GetEffectiveEnvironmentVariables()?.Keys.AsEnumerable() ?? [], .. SandboxInstallScriptSettings.Keys],
			ReadOnlyPaths = SandboxReadOnlyPaths,
			WritablePaths = [.. CurrentSandboxWritablePaths ?? [], .. GetSandboxWritablePaths()]
		});
	}

	/// <summary>
	/// Makes the CLI pass over settings the repository ships, which can run commands as it starts
	/// or send its sign-in to another server. Instructions such as CLAUDE.md still count.
	/// </summary>
	protected virtual void IgnoreRepositorySettings(ProcessStartInfo startInfo)
	{
	}

	protected static void AppendArguments(ProcessStartInfo startInfo, params string[] arguments)
	{
		if (startInfo.ArgumentList.Count == 0 && !string.IsNullOrEmpty(startInfo.Arguments))
		{
			startInfo.Arguments = $"{startInfo.Arguments} {string.Join(' ', arguments.Select(Sandbox.Quote))}";
			return;
		}

		foreach (var argument in arguments)
		{
			startInfo.ArgumentList.Add(argument);
		}
	}

	/// <summary>Files of the provider's own the sandboxed CLI writes and VibeSwarm reads.</summary>
	protected virtual IEnumerable<string?> GetSandboxWritablePaths() => [];

	/// <summary>
	/// Packages run no scripts of their own as they are installed: the most common way malware
	/// arrives through a dependency. The agent can still run one it needs by name.
	/// </summary>
	internal static readonly IReadOnlyDictionary<string, string> SandboxInstallScriptSettings = new Dictionary<string, string>
	{
		["npm_config_ignore_scripts"] = "true",
		["YARN_ENABLE_SCRIPTS"] = "false"
	};

	protected void ReportProcessStarted(int processId, IProgress<ExecutionProgress>? progress, string? fullCommand = null)
	{
		progress?.Report(new ExecutionProgress
		{
			ProcessId = processId,
			CommandUsed = fullCommand,
			IsStreaming = false
		});

		progress?.Report(new ExecutionProgress
		{
			OutputLine = $"[System] Process started (PID: {processId}). Waiting for CLI to initialize...",
			IsStreaming = true
		});
	}

	/// <summary>
	/// Creates an initialization monitoring task that reports progress while waiting for first output.
	/// </summary>
	protected Task CreateInitializationMonitorAsync(
		Func<bool> hasOutputReceived,
		IProgress<ExecutionProgress>? progress,
		CancellationToken cancellationToken)
	{
		var lastOutputTime = DateTime.UtcNow;
		var warningsSent = 0;

		return Task.Run(async () =>
		{
			try
			{
				while (!cancellationToken.IsCancellationRequested)
				{
					await Task.Delay(InitializationCheckInterval, cancellationToken);

					if (hasOutputReceived())
					{
						break;
					}

					var waitTime = DateTime.UtcNow - lastOutputTime;
					warningsSent++;

					var waitMessage = warningsSent switch
					{
						1 => $"[System] Still initializing... (waited {waitTime.TotalSeconds:F0}s).",
						2 => $"[System] Still waiting for response... (waited {waitTime.TotalSeconds:F0}s).",
						_ => $"[System] Still waiting ({waitTime.TotalSeconds:F0}s)... Process is running."
					};

					progress?.Report(new ExecutionProgress
					{
						OutputLine = waitMessage,
						IsStreaming = true
					});

					progress?.Report(new ExecutionProgress
					{
						CurrentMessage = $"Waiting for CLI response ({waitTime.TotalSeconds:F0}s)...",
						IsStreaming = false
					});
				}
			}
			catch (OperationCanceledException)
			{
				// Expected when process completes or is cancelled
			}
		}, cancellationToken);
	}

	protected async Task WaitForProcessExitAsync(
		Process process,
		CancellationTokenSource initMonitorCts,
		CancellationToken cancellationToken)
	{
		try
		{
			await process.WaitForExitAsync(cancellationToken);
			initMonitorCts.Cancel();
		}
		catch (OperationCanceledException)
		{
			initMonitorCts.Cancel();
			PlatformHelper.TryKillProcessTree(process.Id);
			throw;
		}
	}

	protected async Task WaitForOutputStreamsAsync(
		TaskCompletionSource<bool> outputComplete,
		TaskCompletionSource<bool> errorComplete,
		TimeSpan timeout = default)
	{
		if (timeout == default)
		{
			timeout = TimeSpan.FromSeconds(10);
		}

		var outputTimeout = Task.Delay(timeout, CancellationToken.None);
		await Task.WhenAny(Task.WhenAll(outputComplete.Task, errorComplete.Task), outputTimeout);
	}

	/// <summary>
	/// Generates a summary from execution output by looking for action-oriented statements.
	/// Delegates to the shared OutputSummaryHelper utility.
	/// </summary>
	protected static string GenerateSummaryFromOutput(string output)
		=> OutputSummaryHelper.GenerateSummaryFromOutput(output);

	// Retrieving a session summary has the same shape for every CLI provider: ask the CLI about
	// the stored session, pull the usable text out of stdout, and fall back to summarizing the
	// job's own output. Providers differ only in the four hooks below.

	protected const string SessionSummaryPrompt =
		"Please provide a concise summary (1-2 sentences) of what was accomplished in this session, suitable for a git commit message. Focus on the key changes made.";

	protected virtual TimeSpan SessionSummaryTimeout => TimeSpan.FromSeconds(30);

	/// <summary>
	/// The arguments that ask the CLI about <paramref name="sessionId"/>. Return null for a
	/// provider that cannot read back a stored session; the output-based fallback is used instead.
	/// </summary>
	protected internal abstract string? BuildSessionSummaryArgs(string sessionId);

	/// <summary>
	/// Pulls the summary text out of the CLI's stdout. Null or whitespace falls through to the
	/// output-based fallback.
	/// </summary>
	protected internal virtual string? ExtractSessionSummary(string output) => output.Trim();

	/// <summary>
	/// Runs before the summary process starts, for providers that must settle authentication first.
	/// </summary>
	protected virtual Task PrepareForSessionSummaryAsync(CancellationToken cancellationToken)
		=> Task.CompletedTask;

	public override async Task<SessionSummary> GetSessionSummaryAsync(
		string? sessionId,
		string? workingDirectory = null,
		string? fallbackOutput = null,
		CancellationToken cancellationToken = default)
	{
		var summary = new SessionSummary();
		var args = string.IsNullOrEmpty(sessionId) ? null : BuildSessionSummaryArgs(sessionId);
		// GetDefaultExecutablePath is each provider's resolved CLI path - the same value the
		// update and version-check paths use.
		var execPath = args == null ? null : GetDefaultExecutablePath();

		if (args != null && execPath != null && ConnectionMode == ProviderConnectionMode.CLI)
		{
			try
			{
				await PrepareForSessionSummaryAsync(cancellationToken);

				var startInfo = new ProcessStartInfo
				{
					FileName = execPath,
					Arguments = args,
					WorkingDirectory = workingDirectory ?? WorkingDirectory ?? PlatformHelper.NeutralDirectory
				};

				PlatformHelper.ConfigureForCrossPlatform(startInfo);
				ProtectCheckout(startInfo);

				using var process = new Process { StartInfo = startInfo };
				using var timeoutCts = new CancellationTokenSource(SessionSummaryTimeout);
				using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

				try
				{
					process.Start();
					process.StandardInput.Close();

					var output = await process.StandardOutput.ReadToEndAsync(linkedCts.Token);
					await process.WaitForExitAsync(linkedCts.Token);

					if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
					{
						var extracted = ExtractSessionSummary(output);
						if (!string.IsNullOrWhiteSpace(extracted))
						{
							summary.Success = true;
							summary.Summary = extracted;
							summary.Source = "session";
							return summary;
						}
					}
				}
				catch (OperationCanceledException)
				{
					try { PlatformHelper.TryKillProcessTree(process.Id); } catch { }
				}
			}
			catch
			{
				// Fall through to the output-based summary.
			}
		}

		if (!string.IsNullOrEmpty(fallbackOutput))
		{
			summary.Summary = GenerateSummaryFromOutput(fallbackOutput);
			summary.Success = !string.IsNullOrEmpty(summary.Summary);
			summary.Source = "output";
			return summary;
		}

		summary.Success = false;
		summary.ErrorMessage = "No session ID or output available to generate summary";
		return summary;
	}
}

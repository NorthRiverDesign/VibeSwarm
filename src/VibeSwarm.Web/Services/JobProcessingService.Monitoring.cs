using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Web.Services;

public partial class JobProcessingService
{
    /// <summary>
    /// Invokes a SignalR/job-update notification with uniform error handling.
    /// Failures are logged as warnings so the job can still complete even when the
    /// notification channel is temporarily down (e.g. hub restart, client disconnected).
    /// </summary>
    private async Task NotifyAsync(
        Guid jobId,
        Func<IJobUpdateService, Task> notify,
        [CallerMemberName] string caller = "")
    {
        if (_jobUpdateService is null) return;
        try
        {
            await notify(_jobUpdateService);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Notification {Caller} failed for job {JobId}", caller, jobId);
        }
    }

    /// <summary>
    /// Monitors for cancellation requests and sends regular heartbeats.
    /// Does NOT use the passed dbContext - creates its own scopes to avoid disposal issues.
    /// </summary>
    private async Task MonitorCancellationAndHeartbeatAsync(
        Guid jobId,
        JobExecutionContext executionContext,
        CancellationToken cancellationToken)
    {
        var heartbeatInterval = TimeSpan.FromSeconds(30); // Reduced frequency to avoid database contention
        var cancellationCheckInterval = TimeSpan.FromSeconds(5); // Check cancellation less frequently
        var lastHeartbeat = DateTime.UtcNow;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    // Check for cancellation request with a fresh scope
                    using (var checkScope = _scopeFactory.CreateScope())
                    {
                        var checkDbContext = checkScope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>();
                        var job = await checkDbContext.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

                        if (job?.CancellationRequested == true)
                        {
                            _logger.LogInformation("Cancellation requested for job {JobId}", jobId);
                            executionContext.CancellationTokenSource?.Cancel();
                            break;
                        }
                    }

                    // Send heartbeat periodically with a fresh scope
                    var now = DateTime.UtcNow;
                    if (now - lastHeartbeat >= heartbeatInterval)
                    {
                        lastHeartbeat = now;
                        using (var heartbeatScope = _scopeFactory.CreateScope())
                        {
                            var heartbeatDbContext = heartbeatScope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>();
                            var heartbeatJob = await heartbeatDbContext.Jobs.FindAsync(new object[] { jobId }, cancellationToken);
                            if (heartbeatJob != null)
                            {
                                heartbeatJob.LastHeartbeatAt = now;

                                // Persist console output buffer periodically so page refreshes show accumulated output
                                var currentOutput = executionContext.GetConsoleOutput();
                                if (!string.IsNullOrEmpty(currentOutput))
                                {
                                    heartbeatJob.ConsoleOutput = currentOutput;
                                }

                                await heartbeatDbContext.SaveChangesAsync(cancellationToken);
                            }
                        }
                        _logger.LogDebug("Sent heartbeat for job {JobId}", jobId);

                        await NotifyAsync(jobId, svc => svc.NotifyJobHeartbeat(jobId, now));
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Scope was disposed, create a new one on next iteration
                    _logger.LogWarning("DbContext was disposed in heartbeat monitor for job {JobId}, will retry", jobId);
                }

                await Task.Delay(cancellationCheckInterval, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when cancelled
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error in cancellation/heartbeat monitor for job {JobId}", jobId);
        }
    }

    private Task NotifyStatusChangedAsync(Guid jobId, JobStatus status)
        => NotifyAsync(jobId, svc => svc.NotifyJobStatusChanged(jobId, status.ToString()));

    private Task NotifyJobActivityAsync(Guid jobId, string activity, DateTime timestamp)
        => NotifyAsync(jobId, svc => svc.NotifyJobActivity(jobId, activity, timestamp));

    private Task NotifyJobMessageAddedAsync(Guid jobId)
        => NotifyAsync(jobId, svc => svc.NotifyJobMessageAdded(jobId));

    private async Task NotifyJobCompletedAsync(Guid jobId, bool success, string? errorMessage = null)
    {
        await NotifyAsync(jobId, svc => svc.NotifyJobCompleted(jobId, success, errorMessage));

        // Handle idea state when job completes (reset IsProcessing for failed jobs, remove for successful ones)
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var ideaService = scope.ServiceProvider.GetRequiredService<IIdeaService>();
            await ideaService.HandleJobCompletionAsync(jobId, success);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to handle idea completion for job {JobId}", jobId);
        }

        TriggerProcessing();
    }

    private Task NotifyJobGitDiffUpdatedAsync(Guid jobId, bool hasChanges)
        => NotifyAsync(jobId, svc => svc.NotifyJobGitDiffUpdated(jobId, hasChanges));

    /// <summary>
    /// Gets temporary execution resources for the given provider, including MCP config and bash env files when needed.
    /// </summary>
	private async Task<(string? McpConfigPath, string? BashEnvPath, List<string>? AdditionalArgs, McpExecutionResources? Resources)> GetMcpExecutionOptionsAsync(
		Guid providerId,
		Project? project,
		string? workingDirectory,
		string? browserExecutablePath,
		string? browserSecretsFilePath,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var mcpConfigService = scope.ServiceProvider.GetRequiredService<IMcpConfigService>();
            var providerService = scope.ServiceProvider.GetRequiredService<IProviderService>();

            // Get the provider to determine its type
			var provider = await providerService.GetByIdAsync(providerId);
			if (provider == null)
			{
				_logger.LogWarning("Could not find provider {ProviderId} to generate MCP config", providerId);
				return (null, null, null, null);
			}

			var resources = await mcpConfigService.GenerateExecutionResourcesAsync(
				provider.Type,
				project,
				workingDirectory,
				browserExecutablePath,
				cancellationToken,
				browserSecretsFilePath);
			if (!string.IsNullOrEmpty(resources?.ConfigFilePath))
			{
				_logger.LogDebug("Generated MCP config at {ConfigPath} for provider {ProviderId}", resources.ConfigFilePath, providerId);
			}

			return (resources?.ConfigFilePath, resources?.BashEnvFilePath, null, resources);
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to generate MCP config for provider {ProviderId}", providerId);
			return (null, null, null, null);
		}
	}

	private void CleanupMcpExecutionResources(McpExecutionResources? resources)
	{
		if (resources == null)
		{
			return;
		}

		try
		{
			using var scope = _scopeFactory.CreateScope();
			var mcpConfigService = scope.ServiceProvider.GetRequiredService<IMcpConfigService>();
			mcpConfigService.CleanupExecutionResources(resources);
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to clean up MCP execution resources");
		}
	}

    private async Task<string?> PrepareProjectMemoryFileAsync(Project? project, CancellationToken cancellationToken)
    {
        if (project == null)
        {
            return null;
        }

        using var scope = _scopeFactory.CreateScope();
        var projectMemoryService = scope.ServiceProvider.GetRequiredService<IProjectMemoryService>();
        return await projectMemoryService.PrepareMemoryFileAsync(project, cancellationToken);
    }

    private async Task PersistProjectMemoryAsync(Guid? projectId, string? projectMemoryFilePath, CancellationToken cancellationToken)
    {
        if (!projectId.HasValue || string.IsNullOrWhiteSpace(projectMemoryFilePath))
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var projectMemoryService = scope.ServiceProvider.GetRequiredService<IProjectMemoryService>();
        await projectMemoryService.SyncMemoryFromFileAsync(projectId.Value, projectMemoryFilePath, cancellationToken);
    }

    private async Task ApplyLocalEnvironmentSetupResultAsync(Job job, string? workingDirectory)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var localEnvironmentSetupService = scope.ServiceProvider.GetRequiredService<ILocalEnvironmentSetupService>();
            var environment = await localEnvironmentSetupService.ApplyResultAsync(job.ProjectId, workingDirectory, CancellationToken.None);
            if (environment != null)
            {
                _logger.LogInformation("Local setup job {JobId} saved the Local environment at {Url}", job.Id, environment.Url);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save the Local environment reported by job {JobId}", job.Id);
        }
    }

    /// <summary>
    /// Saves a run's conversation to the job's message feed. A provider that echoes its prompt
    /// back as a user message is repeating VibeSwarm's composed prompt, not anything the user
    /// said; the user's own messages (follow-ups, answers to questions) are recorded when sent.
    /// Images the tools returned are kept as the message's attachments.
    /// </summary>
    private async Task SaveRunMessagesAsync(IJobService jobService, Guid jobId, ExecutionResult result)
    {
        var saved = result.Messages
            .Select(m => (Message: new JobMessage
            {
                Role = ParseMessageRole(m.Role),
                Content = m.Content,
                ToolName = m.ToolName,
                ToolInput = m.ToolInput,
                ToolOutput = m.ToolOutput,
                CreatedAt = m.Timestamp
            }, m.Images))
            .Where(entry => entry.Message.Role != MessageRole.User)
            .ToList();

        if (saved.Count == 0)
        {
            return;
        }

        await KeepScreenshotsAsync(jobId, saved.Where(entry => entry.Images.Count > 0).ToList());

        var messages = saved.Select(entry => entry.Message).ToList();
        await jobService.AddMessagesAsync(jobId, messages, CancellationToken.None);
        await NotifyJobMessageAddedAsync(jobId);
    }

    /// <summary>
    /// Saves the images a run's tools returned beside its messages, unless the setting is off. The
    /// messages matter more than their pictures, so a failure here only costs the pictures.
    /// </summary>
    private async Task KeepScreenshotsAsync(Guid jobId, IReadOnlyList<(JobMessage Message, IReadOnlyList<ToolResultImage> Images)> results)
    {
        if (results.Count == 0)
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            await JobScreenshots.AttachAsync(
                scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>(),
                scope.ServiceProvider.GetRequiredService<IProjectMemoryService>(),
                jobId,
                results,
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to keep the screenshots of job {JobId}", jobId);
        }
    }

    private static MessageRole ParseMessageRole(string role)
    {
        return role.ToLowerInvariant() switch
        {
            "user" => MessageRole.User,
            "assistant" => MessageRole.Assistant,
            "system" => MessageRole.System,
            "thinking" => MessageRole.System,
            "reasoning" => MessageRole.System,
            "reasoning_summary" => MessageRole.System,
            "plan" => MessageRole.System,
            "tool_use" => MessageRole.ToolUse,
            "tool_result" => MessageRole.ToolResult,
            "tool_error" => MessageRole.ToolResult,
            _ => MessageRole.Assistant
        };
    }
}

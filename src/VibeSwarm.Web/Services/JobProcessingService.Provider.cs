using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

public partial class JobProcessingService
{
    /// <summary>
    /// Records usage from an execution result and checks for exhaustion warnings.
    /// </summary>
    private async Task RecordUsageAndCheckExhaustionAsync(
        Guid providerId,
        string providerName,
        Guid jobId,
        ExecutionResult result,
        IProvider provider,
        CancellationToken cancellationToken)
    {
        try
        {
            using var usageScope = _scopeFactory.CreateScope();
            var providerUsageService = usageScope.ServiceProvider.GetService<IProviderUsageService>();
            if (providerUsageService == null)
                return;

            var usageResult = await RefreshProviderUsageAsync(provider, result, cancellationToken);

            // Record the usage
            await providerUsageService.RecordUsageAsync(providerId, jobId, usageResult, cancellationToken);

            // Check for exhaustion warning and broadcast via SignalR
            var warning = await providerUsageService.CheckExhaustionAsync(providerId, cancellationToken: cancellationToken);
            if (warning != null && _jobUpdateService != null)
            {
                await _jobUpdateService.NotifyProviderUsageWarning(
                    providerId,
                    providerName,
                    warning.PercentUsed,
                    warning.Message,
                    warning.IsExhausted,
                    warning.ResetTime);

                if (warning.IsExhausted)
                {
                    _logger.LogWarning("Provider {ProviderName} has reached usage limit after job {JobId}", providerName, jobId);
                }
                else
                {
                    _logger.LogInformation("Provider {ProviderName} is at {PercentUsed}% usage after job {JobId}",
                        providerName, warning.PercentUsed, jobId);
                }
            }
        }
        catch (Exception ex)
        {
            // Don't fail job processing due to usage tracking errors
            _logger.LogWarning(ex, "Failed to record usage for job {JobId}", jobId);
        }
    }

    /// <summary>
    /// Files what the CLI said about itself during the run (retired features, refused options)
    /// against its provider type, so the Providers page shows it. Never fails the job.
    /// </summary>
    private async Task RecordHarnessNoticesAsync(Guid jobId, ProviderType providerType, HarnessNoticeScanner? scanner)
    {
        var notices = scanner?.Notices;
        if (notices == null || notices.Count == 0)
        {
            return;
        }

        try
        {
            using var noticeScope = _scopeFactory.CreateScope();
            var noticeService = noticeScope.ServiceProvider.GetService<ProviderNoticeService>();
            if (noticeService != null)
            {
                await noticeService.RecordAsync(providerType, notices, scanner!.CliVersion, jobId, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record {ProviderType} CLI notices for job {JobId}", providerType, jobId);
        }
    }

    private async Task<ExecutionResult> RefreshProviderUsageAsync(
        IProvider provider,
        ExecutionResult result,
        CancellationToken cancellationToken)
    {
        try
        {
            var latestLimits = await provider.GetUsageLimitsAsync(cancellationToken);
            if (ShouldApplyProviderUsage(latestLimits))
            {
                result.DetectedUsageLimits = MergeUsageLimits(result.DetectedUsageLimits, latestLimits);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to refresh provider usage snapshot for provider {ProviderId}", provider.Id);
        }

        return result;
    }

    /// <summary>
    /// Reads a session-limited provider's usage live before a job starts, so the session check
    /// also sees usage from outside VibeSwarm, such as another session on the same account.
    /// If the reading fails, the stored figures stand.
    /// </summary>
    private async Task ReadSessionUsageBeforeStartAsync(
        Provider providerConfig,
        VibeSwarmDbContext dbContext,
        CancellationToken cancellationToken)
    {
        try
        {
            var now = DateTime.UtcNow;
            var summary = await dbContext.ProviderUsageSummaries
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ProviderId == providerConfig.Id, cancellationToken);
            var storedHold = await ProviderSessionLimitGuard.GetHoldAsync(dbContext, providerConfig.Id, now, cancellationToken, countRunningJobs: true);
            var readingIsFree = ProviderCapabilities.IsUsageRefreshFree(providerConfig);
            if (!ProviderSessionLimitGuard.NeedsLiveReading(summary, storedHold, now, readingIsFree))
            {
                return;
            }

            using var usageScope = _scopeFactory.CreateScope();
            var providerUsageService = usageScope.ServiceProvider.GetService<IProviderUsageService>();
            if (providerUsageService == null)
            {
                return;
            }

            var limits = await CreateProviderInstance(providerConfig).RefreshUsageLimitsAsync(cancellationToken);
            if (limits == null || !ShouldApplyProviderUsage(limits))
            {
                return;
            }

            await providerUsageService.ApplyDetectedLimitsAsync(providerConfig.Id, limits, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read session usage for provider {ProviderName} before starting a job; using stored figures",
                providerConfig.Name);
        }
    }

    /// <summary>
    /// Explains a provider cooldown that comes from its session limit and tells connected
    /// clients. Returns null when the cooldown has another cause.
    /// </summary>
    private async Task<string?> DescribeSessionLimitHoldAsync(
        Guid jobId,
        Provider providerConfig,
        DateTime cooldownUntil,
        VibeSwarmDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var hold = await ProviderSessionLimitGuard.GetHoldAsync(dbContext, providerConfig.Id, DateTime.UtcNow, cancellationToken, countRunningJobs: true);
        if (hold == null || hold.Until != cooldownUntil)
        {
            return null;
        }

        var message = hold.Describe(providerConfig.Name);
        _logger.LogWarning("Job {JobId} waits for the session limit: {Message}", jobId, message);

        if (_jobUpdateService != null)
        {
            await _jobUpdateService.NotifyProviderUsageWarning(
                providerConfig.Id,
                providerConfig.Name,
                hold.PercentUsed,
                message,
                hold.PercentUsed >= 100,
                hold.Until);
        }

        return message;
    }

    private async Task<string?> ValidateProviderAvailabilityAsync(
        Guid jobId,
        Provider providerConfig,
        IProvider provider,
        CancellationToken cancellationToken)
    {
        if (!providerConfig.IsEnabled)
        {
            return "Provider is disabled";
        }

        _logger.LogInformation("Running preflight health checks for job {JobId} against provider {ProviderName}",
            jobId, providerConfig.Name);

        var isConnected = await provider.TestConnectionAsync(cancellationToken);
        if (!isConnected)
        {
            var errorMessage = "Preflight check failed: Could not connect to provider. ";
            if (!string.IsNullOrEmpty(provider.LastConnectionError))
            {
                errorMessage += provider.LastConnectionError;
                _logger.LogWarning("Provider connection test failed for job {JobId}: {Error}", jobId, provider.LastConnectionError);
            }
            else
            {
                errorMessage += "Ensure the CLI is installed and accessible from the host system.";
                _logger.LogWarning("Provider connection test failed for job {JobId} with no error details", jobId);
            }

            return errorMessage;
        }

        var providerInfo = await provider.GetProviderInfoAsync(cancellationToken);
        if (providerInfo.AdditionalInfo.TryGetValue("isAvailable", out var isAvailableObj) &&
            isAvailableObj is bool isAvailable &&
            !isAvailable)
        {
            return providerInfo.AdditionalInfo.TryGetValue("unavailableReason", out var reasonObj)
                ? reasonObj?.ToString() ?? "Provider not available"
                : "Provider not available";
        }

        using var usageScope = _scopeFactory.CreateScope();
        var providerUsageService = usageScope.ServiceProvider.GetService<IProviderUsageService>();
        if (providerUsageService != null)
        {
            var exhaustionWarning = await providerUsageService.CheckExhaustionAsync(providerConfig.Id, cancellationToken: cancellationToken);
            if (exhaustionWarning?.IsExhausted == true)
            {
                var reason = $"Provider usage limit exhausted: {exhaustionWarning.Message}";
                _logger.LogWarning("Job {JobId} blocked due to provider usage exhaustion: {Message}", jobId, exhaustionWarning.Message);

                if (_jobUpdateService != null)
                {
                    await _jobUpdateService.NotifyProviderUsageWarning(
                        providerConfig.Id,
                        providerConfig.Name,
                        exhaustionWarning.PercentUsed,
                        exhaustionWarning.Message,
                        exhaustionWarning.IsExhausted,
                        exhaustionWarning.ResetTime);
                }

                return reason;
            }
        }

        return null;
    }

    private static bool ShouldApplyProviderUsage(UsageLimits? limits)
    {
        return limits != null && (
            limits.IsLimitReached ||
            limits.CurrentUsage.HasValue ||
            limits.MaxUsage.HasValue ||
            limits.ResetTime.HasValue ||
            limits.Windows.Count > 0);
    }

    private static UsageLimits MergeUsageLimits(UsageLimits? existing, UsageLimits latest)
    {
        return UsageLimitWindowHelper.Merge(existing, latest);
    }

    /// <summary>
    /// Bare mode requires a direct API key (ANTHROPIC_API_KEY). When the provider has no API key
    /// configured, Claude CLI uses OAuth session auth which --bare disables.
    /// </summary>
    private IProvider CreateProviderInstance(Provider config)
    {
        if (ProviderFactoryOverride != null)
        {
            return ProviderFactoryOverride(config);
        }

        return (config.Type, config.ConnectionMode) switch
        {
            (ProviderType.Claude, ProviderConnectionMode.SDK) => new ClaudeSdkProvider(config),
            (ProviderType.Copilot, ProviderConnectionMode.SDK) => new CopilotSdkProvider(config),
            (ProviderType.OpenCode, _) => new OpenCodeProvider(config),
            (ProviderType.Claude, _) => new ClaudeProvider(config),
            (ProviderType.Copilot, _) => new CopilotProvider(config),
            _ => throw new NotSupportedException($"Provider type {config.Type} with mode {config.ConnectionMode} is not supported.")
        };
    }

    private static async Task RecordProviderAttemptAsync(
        Guid jobId,
        Guid providerId,
        string providerName,
        string? modelId,
        int attemptOrder,
        string reason,
        VibeSwarmDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var attempt = await dbContext.JobProviderAttempts
            .FirstOrDefaultAsync(a => a.JobId == jobId && a.AttemptOrder == attemptOrder, cancellationToken);

        if (attempt != null)
        {
            attempt.ProviderId = providerId;
            attempt.ProviderName = providerName;
            attempt.ModelId = modelId;
            attempt.Reason = reason;
            attempt.AttemptedAt = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        dbContext.JobProviderAttempts.Add(new JobProviderAttempt
        {
            JobId = jobId,
            ProviderId = providerId,
            ProviderName = providerName,
            ModelId = modelId,
            AttemptOrder = attemptOrder,
            Reason = reason,
            WasSuccessful = false,
            AttemptedAt = DateTime.UtcNow
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task UpdateProviderAttemptOutcomeAsync(
        Guid jobId,
        int attemptOrder,
        bool wasSuccessful,
        string? modelId,
        VibeSwarmDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var attempt = await dbContext.JobProviderAttempts
            .FirstOrDefaultAsync(a => a.JobId == jobId && a.AttemptOrder == attemptOrder, cancellationToken);

        if (attempt == null)
        {
            return;
        }

        attempt.WasSuccessful = wasSuccessful;
        attempt.ModelId = modelId ?? attempt.ModelId;
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

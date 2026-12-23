using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Inference;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>A provider instance that records the one run it is asked for and returns a set result.</summary>
internal sealed class RecordingProvider : IProvider
{
	public Guid Id { get; init; } = Guid.NewGuid();
	public string Name { get; init; } = "Recording provider";
	public ProviderType Type { get; init; } = ProviderType.Claude;
	public ProviderConnectionMode ConnectionMode { get; init; } = ProviderConnectionMode.CLI;
	public bool IsConnected => true;
	public string? LastConnectionError => null;
	public ExecutionResult Result { get; set; } = new() { Success = true, Output = "ok" };
	public List<(string Prompt, ExecutionOptions Options)> Runs { get; } = [];

	public Task<ExecutionResult> ExecuteWithOptionsAsync(string prompt, ExecutionOptions options, IProgress<ExecutionProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		Runs.Add((prompt, options));
		return Task.FromResult(Result);
	}

	public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
	public Task<string> ExecuteAsync(string prompt, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task<ExecutionResult> ExecuteWithSessionAsync(string prompt, string? sessionId = null, string? workingDirectory = null, IProgress<ExecutionProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task<ProviderInfo> GetProviderInfoAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderInfo());
	public Task<UsageLimits> GetUsageLimitsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new UsageLimits());
	public Task<SessionSummary> GetSessionSummaryAsync(string? sessionId, string? workingDirectory = null, string? fallbackOutput = null, CancellationToken cancellationToken = default) => Task.FromResult(new SessionSummary());
	public Task<PromptResponse> GetPromptResponseAsync(string prompt, string? workingDirectory = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task<CliUpdateResult> UpdateCliAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task<UsageLimits?> RefreshUsageLimitsAsync(CancellationToken cancellationToken = default) => Task.FromResult<UsageLimits?>(null);
}

internal sealed class StubProviderService(IReadOnlyList<Provider> providers, IProvider? instance) : FakeProviderServiceBase
{
	public override Task<Provider?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
		=> Task.FromResult(providers.FirstOrDefault(p => p.Id == id));

	public override IProvider? CreateInstance(Provider config) => instance;
}

internal sealed class StubInferenceProviderService(IReadOnlyList<InferenceProvider> providers) : FakeInferenceProviderServiceBase
{
	public override Task<InferenceProvider?> GetByIdAsync(Guid id, CancellationToken ct = default)
		=> Task.FromResult(providers.FirstOrDefault(p => p.Id == id));
}

internal sealed class ScriptedInference(Func<InferenceRequest, InferenceResponse> respond) : IInferenceService
{
	public List<InferenceRequest> Requests { get; } = [];

	public Task<InferenceResponse> GenerateAsync(InferenceRequest request, CancellationToken ct = default)
	{
		Requests.Add(request);
		return Task.FromResult(respond(request));
	}

	public Task<InferenceHealthResult> ProbeAsync(InferenceProbeRequest request, CancellationToken ct = default) => throw new NotSupportedException();
	public Task<InferenceHealthResult> CheckHealthAsync(string? endpoint = null, InferenceProviderType? providerType = null, CancellationToken ct = default) => throw new NotSupportedException();
	public Task<List<DiscoveredModel>> GetAvailableModelsAsync(string? endpoint = null, InferenceProviderType? providerType = null, CancellationToken ct = default) => throw new NotSupportedException();
	public Task<InferenceResponse> GenerateForTaskAsync(string taskType, string prompt, string? systemPrompt = null, CancellationToken ct = default) => throw new NotSupportedException();
}

internal sealed class RecordingUsageService : IProviderUsageService
{
	public List<(Guid ProviderId, Guid? JobId)> Recorded { get; } = [];

	/// <summary>The tokens and cost of each recorded run, in order.</summary>
	public List<(int? InputTokens, int? OutputTokens, decimal? CostUsd)> Usage { get; } = [];

	public Task RecordUsageAsync(Guid providerId, Guid? jobId, ExecutionResult executionResult, CancellationToken cancellationToken = default)
	{
		Recorded.Add((providerId, jobId));
		Usage.Add((executionResult.InputTokens, executionResult.OutputTokens, executionResult.CostUsd));
		return Task.CompletedTask;
	}

	public Task<UsageExhaustionWarning?> CheckExhaustionAsync(Guid providerId, int warningThreshold = 80, CancellationToken cancellationToken = default) => Task.FromResult<UsageExhaustionWarning?>(null);
	public Task<ProviderUsageSummary?> GetUsageSummaryAsync(Guid providerId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task<Dictionary<Guid, ProviderUsageSummary>> GetAllUsageSummariesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task<List<ProviderUsageRecord>> GetUsageHistoryAsync(Guid providerId, int limit = 100, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task UpdateVersionInfoAsync(Guid providerId, string version, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task<ProviderUsageSummary> ApplyDetectedLimitsAsync(Guid providerId, UsageLimits limits, CancellationToken cancellationToken = default) => throw new NotSupportedException();
	public Task ResetPeriodAsync(Guid providerId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>A consult service that answers from a script, for code that asks a second model.</summary>
internal sealed class ScriptedConsultService(Func<ConsultRequest, ConsultResult> respond) : IReadOnlyConsultService
{
	public List<ConsultRequest> Requests { get; } = [];

	public Task<ConsultResult> ConsultAsync(ConsultRequest request, CancellationToken cancellationToken = default)
	{
		Requests.Add(request);
		return Task.FromResult(respond(request));
	}
}

/// <summary>A Lead service holding a fixed status, recording what the page asks of it.</summary>
internal sealed class FakeLeadService(LeadStatus? status = null) : ILeadService
{
	public LeadStatus Status { get; } = status ?? new LeadStatus();
	public List<Guid> Approved { get; } = [];
	public List<Guid> Dismissed { get; } = [];
	public int ReviewsStarted { get; private set; }

	public Task<LeadStatus> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(Status);
	public Task<IReadOnlyList<LeadReview>> GetReviewsAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LeadReview>>([]);

	public Task<LeadReview> StartReviewAsync(Guid projectId, CancellationToken cancellationToken = default)
	{
		ReviewsStarted++;
		return Task.FromResult(new LeadReview { ProjectId = projectId });
	}

	public Task CancelReviewAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.CompletedTask;

	public Task<Idea?> ApproveSuggestionAsync(Guid ideaId, CancellationToken cancellationToken = default)
	{
		Approved.Add(ideaId);
		return Task.FromResult<Idea?>(new Idea { Id = ideaId });
	}

	public Task DismissSuggestionAsync(Guid ideaId, CancellationToken cancellationToken = default)
	{
		Dismissed.Add(ideaId);
		return Task.CompletedTask;
	}
}

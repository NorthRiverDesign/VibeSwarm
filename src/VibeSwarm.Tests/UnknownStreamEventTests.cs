using System.Text;
using System.Text.Json;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Providers.Claude;

namespace VibeSwarm.Tests;

/// <summary>
/// The CLIs add stream event types between releases. A type the parsers don't know must leave
/// the run untouched: no message, no error, no lost session.
/// </summary>
public sealed class UnknownStreamEventTests
{
	[Fact]
	public void ClaudeKeepAliveLine_AddsNothingToTheRun()
	{
		// Claude Code 2.1.336 adds keep_alive lines to stream-json output.
		var provider = new ClaudeProvider(new Provider
		{
			Id = Guid.NewGuid(),
			Name = "Claude",
			Type = ProviderType.Claude,
			ConnectionMode = ProviderConnectionMode.CLI,
			ExecutablePath = "claude"
		});
		var result = new ExecutionResult { Messages = [] };
		var currentMessage = new StringBuilder();

		var evt = JsonSerializer.Deserialize<ClaudeStreamEvent>(
			"""{"type":"keep_alive"}""",
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
		Assert.NotNull(evt);
		provider.ProcessStreamEvent(evt, result, currentMessage, null, []);

		Assert.Empty(result.Messages);
		Assert.Equal(0, currentMessage.Length);
		Assert.Null(result.SessionId);
		Assert.False(result.IsSystemError);
		Assert.Null(result.ErrorMessage);
	}

	[Theory]
	// Copilot CLI 1.0.121 adds session.feedback_nudge to its session events.
	[InlineData("session.feedback_nudge")]
	// 1.0.125 adds these three (experimental). The first shares the assistant. prefix.
	[InlineData("assistant.service_tier_wait")]
	[InlineData("session.service_tier_changed")]
	[InlineData("next_action_prediction.changed")]
	// 1.0.129 adds escalation and Fusion feedback events, none with a text field.
	[InlineData("session.escalated")]
	[InlineData("session.escalation_reset")]
	[InlineData("session.fusion_feedback_requested")]
	public void CopilotNewSessionEvents_AddNothingToTheRun(string eventType)
	{
		var provider = new CopilotProvider(new Provider
		{
			Id = Guid.NewGuid(),
			Name = "Copilot",
			Type = ProviderType.Copilot,
			ConnectionMode = ProviderConnectionMode.CLI
		});
		var result = new ExecutionResult { Messages = [] };
		var currentMessage = new StringBuilder();

		var evt = CopilotProvider.ParseStreamEvent(
			$$"""{"type":"{{eventType}}","data":{},"ephemeral":true,"id":"f1","timestamp":"2026-12-12T10:00:00.000Z","parentId":null}""");
		Assert.NotNull(evt);
		provider.ProcessStreamEvent(evt, result, currentMessage, null, []);

		Assert.Empty(result.Messages);
		Assert.Equal(0, currentMessage.Length);
		Assert.False(result.IsSystemError);
		Assert.Null(result.ErrorMessage);
	}
}

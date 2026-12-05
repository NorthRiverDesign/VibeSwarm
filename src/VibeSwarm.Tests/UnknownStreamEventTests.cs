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

	[Fact]
	public void CopilotFeedbackNudgeEvent_AddsNothingToTheRun()
	{
		// Copilot CLI 1.0.121 adds session.feedback_nudge to its session events.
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
			"""{"type":"session.feedback_nudge","data":{},"ephemeral":true,"id":"f1","timestamp":"2026-12-04T10:00:00.000Z","parentId":null}""");
		Assert.NotNull(evt);
		provider.ProcessStreamEvent(evt, result, currentMessage, null, []);

		Assert.Empty(result.Messages);
		Assert.Equal(0, currentMessage.Length);
		Assert.False(result.IsSystemError);
		Assert.Null(result.ErrorMessage);
	}
}

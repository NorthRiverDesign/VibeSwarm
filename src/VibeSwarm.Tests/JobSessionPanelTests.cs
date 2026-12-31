using Bunit;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using VibeSwarm.Client.Components.Ideas;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Client.Models;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Inference;
using VibeSwarm.Shared.Models;

namespace VibeSwarm.Tests;

public sealed class JobSessionPanelTests
{
	[Fact]
	public async Task RenderedJobSessionPanel_UsesLiveTranscriptWhenPersistedMessagesAreSparse()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = "Final summary only",
						CreatedAt = DateTime.UtcNow.AddSeconds(-5)
					}
				},
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "Investigating the repository state",
						Timestamp = DateTime.UtcNow.AddSeconds(-10)
					},
					new()
					{
						Content = "[Tool] bash: git status --short",
						ContentCategory = "tool",
						Timestamp = DateTime.UtcNow.AddSeconds(-9)
					},
					new()
					{
						Content = "[Tool Result] bash: M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
						ContentCategory = "tool",
						Timestamp = DateTime.UtcNow.AddSeconds(-8)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("2 messages", html);
		Assert.Contains("Tool activity", html);
		Assert.Contains("git status --short", html);
		Assert.Contains("Output", html);
		Assert.Contains("<details class=\"chat-tool-call\">", html);
		Assert.DoesNotContain("<details open", html);
		Assert.DoesNotContain("Final summary only", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ShowsCliWaitStateAsInlineStatus()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.CurrentActivity)] = "Waiting for CLI response (12s)...",
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "[Assistant] First response chunk",
						Timestamp = DateTime.UtcNow.AddSeconds(-10)
					},
					new()
					{
						Content = "[System] Still waiting for response... (waited 12s).",
						Timestamp = DateTime.UtcNow.AddSeconds(-5)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("1 message", html);
		Assert.Contains("First response chunk", html);
		Assert.Contains("Waiting for CLI response (12s)...", html);
		Assert.DoesNotContain("[System] Still waiting for response", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_MergesLiveUserMessagesIntoActiveTranscript()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var providerTimestamp = DateTime.UtcNow.AddSeconds(-10);
		var userTimestamp = providerTimestamp.AddSeconds(5);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "[Assistant] Please confirm which failing test to rerun.",
						Timestamp = providerTimestamp
					}
				},
				[nameof(JobSessionPanel.LiveMessages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.User,
						Content = "Rerun the failing provider tests first.",
						CreatedAt = userTimestamp
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("2 messages", html);
		Assert.Contains("Please confirm which failing test to rerun.", html);
		Assert.Contains("Rerun the failing provider tests first.", html);
		Assert.Contains("chat-message-user", html);
		Assert.True(
			html.IndexOf("Please confirm which failing test to rerun.", StringComparison.Ordinal)
				< html.IndexOf("Rerun the failing provider tests first.", StringComparison.Ordinal));
	}

	[Fact]
	public async Task RenderedJobSessionPanel_HidesCommitSummaryBlocksFromDisplayedMessages()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = """
							## Plan
							1. Capture the planning summary.
							2. Prefer it for git delivery.

							<commit-summary>
							hidden planning git summary
							</commit-summary>
							""",
						CreatedAt = DateTime.UtcNow.AddSeconds(-5)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("Capture the planning summary", html);
		Assert.Contains("Prefer it for git delivery", html);
		Assert.DoesNotContain("hidden planning git summary", html);
		Assert.DoesNotContain("&lt;commit-summary&gt;", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ShowsPersistedUserMessagesAsUserEntries()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = "Initial implementation is complete.",
						CreatedAt = DateTime.UtcNow.AddSeconds(-10)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.User,
						Content = "Please also cover the remaining edge case.",
						CreatedAt = DateTime.UtcNow.AddSeconds(-5)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("2 messages", html);
		Assert.Contains("Initial implementation is complete.", html);
		Assert.Contains("Please also cover the remaining edge case.", html);
		Assert.Contains("chat-message-user", html);
		Assert.True(
			html.IndexOf("Initial implementation is complete.", StringComparison.Ordinal)
				< html.IndexOf("Please also cover the remaining edge case.", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("Claude Code", "alex", "Claude Code", "alex")]
	[InlineData(null, null, "Provider", "User")]
	[InlineData(" ", "", "Provider", "User")]
	public async Task RenderedJobSessionPanel_LabelsMessagesWithProviderAndUserNames(
		string? providerName, string? userName, string expectedProviderLabel, string expectedUserLabel)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.ProviderName)] = providerName,
				[nameof(JobSessionPanel.UserName)] = userName,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = "Initial implementation is complete.",
						CreatedAt = DateTime.UtcNow.AddSeconds(-10)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.User,
						Content = "Please also cover the remaining edge case.",
						CreatedAt = DateTime.UtcNow.AddSeconds(-5)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains($"bi-stars me-1\"></i>{expectedProviderLabel}</span>", html);
		Assert.Contains($"bi-person-circle me-1\"></i>{expectedUserLabel}</span>", html);
		if (expectedProviderLabel != "Provider")
		{
			Assert.DoesNotContain("</i>Provider</span>", html);
		}
		if (expectedUserLabel != "User")
		{
			Assert.DoesNotContain("</i>User</span>", html);
		}
	}

	[Fact]
	public async Task RenderedJobSessionPanel_KeepsEarlierRunAndFollowUpVisibleWhileFollowUpRuns()
	{
		var runStartedAt = DateTime.UtcNow.AddSeconds(-30);

		var html = await RenderPanelHtmlAsync(new Dictionary<string, object?>
		{
			[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
			[nameof(JobSessionPanel.IsJobActive)] = true,
			[nameof(JobSessionPanel.RunStartedAt)] = runStartedAt,
			[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Added the login form.",
					CreatedAt = runStartedAt.AddMinutes(-10)
				},
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.User,
					Content = "Also validate the email field.",
					CreatedAt = runStartedAt.AddMinutes(-1)
				}
			},
			[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
			{
				new()
				{
					Content = "[Assistant] Adding email validation now.",
					Timestamp = runStartedAt.AddSeconds(5)
				}
			}
		});

		var earlierRun = html.IndexOf("Added the login form.", StringComparison.Ordinal);
		var followUp = html.IndexOf("Also validate the email field.", StringComparison.Ordinal);
		var liveRun = html.IndexOf("Adding email validation now.", StringComparison.Ordinal);
		Assert.True(earlierRun >= 0 && followUp > earlierRun && liveRun > followUp, html);
		Assert.Contains("chat-message-user", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ShowsAFailedFollowUpRunAfterTheConversationItContinues()
	{
		var runStartedAt = DateTime.UtcNow.AddMinutes(-2);

		var html = await RenderPanelHtmlAsync(new Dictionary<string, object?>
		{
			[nameof(JobSessionPanel.Status)] = JobStatus.Failed,
			[nameof(JobSessionPanel.RunStartedAt)] = runStartedAt,
			[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Added the login form.",
					CreatedAt = runStartedAt.AddMinutes(-10)
				},
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.User,
					Content = "Also validate the email field.",
					CreatedAt = runStartedAt.AddSeconds(-30)
				}
			},
			[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
			{
				new()
				{
					Content = "[Assistant] Trying the shared validator.",
					Timestamp = runStartedAt.AddSeconds(10)
				},
				new()
				{
					Content = "[Tool] bash: npm test",
					ContentCategory = "tool",
					Timestamp = runStartedAt.AddSeconds(20)
				}
			}
		});

		var earlierRun = html.IndexOf("Added the login form.", StringComparison.Ordinal);
		var followUp = html.IndexOf("Also validate the email field.", StringComparison.Ordinal);
		var failedRun = html.IndexOf("Trying the shared validator.", StringComparison.Ordinal);
		Assert.True(earlierRun >= 0 && followUp > earlierRun && failedRun > followUp, html);
		Assert.Contains("npm test", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ShowsPersistedFollowUpRunInsteadOfItsConsoleReplay()
	{
		var runStartedAt = DateTime.UtcNow.AddMinutes(-2);

		var html = await RenderPanelHtmlAsync(new Dictionary<string, object?>
		{
			[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
			[nameof(JobSessionPanel.RunStartedAt)] = runStartedAt,
			[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Added the login form.",
					CreatedAt = runStartedAt.AddMinutes(-10)
				},
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.User,
					Content = "Also validate the email field.",
					CreatedAt = runStartedAt.AddSeconds(-30)
				},
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.ToolUse,
					Content = "bash",
					ToolName = "bash",
					ToolInput = "npm test",
					CreatedAt = runStartedAt.AddSeconds(10)
				},
				new()
				{
					Id = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Email validation is in place.",
					CreatedAt = runStartedAt.AddSeconds(20)
				}
			},
			[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
			{
				new()
				{
					Content = "[Assistant] Console replay of the follow-up run.",
					Timestamp = runStartedAt.AddSeconds(5)
				}
			}
		});

		Assert.Contains("Added the login form.", html);
		Assert.Contains("Also validate the email field.", html);
		Assert.Contains("Email validation is in place.", html);
		Assert.DoesNotContain("Console replay of the follow-up run.", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ExpandsCopilotSessionEventsInLiveTranscript()
	{
		var timestamp = DateTime.UtcNow;

		var html = await RenderPanelHtmlAsync(new Dictionary<string, object?>
		{
			[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
			[nameof(JobSessionPanel.IsJobActive)] = true,
			[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
			{
				new()
				{
					Content = """{"type":"user.message","data":{"content":"The composed prompt sent to the provider."},"id":"a2"}""",
					Timestamp = timestamp.AddSeconds(-5)
				},
				new()
				{
					Content = """{"type":"assistant.message_delta","data":{"messageId":"m1","deltaContent":"Running the "},"ephemeral":true,"id":"a3"}""",
					Timestamp = timestamp.AddSeconds(-4)
				},
				new()
				{
					Content = """{"type":"assistant.message","data":{"messageId":"m1","model":"gpt-5-mini","content":"Running the test suite first.","toolRequests":[]},"id":"a4"}""",
					Timestamp = timestamp.AddSeconds(-3)
				},
				new()
				{
					Content = """{"type":"tool.execution_start","data":{"toolCallId":"call_live_1","toolName":"bash","arguments":{"command":"dotnet test"}},"id":"a5"}""",
					Timestamp = timestamp.AddSeconds(-2)
				},
				new()
				{
					Content = """{"type":"tool.execution_complete","data":{"toolCallId":"call_live_1","success":false,"error":{"message":"exit code 1"}},"id":"a6"}""",
					Timestamp = timestamp.AddSeconds(-1)
				},
				new()
				{
					Content = """{"type":"session.error","data":{"errorType":"model","message":"Model not available"},"id":"a7"}""",
					Timestamp = timestamp
				},
				new()
				{
					Content = """{"type":"session.warning","data":{"warningType":"folder_not_trusted","message":"Skipped workspace MCP servers (.mcp.json)"},"ephemeral":true,"id":"a8"}""",
					Timestamp = timestamp
				},
				new()
				{
					Content = """{"type":"session.mcp_server_status_changed","data":{"serverName":"db","status":"failed","error":"exit code 1","configSource":"workspace"},"ephemeral":true,"id":"a9"}""",
					Timestamp = timestamp
				}
			}
		});

		Assert.Contains("Running the test suite first.", html);
		Assert.Contains("dotnet test", html);
		Assert.Contains("exit code 1", html);
		Assert.Contains("Model not available", html);
		Assert.Contains("Skipped workspace MCP servers (.mcp.json)", html);
		Assert.Contains("MCP server db failed to start: exit code 1", html);
		Assert.DoesNotContain("The composed prompt sent to the provider.", html);
		Assert.DoesNotContain("call_live_1", html);
		Assert.DoesNotContain("deltaContent", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ExpandsOpenCodeJsonEventsInLiveTranscript()
	{
		var timestamp = DateTime.UtcNow;

		var html = await RenderPanelHtmlAsync(new Dictionary<string, object?>
		{
			[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
			[nameof(JobSessionPanel.IsJobActive)] = true,
			[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
			{
				new()
				{
					Content = """{"type":"step_start","timestamp":1760000000000,"sessionID":"ses_live1","part":{"id":"prt_1","sessionID":"ses_live1","messageID":"msg_1","type":"step-start"}}""",
					Timestamp = timestamp.AddSeconds(-4)
				},
				new()
				{
					Content = """{"type":"text","timestamp":1760000001000,"sessionID":"ses_live1","part":{"id":"prt_2","sessionID":"ses_live1","messageID":"msg_1","type":"text","text":"Running the test suite first.","time":{"start":1,"end":2}}}""",
					Timestamp = timestamp.AddSeconds(-3)
				},
				new()
				{
					Content = """{"type":"tool_use","timestamp":1760000002000,"sessionID":"ses_live1","part":{"id":"prt_3","sessionID":"ses_live1","messageID":"msg_1","type":"tool","callID":"call_oc_1","tool":"bash","state":{"status":"error","input":{"command":"dotnet test"},"error":"exit code 1","time":{"start":1,"end":2}}}}""",
					Timestamp = timestamp.AddSeconds(-2)
				},
				new()
				{
					Content = """{"type":"step_finish","timestamp":1760000003000,"sessionID":"ses_live1","part":{"id":"prt_4","type":"step-finish","reason":"tool-calls","cost":0.01,"tokens":{"input":10,"output":5,"reasoning":0,"cache":{"read":0,"write":0}}}}""",
					Timestamp = timestamp.AddSeconds(-1)
				},
				new()
				{
					Content = """{"type":"error","timestamp":1760000004000,"sessionID":"ses_live1","error":{"name":"APIError","data":{"message":"Model not available"}}}""",
					Timestamp = timestamp
				}
			}
		});

		Assert.Contains("Running the test suite first.", html);
		Assert.Contains("dotnet test", html);
		Assert.Contains("exit code 1", html);
		Assert.Contains("Model not available", html);
		Assert.DoesNotContain("ses_live1", html);
		Assert.DoesNotContain("call_oc_1", html);
		Assert.DoesNotContain("step-finish", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_KeepsSystemMessagesSeparateAndStyled()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "[System] Process started (PID: 123). Waiting for CLI to initialize...",
						Timestamp = DateTime.UtcNow.AddSeconds(-12)
					},
					new()
					{
						Content = "[Connection] Connected to provider stream",
						Timestamp = DateTime.UtcNow.AddSeconds(-11)
					},
					new()
					{
						Content = "[Assistant] Gathering repository context",
						Timestamp = DateTime.UtcNow.AddSeconds(-10)
					},
					new()
					{
						Content = "[Retry] Transient error (attempt 1/3): provider timeout",
						Timestamp = DateTime.UtcNow.AddSeconds(-9)
					},
					new()
					{
						Content = "[Session] Complete",
						Timestamp = DateTime.UtcNow.AddSeconds(-8)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("5 messages", html);
		Assert.Contains("System", html);
		Assert.Contains("Provider", html);
		Assert.Contains("bg-subtle-primary", html);
		Assert.Contains("bg-subtle-success", html);
		Assert.Contains("bg-subtle-warning", html);
		Assert.Contains("Process started (PID: 123)", html);
		Assert.Contains("Connected to provider stream", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_DeduplicatesAdjacentProcessStartedMessages()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "[System] Process started (PID: 456). Waiting for CLI to initialize...",
						Timestamp = DateTime.UtcNow.AddSeconds(-12)
					},
					new()
					{
						Content = "[System] Process started (PID: 456). Waiting for CLI to initialize...",
						Timestamp = DateTime.UtcNow.AddSeconds(-11)
					},
					new()
					{
						Content = "[Assistant] Gathering repository context",
						Timestamp = DateTime.UtcNow.AddSeconds(-10)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("2 messages", html);
		Assert.Single(Regex.Matches(html, Regex.Escape("Process started (PID: 456). Waiting for CLI to initialize...")).Cast<Match>());
	}

	[Fact]
	public async Task RenderedJobSessionPanel_DeduplicatesMergedProcessStartedMessages()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var timestamp = DateTime.UtcNow;
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "[System] Process started (PID: 789). Waiting for CLI to initialize...",
						Timestamp = timestamp.AddSeconds(-12)
					}
				},
				[nameof(JobSessionPanel.LiveMessages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.System,
						Content = "[System] Process started (PID: 789). Waiting for CLI to initialize...",
						CreatedAt = timestamp.AddSeconds(-11)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = "Retrying after startup failure.",
						CreatedAt = timestamp.AddSeconds(-10)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Single(Regex.Matches(html, Regex.Escape("Process started (PID: 789). Waiting for CLI to initialize...")).Cast<Match>());
		Assert.Contains("Retrying after startup failure.", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_DeduplicatesDifferentPidProcessStartedMessages()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "[System] Process started (PID: 100). Waiting for CLI to initialize...",
						Timestamp = DateTime.UtcNow.AddSeconds(-12)
					},
					new()
					{
						Content = "[Assistant] Gathering repository context",
						Timestamp = DateTime.UtcNow.AddSeconds(-11)
					},
					new()
					{
						Content = "[System] Process started (PID: 200). Waiting for CLI to initialize...",
						Timestamp = DateTime.UtcNow.AddSeconds(-10)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Single(Regex.Matches(html, "Process started \\(PID: \\d+\\)").Cast<Match>());
	}

	[Fact]
	public async Task RenderedJobSessionPanel_AllowsSecondProcessStartedAfterRetry()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content = "[System] Process started (PID: 100). Waiting for CLI to initialize...",
						Timestamp = DateTime.UtcNow.AddSeconds(-12)
					},
					new()
					{
						Content = "[Retry] Restarting after failure",
						Timestamp = DateTime.UtcNow.AddSeconds(-11)
					},
					new()
					{
						Content = "[System] Process started (PID: 200). Waiting for CLI to initialize...",
						Timestamp = DateTime.UtcNow.AddSeconds(-10)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Equal(2, Regex.Matches(html, "Process started \\(PID: \\d+\\)").Count);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_NormalizesPersistedClaudeMessagesAsProviderEntries()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.System,
						Content = "Installing dependencies with npm",
						CreatedAt = DateTime.UtcNow.AddSeconds(-5)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.System,
						Content = "[System] Process started (PID: 123). Waiting for CLI to initialize...",
						CreatedAt = DateTime.UtcNow.AddSeconds(-4)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("Installing dependencies with npm", html);
		Assert.Contains("Process started (PID: 123)", html);
		Assert.Contains("Provider", html);
		Assert.Contains("System", html);
		Assert.Contains("chat-message-assistant", html);
		Assert.Contains("chat-message-system", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ReplacesGeneratedToolResultIdsWithToolNames()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "bash",
						ToolName = "bash",
						ToolInput = "git status --short",
						CreatedAt = DateTime.UtcNow.AddSeconds(-2)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
						ToolName = "toolu_01A2B3C4",
						ToolOutput = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
						CreatedAt = DateTime.UtcNow.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("1 message", html);
		Assert.Contains("bash", html);
		Assert.Contains("Tool activity", html);
		Assert.Contains("git status --short", html);
		Assert.Contains("M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor", html);
		Assert.DoesNotContain("toolu_01A2B3C4", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_PairsInterleavedToolMessagesWithEarliestCompatibleUse()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "pending",
						ToolInput = "placeholder command",
						CreatedAt = DateTime.UtcNow.AddSeconds(-4)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "bash",
						ToolName = "bash",
						ToolInput = "git diff --stat",
						CreatedAt = DateTime.UtcNow.AddSeconds(-3)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "first output",
						ToolName = "bash",
						ToolOutput = "first output",
						CreatedAt = DateTime.UtcNow.AddSeconds(-2)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "second output",
						ToolOutput = "second output",
						CreatedAt = DateTime.UtcNow.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("2 messages", html);
		Assert.Contains("placeholder command", html);
		Assert.Contains("git diff --stat", html);
		Assert.Contains("first output", html);
		Assert.Contains("second output", html);
		Assert.True(
			html.IndexOf("placeholder command", StringComparison.Ordinal)
				< html.IndexOf("first output", StringComparison.Ordinal));
		Assert.True(
			html.IndexOf("first output", StringComparison.Ordinal)
				< html.IndexOf("git diff --stat", StringComparison.Ordinal));
		Assert.True(
			html.IndexOf("git diff --stat", StringComparison.Ordinal)
				< html.IndexOf("second output", StringComparison.Ordinal));
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ExpandsStructuredLiveJsonToolMessages()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var timestamp = DateTime.UtcNow;
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content =
							"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"Reviewing the repository state"},{"type":"tool_use","id":"toolu_live_123","name":"bash","input":{"command":"git status --short","description":"Check status"}},{"type":"thinking","thinking":"Checking the modified files before applying a patch."}]}}""",
						Timestamp = timestamp.AddSeconds(-2)
					},
					new()
					{
						Content =
							"""{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_live_123","content":"M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor"}]}}""",
						Timestamp = timestamp.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("3 messages", html);
		Assert.Contains("Reviewing the repository state", html);
		Assert.Contains("Checking the modified files before applying a patch.", html);
		Assert.Contains("Tool activity", html);
		Assert.Contains("git status --short", html);
		// The shell call reads by its description, with the command shown on its own, not as JSON.
		Assert.Contains("Check status", html);
		Assert.DoesNotContain("&quot;command&quot;", html);
		Assert.DoesNotContain("toolu_live_123", html);
	}

	[Theory]
	[InlineData("""[{"type":"image","source":{"type":"base64","data":"iVBORw0KGgoAAAANSUhEUgAAAAE=","media_type":"image/png"}}]""", null)]
	[InlineData("""[{"type":"text","text":"Took the screenshot of viewport"},{"type":"image","source":{"type":"base64","data":"iVBORw0KGgoAAAANSUhEUgAAAAE=","media_type":"image/png"}}]""", "Took the screenshot of viewport")]
	public async Task RenderedJobSessionPanel_ShowsAnImageToolResultAsThePicture(string resultContent, string? expectedText)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var timestamp = DateTime.UtcNow;
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Processing,
				[nameof(JobSessionPanel.IsJobActive)] = true,
				[nameof(JobSessionPanel.LiveOutputLines)] = new List<OutputLine>
				{
					new()
					{
						Content =
							"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_shot","name":"Read","input":{"file_path":"/tmp/desktop.png"}}]}}""",
						Timestamp = timestamp.AddSeconds(-2)
					},
					new()
					{
						Content =
							$$$"""{"type":"user","message":{"role":"user","content":[{"tool_use_id":"toolu_shot","type":"tool_result","content":{{{resultContent}}}}]}}""",
						Timestamp = timestamp.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("Tool activity", html);
		Assert.Contains("src=\"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAE=\"", html);
		// The base64 appears once, as the image source, never as text or JSON.
		Assert.Single(Regex.Matches(html, "iVBORw0KGgo"));
		Assert.DoesNotContain("&quot;source&quot;", html);
		if (expectedText is not null)
		{
			Assert.Contains(expectedText, html);
			Assert.DoesNotContain("&quot;text&quot;", html);
		}
	}

	[Fact]
	public async Task RenderedJobSessionPanel_GroupsThreeConsecutiveToolActivitiesIntoCollapsibleSection()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var timestamp = DateTime.UtcNow;
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "bash",
						ToolName = "bash",
						ToolInput = "git status --short",
						CreatedAt = timestamp.AddSeconds(-6)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
						ToolName = "bash",
						ToolOutput = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
						CreatedAt = timestamp.AddSeconds(-5)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "rg",
						ToolName = "rg",
						ToolInput = "rg ToolUse src",
						CreatedAt = timestamp.AddSeconds(-4)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "src/VibeSwarm.Shared/Data/JobMessage.cs",
						ToolName = "rg",
						ToolOutput = "src/VibeSwarm.Shared/Data/JobMessage.cs",
						CreatedAt = timestamp.AddSeconds(-3)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "dotnet",
						ToolName = "dotnet",
						ToolInput = "dotnet test --filter JobSessionPanel",
						CreatedAt = timestamp.AddSeconds(-2)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "Passed!",
						ToolName = "dotnet",
						ToolOutput = "Passed!",
						CreatedAt = timestamp.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("3 messages", html);
		Assert.Contains("3 tool calls: bash, rg, dotnet", html);
		Assert.Contains("data-tool-group=\"true\"", html);
		Assert.Contains("git status --short", html);
		Assert.Contains("rg ToolUse src", html);
		Assert.Contains("dotnet test --filter JobSessionPanel", html);
		Assert.DoesNotContain("<details open", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_DoesNotGroupTwoConsecutiveToolActivities()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var timestamp = DateTime.UtcNow;
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "bash",
						ToolName = "bash",
						ToolInput = "git diff --stat",
						CreatedAt = timestamp.AddSeconds(-4)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "2 files changed",
						ToolName = "bash",
						ToolOutput = "2 files changed",
						CreatedAt = timestamp.AddSeconds(-3)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "rg",
						ToolName = "rg",
						ToolInput = "rg JobSessionPanel src",
						CreatedAt = timestamp.AddSeconds(-2)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "src/VibeSwarm.Tests/JobSessionPanelTests.cs",
						ToolName = "rg",
						ToolOutput = "src/VibeSwarm.Tests/JobSessionPanelTests.cs",
						CreatedAt = timestamp.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("2 messages", html);
		Assert.DoesNotContain("data-tool-group=\"true\"", html);
		Assert.DoesNotContain("2 tool calls:", html);
		Assert.Equal(2, Regex.Matches(html, "<details class=\"chat-tool-call\">").Count);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_DoesNotGroupToolActivitiesSeparatedByAssistantMessage()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var timestamp = DateTime.UtcNow;
		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "bash",
						ToolName = "bash",
						ToolInput = "git status --short",
						CreatedAt = timestamp.AddSeconds(-7)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
						ToolName = "bash",
						ToolOutput = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
						CreatedAt = timestamp.AddSeconds(-6)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = "I need two more checks before making the change.",
						CreatedAt = timestamp.AddSeconds(-5)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "rg",
						ToolName = "rg",
						ToolInput = "rg ToolUse src",
						CreatedAt = timestamp.AddSeconds(-4)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "src/VibeSwarm.Shared/Data/JobMessage.cs",
						ToolName = "rg",
						ToolOutput = "src/VibeSwarm.Shared/Data/JobMessage.cs",
						CreatedAt = timestamp.AddSeconds(-3)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolUse,
						Content = "dotnet",
						ToolName = "dotnet",
						ToolInput = "dotnet test --filter JobSessionPanel",
						CreatedAt = timestamp.AddSeconds(-2)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.ToolResult,
						Content = "Passed!",
						ToolName = "dotnet",
						ToolOutput = "Passed!",
						CreatedAt = timestamp.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("4 messages", html);
		Assert.Contains("I need two more checks before making the change.", html);
		Assert.DoesNotContain("data-tool-group=\"true\"", html);
		Assert.DoesNotContain("3 tool calls:", html);
	}

	[Fact]
	public async Task RenderedJobSessionPanel_ShowsTranscriptWindowNoticeWhenMessagesAreCapped()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(JobSessionPanel.Status)] = JobStatus.Completed,
				[nameof(JobSessionPanel.TotalMessageCount)] = 500,
				[nameof(JobSessionPanel.Messages)] = new List<JobMessage>
				{
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = "Recent message one",
						CreatedAt = DateTime.UtcNow.AddSeconds(-2)
					},
					new()
					{
						Id = Guid.NewGuid(),
						JobId = Guid.NewGuid(),
						Role = MessageRole.Assistant,
						Content = "Recent message two",
						CreatedAt = DateTime.UtcNow.AddSeconds(-1)
					}
				}
			});

			var output = await renderer.RenderComponentAsync<JobSessionPanel>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("Showing latest 2 of 500 messages", html);
	}

	[Fact]
	public void JobSessionPanel_Bunit_TogglesCombinedToolActivityFilter()
	{
		using var context = new BunitContext();

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Repository review complete.",
					CreatedAt = DateTime.UtcNow.AddSeconds(-3)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolUse,
					Content = "bash",
					ToolName = "bash",
					ToolInput = "git diff --stat",
					CreatedAt = DateTime.UtcNow.AddSeconds(-2)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolResult,
					Content = "3 files changed",
					ToolName = "bash",
					ToolOutput = "3 files changed",
					CreatedAt = DateTime.UtcNow.AddSeconds(-1)
				}
			}));

		Assert.Contains("2 messages", cut.Markup);
		Assert.Contains("Tool activity", cut.Markup);

		cut.FindAll("button")
			.Single(button => button.TextContent.Contains("Tool activity", StringComparison.Ordinal))
			.Click();

		Assert.Contains("1 message", cut.Markup);
		Assert.DoesNotContain("git diff --stat", cut.Markup);
		Assert.DoesNotContain("3 files changed", cut.Markup);
		Assert.Contains("Repository review complete.", cut.Markup);
	}

	[Fact]
	public void JobSessionPanel_Bunit_TogglesGroupedToolActivityFilter()
	{
		using var context = new BunitContext();

		var timestamp = DateTime.UtcNow;
		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Repository review complete.",
					CreatedAt = timestamp.AddSeconds(-7)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolUse,
					Content = "bash",
					ToolName = "bash",
					ToolInput = "git status --short",
					CreatedAt = timestamp.AddSeconds(-6)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolResult,
					Content = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
					ToolName = "bash",
					ToolOutput = "M src/VibeSwarm.Client/Components/Jobs/JobSessionPanel.razor",
					CreatedAt = timestamp.AddSeconds(-5)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolUse,
					Content = "rg",
					ToolName = "rg",
					ToolInput = "rg ToolUse src",
					CreatedAt = timestamp.AddSeconds(-4)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolResult,
					Content = "src/VibeSwarm.Shared/Data/JobMessage.cs",
					ToolName = "rg",
					ToolOutput = "src/VibeSwarm.Shared/Data/JobMessage.cs",
					CreatedAt = timestamp.AddSeconds(-3)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolUse,
					Content = "dotnet",
					ToolName = "dotnet",
					ToolInput = "dotnet test --filter JobSessionPanel",
					CreatedAt = timestamp.AddSeconds(-2)
				},
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.ToolResult,
					Content = "Passed!",
					ToolName = "dotnet",
					ToolOutput = "Passed!",
					CreatedAt = timestamp.AddSeconds(-1)
				}
			}));

		Assert.Contains("4 messages", cut.Markup);
		Assert.Contains("3 tool calls: bash, rg, dotnet", cut.Markup);
		Assert.Contains("data-tool-group=\"true\"", cut.Markup);

		cut.FindAll("button")
			.Single(button => button.TextContent.Contains("Tool activity", StringComparison.Ordinal))
			.Click();

		Assert.Contains("1 message", cut.Markup);
		Assert.DoesNotContain("3 tool calls: bash, rg, dotnet", cut.Markup);
		Assert.DoesNotContain("git status --short", cut.Markup);
		Assert.DoesNotContain("rg ToolUse src", cut.Markup);
		Assert.DoesNotContain("dotnet test --filter JobSessionPanel", cut.Markup);
		Assert.Contains("Repository review complete.", cut.Markup);
	}

	[Fact]
	public void JobSessionPanel_Bunit_SwitchesTabsAndCopiesCommand()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupVoid("copyToClipboard", "dotnet test");

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Completed successfully.",
					CreatedAt = DateTime.UtcNow
				}
			})
			.Add(panel => panel.ConsoleOutput, "Build verified")
			.Add(panel => panel.CommandUsed, "dotnet test")
			.Add(panel => panel.SessionId, "session-123"));

		cut.FindAll(".menu .menu-item")
			.Single(button => button.TextContent.Contains("Console", StringComparison.Ordinal))
			.Click();

		Assert.Contains("Build verified", cut.Markup);

		cut.FindAll(".menu .menu-item")
			.Single(button => button.TextContent.Contains("Command", StringComparison.Ordinal))
			.Click();

		cut.Find("button[title='Copy command to clipboard']").Click();

		var invocation = Assert.Single(context.JSInterop.Invocations);
		Assert.Equal("copyToClipboard", invocation.Identifier);
		Assert.Equal("dotnet test", invocation.Arguments[0]?.ToString());
		Assert.Contains("session-123", cut.Markup);
	}

	[Fact]
	public void JobSessionPanel_Bunit_RendersStepAccordionsForPlanningAndExecutionCommands()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupVoid("copyToClipboard", "copilot --plan");
		context.JSInterop.SetupVoid("copyToClipboard", "copilot --run");

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Completed successfully.",
					CreatedAt = DateTime.UtcNow
				}
			})
			.Add(panel => panel.PlanningCommandUsed, "copilot --plan")
			.Add(panel => panel.ExecutionCommandUsed, "copilot --run"));

		cut.FindAll(".menu .menu-item")
			.Single(button => button.TextContent.Contains("Command", StringComparison.Ordinal))
			.Click();

		Assert.Contains("accordion", cut.Markup);
		Assert.Contains("Planning", cut.Markup);
		Assert.Contains("Execution", cut.Markup);
		Assert.Contains("copilot --plan", cut.Markup);
		Assert.Contains("copilot --run", cut.Markup);
	}

	[Fact]
	public void JobSessionPanel_Bunit_UsesExecutionFallbackWhenStepCommandsAreUnavailable()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupVoid("copyToClipboard", "dotnet test");

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Completed successfully.",
					CreatedAt = DateTime.UtcNow
				}
			})
			.Add(panel => panel.CommandUsed, "dotnet test"));

		cut.FindAll(".menu .menu-item")
			.Single(button => button.TextContent.Contains("Command", StringComparison.Ordinal))
			.Click();

		Assert.DoesNotContain("accordion-item", cut.Markup);
		Assert.Contains("dotnet test", cut.Markup);

		cut.Find("button[title='Copy command to clipboard']").Click();

		var invocation = Assert.Single(context.JSInterop.Invocations);
		Assert.Equal("dotnet test", invocation.Arguments[0]?.ToString());
	}

	[Fact]
	public void JobSessionPanel_Bunit_CallsClearLiveOutputCallback()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupVoid("vibeSwarmLiveOutput.sync", _ => true);
		var cleared = false;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.LiveOutputLines, new List<OutputLine>
			{
				new()
				{
					Content = "[Assistant] Reviewing repository changes",
					Timestamp = DateTime.UtcNow
				}
			})
			.Add(panel => panel.OnClearLiveOutput, async () =>
			{
				cleared = true;
				await Task.CompletedTask;
			}));

		cut.FindAll("button")
			.Single(button => button.TextContent.Contains("Clear", StringComparison.Ordinal))
			.Click();

		Assert.True(cleared);
	}

	[Fact]
	public void JobSessionPanel_Bunit_KeepsOnlyActivityAndMessagesInTheTabRow()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.ShowActivityView, true)
			.Add(panel => panel.CommandUsed, "claude -p")
			.Add(panel => panel.LiveOutputLines, new List<OutputLine>
			{
				new()
				{
					Content = "[Assistant] Reviewing repository changes",
					Timestamp = DateTime.UtcNow
				}
			}));

		// A phone's row holds the two ways to follow the job; the rest sits behind one ⋯ menu.
		Assert.Equal(["Activity", "Messages"], cut.FindAll("button[role='tab']").Select(tab => tab.TextContent.Trim()));
		Assert.Equal(["Command", "Clear live output"],
			cut.FindAll(".job-session-tabs .menu .menu-item").Select(item => item.TextContent.Trim()));
	}

	[Fact]
	public void JobSessionPanel_Bunit_UnderlinesTheMoreMenuWhileItsViewIsShown()
	{
		using var context = new BunitContext();

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.ConsoleOutput, "Build verified")
			.Add(panel => panel.CommandUsed, "dotnet test"));

		Assert.Equal(["Console output", "Command"],
			cut.FindAll(".job-session-tabs .menu .menu-item").Select(item => item.TextContent.Trim()));
		Assert.DoesNotContain("active", cut.Find(".job-session-tabs [data-bs-toggle='menu']").ClassList);

		cut.FindAll(".menu .menu-item")
			.Single(item => item.TextContent.Contains("Console", StringComparison.Ordinal))
			.Click();

		Assert.Contains("Build verified", cut.Markup);
		Assert.Contains("active", cut.Find(".job-session-tabs [data-bs-toggle='menu']").ClassList);
		Assert.Equal("true", cut.FindAll(".menu .menu-item")
			.Single(item => item.TextContent.Contains("Console", StringComparison.Ordinal))
			.GetAttribute("aria-current"));
		Assert.DoesNotContain(cut.FindAll("button[role='tab']"), tab => tab.ClassList.Contains("active"));

		cut.FindAll("button[role='tab']")
			.Single(tab => tab.TextContent.Contains("Messages", StringComparison.Ordinal))
			.Click();

		Assert.DoesNotContain("active", cut.Find(".job-session-tabs [data-bs-toggle='menu']").ClassList);
		Assert.Null(cut.FindAll(".menu .menu-item")
			.Single(item => item.TextContent.Contains("Console", StringComparison.Ordinal))
			.GetAttribute("aria-current"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_LeavesOutTheMoreMenuWhenNothingGoesInIt()
	{
		using var context = new BunitContext();

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed));

		Assert.Empty(cut.FindAll(".job-session-tabs [data-bs-toggle='menu']"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_RendersGoalPromptBubbleWithDropdownActions()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupModule(VibeSwarm.Client.Components.Common.Primitives.ModalDialog.InteropModulePath).Mode = JSRuntimeMode.Loose;
		var copied = false;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.GoalPrompt, "Implement the feature exactly as described.")
			.Add(panel => panel.GoalPromptIdeaText, "Ship the requested feature.")
			.Add(panel => panel.GoalPromptTimestamp, DateTime.UtcNow)
			.Add(panel => panel.OnCopyGoalPrompt, async () =>
			{
				copied = true;
				await Task.CompletedTask;
			}));

		Assert.Contains("Messages", cut.Markup);
		Assert.Contains("1 message", cut.Markup);
		Assert.Contains("Ship the requested feature.", cut.Markup);
		Assert.Contains("Goal", cut.Markup);
		Assert.DoesNotContain("overflow-hidden", cut.Find(".card-body").ClassName);
		Assert.Equal("menu", cut.Find("button[title='Goal prompt actions']").GetAttribute("data-bs-toggle"));

		cut.Find("button[title='Copy prompt']").Click();

		Assert.True(copied);

		cut.Find("button[title='View full prompt']").Click();

		Assert.Contains("Full goal prompt", cut.Markup);
		Assert.Contains("Implement the feature exactly as described.", cut.Markup);
	}

	[Fact]
	public void JobSessionPanel_Bunit_RendersAttachedFilesSection()
	{
		using var context = new BunitContext();

		var attachmentId = Guid.NewGuid();
		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.GoalPrompt, "Implement the feature exactly as described.")
			.Add(panel => panel.AttachedIdeaFiles, new List<IdeaAttachment>
			{
				new()
				{
					Id = attachmentId,
					FileName = "screenshot.png",
					ContentType = "image/png",
					RelativePath = Path.Combine(".vibeswarm", "idea-attachments", "screenshot.png"),
					SizeBytes = 4096
				}
			}));

		Assert.Contains("Attached files", cut.Markup);
		Assert.Contains("screenshot.png", cut.Markup);
		Assert.Contains($"/api/ideas/attachments/{attachmentId}", cut.Markup);
		Assert.Contains("4 KB", cut.Markup);
	}

	[Fact]
	public void JobSessionPanel_Bunit_AllowsEditingGoalPromptFromBubbleMenu()
	{
		using var context = new BunitContext();
		string? savedPrompt = null;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Failed)
			.Add(panel => panel.GoalPrompt, "Original prompt")
			.Add(panel => panel.OnGoalPromptChanged, async value =>
			{
				savedPrompt = value;
				await Task.CompletedTask;
			}));

		cut.Find("button[title='Edit prompt']").Click();

		var textarea = cut.Find("textarea");
		textarea.Change("Updated prompt");
		cut.Find("button[title='Save changes']").Click();

		Assert.Equal("Updated prompt", savedPrompt);
	}

	[Fact]
	public void JobSessionPanel_Bunit_AutoScrollsActiveSessionWhenLiveOutputChanges()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupVoid("vibeSwarmLiveOutput.sync", _ => true);

		var firstTimestamp = DateTime.UtcNow;
		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.LiveOutputLines, new List<OutputLine>
			{
				new()
				{
					Content = "[Assistant] Reviewing repository changes",
					Timestamp = firstTimestamp
				}
			}));

		Assert.Single(context.JSInterop.Invocations, invocation => invocation.Identifier == "vibeSwarmLiveOutput.sync");

		context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.LiveOutputLines, new List<OutputLine>
			{
				new()
				{
					Content = "[Assistant] Reviewing repository changes",
					Timestamp = firstTimestamp
				},
				new()
				{
					Content = "[Assistant] Applying the fix",
					Timestamp = firstTimestamp.AddSeconds(1)
				}
			}));

		Assert.Equal(2, context.JSInterop.Invocations.Count(invocation => invocation.Identifier == "vibeSwarmLiveOutput.sync"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_DoesNotAutoScrollInactiveOrHiddenSessionView()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupVoid("copyToClipboard", "dotnet test");
		context.JSInterop.SetupVoid("vibeSwarmLiveOutput.sync", _ => true);

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Completed successfully.",
					CreatedAt = DateTime.UtcNow
				}
			})
			.Add(panel => panel.ConsoleOutput, "Build verified")
			.Add(panel => panel.CommandUsed, "dotnet test"));

		Assert.DoesNotContain(context.JSInterop.Invocations, invocation => invocation.Identifier == "vibeSwarmLiveOutput.sync");

		cut.FindAll(".menu .menu-item")
			.Single(button => button.TextContent.Contains("Command", StringComparison.Ordinal))
			.Click();

		Assert.DoesNotContain(context.JSInterop.Invocations, invocation => invocation.Identifier == "vibeSwarmLiveOutput.sync");
	}

	[Fact]
	public void JobSessionPanel_Bunit_SendsFollowUpAndClearsDraft()
	{
		using var context = new BunitContext();
		string? followUpPrompt = null;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = Guid.NewGuid(),
					JobId = Guid.NewGuid(),
					Role = MessageRole.Assistant,
					Content = "Ready for the next instruction.",
					CreatedAt = DateTime.UtcNow
				}
			})
			.Add(panel => panel.OnSendFollowUp, request =>
			{
				followUpPrompt = request.FollowUpPrompt;
				return Task.FromResult(true);
			}));

		var sendButton = cut.Find("button[title='Send follow-up']");
		Assert.True(sendButton.HasAttribute("disabled"));

		cut.Find("textarea").Input("Please add one more assertion.");

		sendButton = cut.Find("button[title='Send follow-up']");
		Assert.False(sendButton.HasAttribute("disabled"));

		sendButton.Click();

		Assert.Equal("Please add one more assertion.", followUpPrompt);
		Assert.True(cut.Find("button[title='Send follow-up']").HasAttribute("disabled"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_SendsAttachedFilesWithTheFollowUp()
	{
		using var context = new BunitContext();
		ContinueJobRequest? sent = null;
		var screenshot = new byte[] { 0x89, 0x50, 0x4E, 0x47 };

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, request =>
			{
				sent = request;
				return Task.FromResult(true);
			}));

		Assert.Single(cut.FindAll("label[title='Attach files or images']"));
		cut.FindComponent<InputFile>().UploadFiles(
			InputFileContent.CreateFromBinary(screenshot, "screenshot.png", contentType: "image/png"),
			InputFileContent.CreateFromText("padding: 4px", "notes.txt", contentType: "text/plain"));

		cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button[aria-label^='Remove ']").Count));
		Assert.StartsWith("data:image/png;base64,", cut.Find("img.attachment-thumb-sm").GetAttribute("src"));

		cut.Find("textarea").Input("The button is misaligned.");
		cut.Find("button[title='Send follow-up']").Click();

		Assert.NotNull(sent);
		Assert.Equal("The button is misaligned.", sent!.FollowUpPrompt);
		Assert.Equal(["screenshot.png", "notes.txt"], sent.Attachments.Select(a => a.FileName));
		Assert.Equal(screenshot, sent.Attachments[0].Content);
		Assert.Equal("image/png", sent.Attachments[0].ContentType);
		Assert.Empty(cut.FindAll("button[aria-label^='Remove ']"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_KeepsTheFollowUpAndItsFilesWhenItIsNotQueued()
	{
		using var context = new BunitContext();
		var attempts = 0;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Failed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, _ =>
			{
				attempts++;
				return Task.FromResult(false);
			}));

		cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("trace", "trace.log", contentType: "text/plain"));
		cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button[aria-label='Remove trace.log']")));
		cut.Find("textarea").Input("Try again with this trace.");
		cut.Find("button[title='Send follow-up']").Click();

		Assert.Equal(1, attempts);
		Assert.Equal("Try again with this trace.", cut.Find("textarea").GetAttribute("value"));
		Assert.Single(cut.FindAll("button[aria-label='Remove trace.log']"));

		cut.Find("button[aria-label='Remove trace.log']").Click();
		Assert.Empty(cut.FindAll("button[aria-label^='Remove ']"));
	}

	[Fact]
	public async Task JobSessionPanel_Bunit_AttachesAnImagePastedIntoTheFollowUpBox()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		ContinueJobRequest? sent = null;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, request =>
			{
				sent = request;
				return Task.FromResult(true);
			}));

		Assert.Single(context.JSInterop.Invocations, invocation => invocation.Identifier == "vibeSwarmIdeas.registerPasteTarget");

		await cut.InvokeAsync(() => cut.Instance.HandleClipboardImagePasted(new IdeasPanel.ClipboardAttachmentDto
		{
			FileName = "pasted-image.png",
			ContentType = "image/png",
			Base64Content = Convert.ToBase64String([1, 2, 3])
		}));

		cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button[aria-label='Remove pasted-image.png']")));
		Assert.Equal("data:image/png;base64,AQID", cut.Find("img.attachment-thumb-sm").GetAttribute("src"));

		cut.Find("textarea").Input("Here is the error.");
		cut.Find("button[title='Send follow-up']").Click();

		var attachment = Assert.Single(sent!.Attachments);
		Assert.Equal(new byte[] { 1, 2, 3 }, attachment.Content);
	}

	[Fact]
	public void JobSessionPanel_Bunit_OffersNoAttachmentsWhileTheAgentWorks()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, _ => Task.FromResult(true))
			.Add(panel => panel.SendMessageToAgent, _ => Task.FromResult(true)));

		Assert.Empty(cut.FindAll("label[title='Attach files or images']"));
		Assert.DoesNotContain(context.JSInterop.Invocations, invocation => invocation.Identifier == "vibeSwarmIdeas.registerPasteTarget");
	}

	[Fact]
	public void JobSessionPanel_Bunit_ShowsAFollowUpsFilesUnderItsMessage()
	{
		using var context = new BunitContext();
		var messageId = Guid.NewGuid();
		var imageId = Guid.NewGuid();
		var logId = Guid.NewGuid();

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				new()
				{
					Id = messageId,
					JobId = Guid.NewGuid(),
					Role = MessageRole.User,
					Content = "Fix what the screenshot shows.",
					CreatedAt = DateTime.UtcNow,
					Attachments =
					[
						new JobMessageAttachment { Id = imageId, JobMessageId = messageId, FileName = "shot.png", ContentType = "image/png", RelativePath = "x/shot.png", SizeBytes = 2048 },
						new JobMessageAttachment { Id = logId, JobMessageId = messageId, FileName = "build.log", ContentType = "text/plain", RelativePath = "x/build.log", SizeBytes = 12 }
					]
				}
			}));

		var links = cut.FindAll("a[href^='/api/jobs/attachments/']");
		Assert.Equal(2, links.Count);
		Assert.Contains(links, link => link.GetAttribute("href") == $"/api/jobs/attachments/{imageId}" && link.QuerySelector("img") != null);
		Assert.Contains(links, link => link.GetAttribute("href") == $"/api/jobs/attachments/{logId}" && link.TextContent.Contains("build.log"));
		Assert.Contains("2 KB", cut.Markup);
	}

	[Theory]
	[InlineData(1)]
	[InlineData(3)]
	public void JobSessionPanel_Bunit_ShowsAFinishedJobsScreenshotsOutsideTheCollapsedCalls(int toolCalls)
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var startedAt = DateTime.UtcNow.AddMinutes(-5);
		var imageIds = new List<Guid>();
		var messages = new List<JobMessage>();
		for (var call = 0; call < toolCalls; call++)
		{
			var imageId = Guid.NewGuid();
			imageIds.Add(imageId);
			messages.Add(new JobMessage
			{
				Id = Guid.NewGuid(),
				Role = MessageRole.ToolUse,
				Content = "Read",
				ToolName = "Read",
				ToolInput = $$"""{"file_path":"/tmp/shots/page-{{call}}.png"}""",
				CreatedAt = startedAt.AddSeconds(call * 2)
			});
			messages.Add(new JobMessage
			{
				Id = Guid.NewGuid(),
				Role = MessageRole.ToolResult,
				Content = string.Empty,
				ToolName = "Read",
				ToolOutput = string.Empty,
				CreatedAt = startedAt.AddSeconds(call * 2 + 1),
				Attachments = [new JobMessageAttachment { Id = imageId, FileName = "screenshot.png", ContentType = "image/png", RelativePath = "x/screenshot.png", SizeBytes = 2048 }]
			});
		}

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, messages));

		Assert.Equal(
			imageIds.Select(id => $"/api/jobs/attachments/{id}"),
			cut.FindAll("img").Select(image => image.GetAttribute("src")));
		// In view without opening anything.
		Assert.Empty(cut.FindAll("details img"));

		cut.Find("button[aria-label='View page-0.png']").Click();

		var opened = cut.Find("dialog img");
		Assert.Equal($"/api/jobs/attachments/{imageIds[0]}", opened.GetAttribute("src"));
		Assert.Contains("max-w-100", opened.ClassList);
		cut.Find("dialog button[aria-label='Actual size']").Click();
		Assert.DoesNotContain("max-w-100", cut.Find("dialog img").ClassList);
		Assert.Equal(toolCalls > 1 ? 1 : 0, cut.FindAll("dialog button[title='Next image']").Count);
	}

	[Fact]
	public void JobSessionPanel_Bunit_StepsThroughAllTheTranscriptsImagesInTheDialog()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var startedAt = DateTime.UtcNow.AddMinutes(-5);
		// A group of calls, what the agent said, a call on its own, then a picture the user attached,
		// which is a link of its own and not one of the agent's screenshots.
		var messages = new List<JobMessage>
		{
			ImageMessage(MessageRole.ToolResult, 0),
			ImageMessage(MessageRole.ToolResult, 1),
			ImageMessage(MessageRole.ToolResult, 2),
			new() { Id = Guid.NewGuid(), Role = MessageRole.Assistant, Content = "Now the phone.", CreatedAt = startedAt.AddSeconds(3) },
			ImageMessage(MessageRole.ToolResult, 4),
			ImageMessage(MessageRole.User, 5)
		};

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, messages));

		cut.Find("button[aria-label='View page-2.png']").Click();
		AssertShows(2, "3 of 4");

		// On from the group to the call after it, back at its own fit and scrolled to its top.
		cut.Find("dialog button[aria-label='Actual size']").Click();
		cut.Find("dialog button[title='Next image']").Click();
		AssertShows(4, "4 of 4");
		Assert.Contains("max-w-100", cut.Find("dialog img").ClassList);

		// Round the end and back, by key from anywhere in the dialog.
		cut.Find("dialog").KeyDown("ArrowRight");
		AssertShows(0, "1 of 4");
		cut.Find("dialog").KeyDown("ArrowLeft");
		AssertShows(4, "4 of 4");
		cut.Find("dialog button[title='Previous image']").Click();
		AssertShows(2, "3 of 4");

		// Browser shortcuts, and scrolling around an image at actual size, are left alone.
		cut.Find("dialog").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft", AltKey = true });
		cut.Find("dialog button[aria-label='Actual size']").Click();
		cut.Find("dialog").KeyDown("ArrowRight");
		AssertShows(2, "3 of 4");

		void AssertShows(int second, string position)
		{
			Assert.Equal($"/api/jobs/attachments/{messages[second].Attachments.Single().Id}", cut.Find("dialog img").GetAttribute("src"));
			Assert.Equal($"page-{second}.png", cut.Find("dialog .dialog-title").TextContent.Trim());
			Assert.Equal(position, cut.Find("dialog [aria-live]").TextContent);
		}

		JobMessage ImageMessage(MessageRole role, int second) => new()
		{
			Id = Guid.NewGuid(),
			Role = role,
			Content = string.Empty,
			ToolName = role == MessageRole.User ? null : "Read",
			ToolInput = role == MessageRole.User ? null : $$"""{"file_path":"/tmp/shots/page-{{second}}.png"}""",
			CreatedAt = startedAt.AddSeconds(second),
			Attachments = [new JobMessageAttachment { Id = Guid.NewGuid(), FileName = "screenshot.png", ContentType = "image/png", RelativePath = "x/screenshot.png", SizeBytes = 2048 }]
		};
	}

	[Fact]
	public void JobSessionPanel_Bunit_ShowsFollowUpInputForStalledJob()
	{
		using var context = new BunitContext();
		string? followUpPrompt = null;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Stalled)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, request =>
			{
				followUpPrompt = request.FollowUpPrompt;
				return Task.FromResult(true);
			}));

		var sendButton = cut.Find("button[title='Send follow-up']");
		Assert.True(sendButton.HasAttribute("disabled"));

		cut.Find("textarea").Input("Try again with the auth middleware.");

		sendButton = cut.Find("button[title='Send follow-up']");
		Assert.False(sendButton.HasAttribute("disabled"));

		sendButton.Click();

		Assert.Equal("Try again with the auth middleware.", followUpPrompt);
	}

	[Fact]
	public void JobSessionPanel_Bunit_ShowsFollowUpInputForFailedJob()
	{
		using var context = new BunitContext();
		string? followUpPrompt = null;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Failed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, request =>
			{
				followUpPrompt = request.FollowUpPrompt;
				return Task.FromResult(true);
			}));

		var sendButton = cut.Find("button[title='Send follow-up']");
		Assert.True(sendButton.HasAttribute("disabled"));

		cut.Find("textarea").Input("Fix the null reference on line 42.");

		sendButton = cut.Find("button[title='Send follow-up']");
		Assert.False(sendButton.HasAttribute("disabled"));

		sendButton.Click();

		Assert.Equal("Fix the null reference on line 42.", followUpPrompt);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void JobSessionPanel_Bunit_MessagesTheWorkingAgent_AndKeepsAMessageItDidNotTake(bool delivered)
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		string? sentMessage = null;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.DraftFollowUp, _ => Task.FromResult(new FollowUpDraft()))
			.Add(panel => panel.OnSendFollowUp, _ => throw new InvalidOperationException("A running job takes messages, not follow-ups."))
			.Add(panel => panel.SendMessageToAgent, message =>
			{
				sentMessage = message;
				return Task.FromResult(delivered);
			}));

		Assert.StartsWith("Message the agent", cut.Find("textarea").GetAttribute("placeholder"));
		Assert.Empty(cut.FindAll("button[title='Write a reply with inference']"));

		cut.Find("textarea").Input("Use tabs, not spaces.");
		cut.Find("button[title='Send to the agent']").Click();

		Assert.Equal("Use tabs, not spaces.", sentMessage);
		Assert.Equal(!delivered, !cut.Find("button[title='Send to the agent']").HasAttribute("disabled"));
		Assert.Equal(delivered ? string.Empty : "Use tabs, not spaces.", cut.Find("textarea").GetAttribute("value"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_HidesTheMessageBoxWhileTheJobIsNotWorking()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Started)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.SendMessageToAgent, _ => Task.FromResult(true)));

		Assert.Empty(cut.FindAll("textarea"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_AsksBeforeDraftingAFollowUp_ShowsItsUsage_AndSendsItOnlyOnceConfirmed()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		FollowUpDraftRequest? draftRequest = null;
		var draftRequests = 0;
		string? followUpPrompt = null;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.DraftFollowUpModel, "grok-4 on Cloud")
			.Add(panel => panel.DraftFollowUp, request =>
			{
				draftRequests++;
				draftRequest = request;
				return Task.FromResult(new FollowUpDraft
				{
					Text = "Yes, mock the clock.",
					ProviderName = "Cloud",
					ProviderType = InferenceProviderType.Grok,
					ModelId = "grok-4",
					PromptTokens = 1240,
					CompletionTokens = 38,
					DurationMs = 2300,
					CostUsd = 0.0042m
				});
			})
			.Add(panel => panel.OnSendFollowUp, request =>
			{
				followUpPrompt = request.FollowUpPrompt;
				return Task.FromResult(true);
			}));

		cut.Find("textarea").Input("mock it");
		cut.Find("button[title='Write a reply with inference']").Click();

		// Nothing is generated until the user confirms.
		Assert.Equal(0, draftRequests);
		Assert.Contains("grok-4 on Cloud will read", cut.Find("dialog").TextContent);
		Assert.Contains("what you typed", cut.Find("dialog").TextContent);

		cut.Find($"#follow-up-action-{FollowUpDraftActions.TestAndVerify}").Change(true);
		cut.Find($"#follow-up-action-{FollowUpDraftActions.KeepGoing}").Change(true);
		cut.Find($"#follow-up-action-{FollowUpDraftActions.KeepGoing}").Change(false);
		cut.Find($"#follow-up-action-{FollowUpDraftActions.CodeReview}").Change(true);
		cut.FindAll(".dialog-footer button").Single(button => button.TextContent.Trim() == "Write reply").Click();

		Assert.Equal(1, draftRequests);
		Assert.Equal("mock it", draftRequest?.Notes);
		Assert.Equal([FollowUpDraftActions.CodeReview, FollowUpDraftActions.TestAndVerify], draftRequest?.Actions);
		Assert.Null(followUpPrompt);
		Assert.Equal("Yes, mock the clock.", cut.Find("#follow-up-draft").GetAttribute("value"));
		var stats = cut.Find("#follow-up-draft-stats").TextContent;
		Assert.Contains("grok-4 on Cloud", stats);
		Assert.Contains("1.2K in · 38 out", stats);
		Assert.Contains("2.3s", stats);
		Assert.Contains("$0.0042", stats);

		cut.Find("#follow-up-draft").Input("Yes, mock the clock and rerun the tests.");
		cut.FindAll(".dialog-footer button").Single(button => button.TextContent.Trim() == "Send").Click();

		Assert.Equal("Yes, mock the clock and rerun the tests.", followUpPrompt);
	}

	[Fact]
	public void JobSessionPanel_Bunit_CancellingTheConfirmation_DraftsNothing()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var draftRequests = 0;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.DraftFollowUp, _ =>
			{
				draftRequests++;
				return Task.FromResult(new FollowUpDraft { Text = "Proceed." });
			})
			.Add(panel => panel.OnSendFollowUp, _ => Task.FromResult(true)));

		cut.Find("button[title='Write a reply with inference']").Click();
		cut.FindAll(".dialog-footer button").Single(button => button.TextContent.Trim() == "Cancel").Click();

		Assert.Equal(0, draftRequests);
		Assert.Empty(cut.FindAll("#follow-up-draft"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_ShowsWhyInferenceCouldNotDraftAFollowUp_AndWhatItUsed()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var sent = false;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Failed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.DraftFollowUp, _ => Task.FromResult(new FollowUpDraft
			{
				Error = "Inference left this reply to you.",
				ProviderName = "Desktop",
				ProviderType = InferenceProviderType.Ollama,
				ModelId = "qwen3",
				PromptTokens = 300,
				CompletionTokens = 3
			}))
			.Add(panel => panel.OnSendFollowUp, _ =>
			{
				sent = true;
				return Task.FromResult(true);
			}));

		cut.Find("button[title='Write a reply with inference']").Click();
		cut.FindAll(".dialog-footer button").Single(button => button.TextContent.Trim() == "Write reply").Click();

		Assert.Contains("Inference left this reply to you.", cut.Find("dialog .alert").TextContent);
		Assert.Contains("Free (self-hosted)", cut.Find("#follow-up-draft-stats").TextContent);
		Assert.Single(cut.FindAll(".dialog-footer button"), button => button.TextContent.Trim() == "Try again");
		Assert.Empty(cut.FindAll("#follow-up-draft"));
		Assert.False(sent);
	}

	[Fact]
	public void JobSessionPanel_Bunit_HidesTheInferenceButton_WhenNoModelCanDraft()
	{
		using var context = new BunitContext();

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, _ => Task.FromResult(true)));

		Assert.Single(cut.FindAll("button[title='Send follow-up']"));
		Assert.Empty(cut.FindAll("button[title='Write a reply with inference']"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_ShowsAQueuedJobAsNotRunning_WithWhyAndRunNext()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var blockingJobId = Guid.NewGuid();
		var runNextClicks = 0;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.New)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.GoalPrompt, "Add dark mode")
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.QueueStatus, new JobQueueStatus
			{
				Reason = JobQueueWaitReason.ProviderBusy,
				ProviderName = "Claude",
				BlockingJobId = blockingJobId,
				BlockingJobTitle = "Refactor billing",
				BlockingProjectName = "Beta",
				BlockingJobStatus = JobStatus.Processing,
				JobsAhead = 2
			})
			.Add(panel => panel.CanRunNext, true)
			.Add(panel => panel.OnRunNext, () => runNextClicks++));

		// Nothing suggests an agent is at work yet.
		Assert.Empty(cut.FindAll(".vs-swarm"));
		Assert.Empty(cut.FindAll(".live-dot"));

		var notice = cut.Find("[role='status']");
		Assert.Contains("Queued, not running yet", notice.TextContent);
		Assert.Contains("Waiting for Claude, which is busy with “Refactor billing” in Beta.", notice.TextContent);
		Assert.Equal($"/jobs/view/{blockingJobId}", notice.QuerySelector("a")!.GetAttribute("href"));
		Assert.Contains("2 jobs ahead in the queue", notice.TextContent);

		cut.Find("[role='status'] button").Click();
		Assert.Equal(1, runNextClicks);
	}

	[Fact]
	public void JobSessionPanel_Bunit_ShowsNextInLineWithoutRunNext()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.New)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.GoalPrompt, "Add dark mode")
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.QueueStatus, new JobQueueStatus { Reason = JobQueueWaitReason.ProjectBusy, BlockingJobId = Guid.NewGuid(), BlockingJobTitle = "Fix login", BlockingJobStatus = JobStatus.Paused })
			.Add(panel => panel.CanRunNext, false)
			.Add(panel => panel.OnRunNext, () => { }));

		var notice = cut.Find("[role='status']");
		Assert.Contains("Waiting for “Fix login” in this project, which is waiting for your reply.", notice.TextContent);
		Assert.Contains("Next in line", notice.TextContent);
		Assert.Empty(notice.QuerySelectorAll("button"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_ShowsTheSwarmLoaderForARunningJob()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.GoalPrompt, "Add dark mode")
			.Add(panel => panel.Messages, new List<JobMessage>()));

		Assert.Single(cut.FindAll(".vs-swarm"));
		Assert.DoesNotContain("Queued, not running yet", cut.Markup);
	}

	[Fact]
	public void JobSessionPanel_Bunit_HidesFollowUpInputForActiveJob()
	{
		using var context = new BunitContext();

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.Messages, new List<JobMessage>())
			.Add(panel => panel.OnSendFollowUp, _ => Task.FromResult(true)));

		Assert.Empty(cut.FindAll("button[title='Send follow-up']"));
	}

	[Fact]
	public void JobSessionPanel_Bunit_FoldsALongGoalPromptUntilShowMore()
	{
		using var context = new BunitContext();
		var longPrompt = string.Join("\n", Enumerable.Range(1, 12).Select(line => $"Requirement {line}: keep the layout simple."));

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.GoalPrompt, longPrompt)
			.Add(panel => panel.Messages, new List<JobMessage>()));

		Assert.Single(cut.FindAll(".chat-message-user .line-clamp-8"));
		var toggle = cut.FindAll("button").Single(button => button.TextContent.Trim() == "Show more");

		toggle.Click();

		Assert.Empty(cut.FindAll(".line-clamp-8"));
		Assert.Single(cut.FindAll("button"), button => button.TextContent.Trim() == "Show less");
	}

	[Fact]
	public void JobSessionPanel_Bunit_LeavesAShortGoalPromptUnfolded()
	{
		using var context = new BunitContext();

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Completed)
			.Add(panel => panel.GoalPrompt, "Fix the login button.")
			.Add(panel => panel.Messages, new List<JobMessage>()));

		Assert.Empty(cut.FindAll(".line-clamp-8"));
		Assert.DoesNotContain("Show more", cut.Markup);
	}

	private static async Task<string> RenderPanelHtmlAsync(Dictionary<string, object?> parameters)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IJSRuntime>(new NoOpJsRuntime());

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		return await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var output = await renderer.RenderComponentAsync<JobSessionPanel>(ParameterView.FromDictionary(parameters));
			return output.ToHtmlString();
		});
	}

	private sealed class NoOpJsRuntime : IJSRuntime
	{
		public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
			=> ValueTask.FromResult(default(TValue)!);

		public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
			=> ValueTask.FromResult(default(TValue)!);
	}
}

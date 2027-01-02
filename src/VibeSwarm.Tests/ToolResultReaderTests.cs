using System.Text;
using System.Text.Json;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.Providers.Claude;

namespace VibeSwarm.Tests;

public sealed class ToolResultReaderTests
{
	private const string Png = "iVBORw0KGgo=";

	[Theory]
	[InlineData("image/png", Png, "data:image/png;base64,iVBORw0KGgo=")]
	[InlineData("IMAGE/JPEG", "/9j/4AAQ", "data:image/jpeg;base64,/9j/4AAQ")]
	[InlineData("image/svg+xml", "PHN2Zz4=", null)]
	[InlineData("image/png", "", null)]
	[InlineData("image/png", "not base64!", null)]
	[InlineData(null, Png, null)]
	public void Image_AcceptsOnlyRasterImagesWithData(string? mediaType, string data, string? expected)
	{
		Assert.Equal(expected, ToolResultImage.Create(mediaType, data)?.DataUrl);
	}

	[Theory]
	[InlineData("\"plain text\"", "plain text", 0)]
	[InlineData("null", null, 0)]
	[InlineData("""[{"type":"text","text":"one"},{"type":"text","text":"two"}]""", "one\ntwo", 0)]
	[InlineData("""[{"type":"image","source":{"type":"base64","data":"iVBORw0KGgo=","media_type":"image/png"}}]""", "", 1)]
	[InlineData("""[{"type":"text","text":"Took it"},{"type":"image","source":{"type":"base64","data":"iVBORw0KGgo=","media_type":"image/png"}}]""", "Took it", 1)]
	[InlineData("""[{"type":"image","source":{"type":"base64","data":"PHN2Zz4=","media_type":"image/svg+xml"}}]""", "[Image that can't be shown]", 0)]
	public void ReadClaude_SeparatesTextFromImages(string content, string? expectedText, int expectedImages)
	{
		var result = ToolResultReader.ReadClaude(Parse(content));

		Assert.Equal(expectedText, result.Text?.ReplaceLineEndings("\n"));
		Assert.Equal(expectedImages, result.Images.Count);
	}

	[Theory]
	[InlineData("""{"result":{"content":"Viewed","contents":[{"type":"image","data":"iVBORw0KGgo=","mimeType":"image/png"}],"binaryResultsForLlm":[{"type":"image","data":"iVBORw0KGgo=","mimeType":"image/png"}]}}""", "Viewed", 1)]
	[InlineData("""{"result":{"content":"Viewed","binaryResultsForLlm":[{"type":"image","data":"iVBORw0KGgo=","mimeType":"image/png"},{"type":"image","assetId":"sha256:1","byteLength":9,"mimeType":"image/png"}]}}""", "Viewed", 1)]
	[InlineData("""{"success":false,"error":{"message":"No such file"}}""", "No such file", 0)]
	public void ReadCopilot_TakesEachImageOnce(string data, string expectedText, int expectedImages)
	{
		var result = ToolResultReader.ReadCopilot(Parse(data));

		Assert.Equal(expectedText, result.Text);
		Assert.Equal(expectedImages, result.Images.Count);
	}

	[Fact]
	public void ReadOpenCode_ReadsAttachedImages()
	{
		var result = ToolResultReader.ReadOpenCode(Parse(
			"""{"status":"completed","output":"Image read","attachments":[{"type":"file","mime":"image/png","url":"data:image/png;base64,iVBORw0KGgo="},{"type":"file","mime":"text/plain","url":"file:///tmp/a.txt"}]}"""));

		Assert.Equal("Image read", result.Text);
		Assert.Equal(Png, Assert.Single(result.Images).Base64Data);
	}

	// OpenCode 2.7.0's own state for a screenshot taken through an MCP server, shortened.
	[Fact]
	public void ReadOpenCode_ReadsOpenCode2Images()
	{
		var result = ToolResultReader.ReadOpenCode(Parse(
			"""{"status":"completed","input":{"code":"return await tools.playwright.browser_take_screenshot({})"},"output":"shot taken","title":"execute","metadata":{"metadata":{"toolCalls":[{"tool":"playwright.browser_take_screenshot","status":"completed","input":{}}],"truncated":false},"content":[{"type":"text","text":"shot taken"},{"type":"file","uri":"data:image/png;base64,iVBORw0KGgo=","mime":"image/png"}]}}"""));

		Assert.Equal("shot taken", result.Text);
		Assert.Equal(Png, Assert.Single(result.Images).Base64Data);
	}

	// The CLI's own line: a result with images has an array where a text result has a string.
	[Fact]
	public void ClaudeStream_RecordsAnImageResultWithItsToolsName()
	{
		string[] lines =
		[
			"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_1","name":"Read","input":{"file_path":"/tmp/shots/pay.png"}}]}}""",
			"""{"type":"user","message":{"role":"user","content":[{"tool_use_id":"toolu_1","type":"tool_result","content":[{"type":"image","source":{"type":"base64","data":"iVBORw0KGgo=","media_type":"image/png"}}]}]},"tool_use_result":{"type":"image","file":{"base64":"iVBORw0KGgo=","type":"image/png"}}}"""
		];
		var provider = new ClaudeProvider(new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude });
		var result = new ExecutionResult();
		var toolNames = new Dictionary<string, string>();
		foreach (var line in lines)
		{
			provider.ProcessStreamEvent(JsonSerializer.Deserialize<ClaudeStreamEvent>(line)!, result, new StringBuilder(), null, toolNames);
		}

		var toolResult = Assert.Single(result.Messages, message => message.Role == "tool_result");
		Assert.Equal("Read", toolResult.ToolName);
		Assert.Equal(string.Empty, toolResult.ToolOutput);
		Assert.Equal(Png, Assert.Single(toolResult.Images).Base64Data);
	}

	private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;
}

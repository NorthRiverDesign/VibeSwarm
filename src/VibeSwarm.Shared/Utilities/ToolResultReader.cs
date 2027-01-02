using System.Buffers;
using System.Text.Json;

namespace VibeSwarm.Shared.Utilities;

/// <summary>A raster image a tool returned, such as a screenshot, still as base64.</summary>
public sealed record ToolResultImage
{
	private const string Base64Marker = ";base64,";

	private static readonly string[] ImageMediaTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];

	private static readonly SearchValues<char> Base64Chars
		= SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=");

	private ToolResultImage(string mediaType, string base64Data)
	{
		MediaType = mediaType;
		Base64Data = base64Data;
	}

	public string MediaType { get; }

	public string Base64Data { get; }

	public string DataUrl => $"data:{MediaType}{Base64Marker}{Base64Data}";

	/// <summary>The image, or null when the type isn't a raster image or the data isn't base64.</summary>
	public static ToolResultImage? Create(string? mediaType, string? base64Data)
		=> !string.IsNullOrEmpty(base64Data)
			&& IsImageMediaType(mediaType)
			&& !base64Data.AsSpan().ContainsAnyExcept(Base64Chars)
				? new ToolResultImage(mediaType!.ToLowerInvariant(), base64Data)
				: null;

	/// <summary>The image in a base64 data URL, or null when it holds anything else.</summary>
	public static ToolResultImage? FromDataUrl(string? url)
	{
		if (url == null || !url.StartsWith("data:", StringComparison.Ordinal))
		{
			return null;
		}

		var marker = url.IndexOf(Base64Marker, StringComparison.Ordinal);
		return marker < 0 ? null : Create(url[5..marker], url[(marker + Base64Marker.Length)..]);
	}

	/// <summary>Whether the type is one browsers show as a picture and never run script from (so not SVG).</summary>
	public static bool IsImageMediaType(string? mediaType)
		=> ImageMediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase);
}

/// <summary>What a tool returned: its text, null when it reported none, and its images.</summary>
public sealed record ToolResultContent(string? Text, IReadOnlyList<ToolResultImage> Images);

/// <summary>
/// Reads tool results out of the JSON events the provider CLIs print. The live transcript and the
/// messages saved when a run ends both read them here, so they show the same text and images.
/// </summary>
public static class ToolResultReader
{
	/// <summary>A Claude <c>tool_result</c>'s content: a string, or an array of text and image blocks.</summary>
	public static ToolResultContent ReadClaude(JsonElement? content)
	{
		if (content is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value)
		{
			return new ToolResultContent(null, []);
		}

		var images = new List<ToolResultImage>();
		return new ToolResultContent(ReadClaudeText(value, images), images);
	}

	/// <summary>The data of Copilot's <c>tool.execution_complete</c> event.</summary>
	public static ToolResultContent ReadCopilot(JsonElement data)
	{
		string? text = null;
		var images = new List<ToolResultImage>();
		if (TryGetObject(data, "result", out var result))
		{
			text = ReadString(result, "content");
			// The same image can be in both lists: the tool's own blocks, and what the model was sent.
			AddImages(result, "contents", ReadCopilotImage, images);
			if (images.Count == 0)
			{
				AddImages(result, "binaryResultsForLlm", ReadCopilotImage, images);
			}
		}

		if (text == null && TryGetObject(data, "error", out var error))
		{
			text = ReadString(error, "message");
		}

		return new ToolResultContent(text, images);
	}

	/// <summary>The state of a finished OpenCode tool call.</summary>
	public static ToolResultContent ReadOpenCode(JsonElement state)
	{
		if (state.ValueKind != JsonValueKind.Object)
		{
			return new ToolResultContent(null, []);
		}

		var images = new List<ToolResultImage>();
		AddImages(state, "attachments", attachment => ToolResultImage.FromDataUrl(ReadString(attachment, "url")), images);
		// OpenCode 2 has no attachments: its images are files among the result's content blocks.
		if (TryGetObject(state, "metadata", out var metadata))
		{
			AddImages(metadata, "content", block => ToolResultImage.FromDataUrl(ReadString(block, "uri")), images);
		}

		return new ToolResultContent(ReadString(state, ReadString(state, "status") == "error" ? "error" : "output"), images);
	}

	private static string ReadClaudeText(JsonElement element, List<ToolResultImage> images)
	{
		switch (element.ValueKind)
		{
			case JsonValueKind.String:
				return element.GetString() ?? string.Empty;
			case JsonValueKind.Array:
				return string.Join(Environment.NewLine, element.EnumerateArray()
					.Select(block => ReadClaudeText(block, images))
					.Where(text => !string.IsNullOrWhiteSpace(text)));
			case JsonValueKind.Object:
				break;
			case JsonValueKind.Null or JsonValueKind.Undefined:
				return string.Empty;
			default:
				return element.GetRawText();
		}

		switch (ReadString(element, "type"))
		{
			case "text" when ReadString(element, "text") is { } text:
				return text;
			case "image" when TryGetObject(element, "source", out var source) && ReadString(source, "type") == "base64":
				if (ToolResultImage.Create(ReadString(source, "media_type"), ReadString(source, "data")) is not { } image)
				{
					return "[Image that can't be shown]";
				}

				images.Add(image);
				return string.Empty;
			default:
				return element.GetRawText();
		}
	}

	private static ToolResultImage? ReadCopilotImage(JsonElement block)
		=> ReadString(block, "type") == "image"
			? ToolResultImage.Create(ReadString(block, "mimeType"), ReadString(block, "data"))
			: null;

	private static void AddImages(JsonElement owner, string listName, Func<JsonElement, ToolResultImage?> read, List<ToolResultImage> images)
	{
		if (owner.TryGetProperty(listName, out var list) && list.ValueKind == JsonValueKind.Array)
		{
			images.AddRange(list.EnumerateArray()
				.Where(item => item.ValueKind == JsonValueKind.Object)
				.Select(read)
				.OfType<ToolResultImage>());
		}
	}

	private static bool TryGetObject(JsonElement element, string propertyName, out JsonElement value)
		=> element.TryGetProperty(propertyName, out value) && value.ValueKind == JsonValueKind.Object;

	private static string? ReadString(JsonElement element, string propertyName)
		=> element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;
}

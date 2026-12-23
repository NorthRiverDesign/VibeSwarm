using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Client.Components.Chat;

/// <summary>A tool's output as the transcript shows it: the images it returned, such as a
/// screenshot, as pictures, and the rest as text.</summary>
public sealed record ToolOutputContent(string Text, IReadOnlyList<string> Images)
{
	/// <summary>Takes each line that is an image data URL (the transcript writes one per image)
	/// out of the output; the remaining lines are the text.</summary>
	public static ToolOutputContent Parse(string? output)
	{
		if (string.IsNullOrEmpty(output) || !output.Contains(";base64,", StringComparison.Ordinal))
		{
			return new ToolOutputContent(output ?? string.Empty, []);
		}

		var images = new List<string>();
		var textLines = new List<string>();
		foreach (var line in output.Split('\n'))
		{
			var trimmed = line.Trim();
			if (ToolResultImage.FromDataUrl(trimmed) is not null)
			{
				images.Add(trimmed);
			}
			else
			{
				textLines.Add(line);
			}
		}

		return images.Count == 0
			? new ToolOutputContent(output, [])
			: new ToolOutputContent(string.Join('\n', textLines).Trim(), images);
	}
}

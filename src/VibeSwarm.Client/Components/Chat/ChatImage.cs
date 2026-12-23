using VibeSwarm.Shared.Data;

namespace VibeSwarm.Client.Components.Chat;

/// <summary>An image in the transcript: a data URL while the job runs, a saved attachment's URL after.</summary>
public sealed record ChatImage(string Source, string Caption)
{
	/// <summary>
	/// The images a tool returned, in its live output or kept as attachments, captioned with what the
	/// call was about, such as the file it opened.
	/// </summary>
	public static IReadOnlyList<ChatImage> FromTool(string? toolName, string? toolInput, string? toolOutput, IEnumerable<JobMessageAttachment>? attachments)
	{
		var sources = ToolOutputContent.Parse(toolOutput).Images
			.Concat((attachments ?? [])
				.Where(attachment => attachment.IsImage)
				.Select(attachment => $"/api/jobs/attachments/{attachment.Id}"))
			.ToList();
		if (sources.Count == 0)
		{
			return [];
		}

		var caption = GetCaption(ToolCallFormatter.Format(toolName, toolInput).Preview);
		return sources.Select(source => new ChatImage(source, caption)).ToList();
	}

	private static string GetCaption(string? preview)
	{
		if (string.IsNullOrWhiteSpace(preview))
		{
			return "Screenshot";
		}

		// A path reads better as its file name.
		var fileName = preview.Split('/', '\\')[^1];
		return preview.Contains(' ') || fileName.Length == 0 ? preview : fileName;
	}
}

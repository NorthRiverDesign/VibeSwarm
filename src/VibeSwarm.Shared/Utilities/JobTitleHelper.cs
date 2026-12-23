namespace VibeSwarm.Shared.Utilities;

public static class JobTitleHelper
{
	public static string? BuildSafeJobTitle(string? title, string? goalPrompt)
	{
		return Shorten(string.IsNullOrWhiteSpace(title) ? StructuredPrompt.GetHeadline(goalPrompt) : title);
	}

	private static string? Shorten(string? text)
	{
		var normalized = text?.Trim();
		if (string.IsNullOrWhiteSpace(normalized))
		{
			return null;
		}

		return normalized.Length > 200 ? normalized[..197] + "..." : normalized;
	}

	public static bool ShouldSyncTitleWithGoalPrompt(string? title, string? goalPrompt)
	{
		var normalizedTitle = title?.Trim();
		if (string.IsNullOrWhiteSpace(normalizedTitle))
		{
			return true;
		}

		// Older jobs took their title from the prompt's opening characters, tags included.
		return string.Equals(normalizedTitle, BuildSafeJobTitle(null, goalPrompt), StringComparison.Ordinal)
			|| string.Equals(normalizedTitle, Shorten(goalPrompt), StringComparison.Ordinal);
	}
}

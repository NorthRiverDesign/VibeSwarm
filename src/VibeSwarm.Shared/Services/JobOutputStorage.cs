namespace VibeSwarm.Shared.Services;

/// <summary>
/// Bounds what a job keeps in <c>Jobs.Output</c>. Providers return the CLI's whole stdout
/// (Claude's is the raw stream-json, often many MB), and the completion save writes it in one
/// statement with the console output and diff. Unbounded, a long run outgrew MariaDB's 16 MB
/// <c>max_allowed_packet</c>, so the save failed after the work was committed and pushed.
/// </summary>
public static class JobOutputStorage
{
	/// <summary>
	/// At most about 3 MB of UTF-8, leaving room in the same save for the 5 MB console
	/// buffer and a 1 MB diff.
	/// </summary>
	public const int MaxOutputLength = 1_000_000;

	/// <summary>
	/// Keeps the end of the output, where the final result and its commit summary are,
	/// cut at a line boundary when the tail holds one.
	/// </summary>
	public static string? TrimForStorage(string? output)
	{
		if (output == null || output.Length <= MaxOutputLength)
		{
			return output;
		}

		var wholeLines = JobRecoveryHelper.TrimTailToWholeLines(output, MaxOutputLength);
		return string.IsNullOrEmpty(wholeLines) ? output[^MaxOutputLength..] : wholeLines;
	}
}

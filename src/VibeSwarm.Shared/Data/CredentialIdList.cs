namespace VibeSwarm.Shared.Data;

/// <summary>
/// How <see cref="Job.CredentialIds"/> is stored: ids joined by commas. Null stays null (the
/// project's credentials) and an empty list is an empty string (none).
/// </summary>
public static class CredentialIdList
{
	public static string? Format(List<Guid>? ids) => ids == null ? null : string.Join(',', ids);

	public static List<Guid>? Parse(string? value)
	{
		if (value == null)
		{
			return null;
		}

		var ids = new List<Guid>();
		foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			if (Guid.TryParse(part, out var id))
			{
				ids.Add(id);
			}
		}

		return ids;
	}

	public static bool AreEqual(List<Guid>? left, List<Guid>? right)
		=> left == null ? right == null : right != null && left.SequenceEqual(right);

	public static int GetHashCode(List<Guid>? ids)
	{
		if (ids == null)
		{
			return 0;
		}

		var hash = new HashCode();
		foreach (var id in ids)
		{
			hash.Add(id);
		}

		return hash.ToHashCode();
	}
}

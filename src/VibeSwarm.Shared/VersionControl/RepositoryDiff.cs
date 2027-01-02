using System.Text;

namespace VibeSwarm.Shared.VersionControl;

/// <summary>
/// Joins the diffs of several repositories into one. Each file's path is led by its repository's
/// name, which is also where the job finds it from the folder it starts in.
/// </summary>
public static class RepositoryDiff
{
	public static string PrefixPath(string repositoryName, string path) => $"{repositoryName}/{path}";

	/// <summary>The diffs as one, or null when none of the repositories has changes.</summary>
	public static string? Combine(IEnumerable<(string Name, string? Diff)> diffs)
	{
		var parts = diffs
			.Where(part => !string.IsNullOrWhiteSpace(part.Diff))
			.Select(part => Prefix(part.Diff!, part.Name).TrimEnd('\n'))
			.ToList();
		return parts.Count == 0 ? null : string.Join("\n", parts) + "\n";
	}

	/// <summary>One repository's part of a joined diff, or null when it has none there.</summary>
	public static string? Only(string? diff, string repositoryName) => Filter(diff, repositoryName, keep: true);

	/// <summary>A joined diff without one repository's part, or null when nothing else is in it.</summary>
	public static string? Without(string? diff, string repositoryName) => Filter(diff, repositoryName, keep: false);

	private static string? Filter(string? diff, string repositoryName, bool keep)
	{
		if (string.IsNullOrWhiteSpace(diff))
		{
			return null;
		}

		const string header = "diff --git ";
		var kept = new List<string>();
		var isKept = false;
		foreach (var line in diff.Split('\n'))
		{
			if (line.StartsWith(header, StringComparison.Ordinal))
			{
				isKept = line[header.Length..].TrimStart('"').StartsWith($"a/{repositoryName}/", StringComparison.Ordinal) == keep;
			}

			if (isKept)
			{
				kept.Add(line);
			}
		}

		return kept.Count == 0 ? null : string.Join("\n", kept).TrimEnd('\n') + "\n";
	}

	internal static string Prefix(string diff, string repositoryName)
	{
		var builder = new StringBuilder(diff.Length + 256);
		var inHeader = false;
		var first = true;
		foreach (var line in diff.Split('\n'))
		{
			if (!first)
			{
				builder.Append('\n');
			}

			first = false;
			// A changed line can look like a file header ("--- a/x" is a removed "-- a/x"), so only
			// the lines between "diff --git" and the first hunk are read as one.
			if (line.StartsWith("diff --git ", StringComparison.Ordinal))
			{
				inHeader = true;
			}
			else if (line.StartsWith("@@", StringComparison.Ordinal))
			{
				inHeader = false;
			}

			builder.Append(inHeader ? PrefixHeader(line, repositoryName) : line);
		}

		return builder.ToString();
	}

	private static string PrefixHeader(string line, string name)
	{
		if (line.StartsWith("diff --git ", StringComparison.Ordinal))
		{
			return PrefixPair(line, "diff --git ", " ", string.Empty, name);
		}

		if (line.StartsWith("Binary files ", StringComparison.Ordinal))
		{
			return PrefixPair(line, "Binary files ", " and ", " differ", name);
		}

		foreach (var lead in (string[])["--- ", "+++ "])
		{
			if (line.StartsWith(lead, StringComparison.Ordinal))
			{
				return lead + PrefixSide(line[lead.Length..], name);
			}
		}

		foreach (var lead in (string[])["rename from ", "rename to ", "copy from ", "copy to "])
		{
			if (line.StartsWith(lead, StringComparison.Ordinal))
			{
				var path = line[lead.Length..];
				return path.StartsWith('"') ? $"{lead}\"{name}/{path[1..]}" : $"{lead}{name}/{path}";
			}
		}

		return line;
	}

	/// <summary>
	/// A line naming both sides of a file. A path can itself contain the separator, so the split
	/// that gives both sides the same path wins; only a rename, or an added or deleted binary, has none.
	/// </summary>
	private static string PrefixPair(string line, string lead, string separator, string tail, string name)
	{
		var end = line.EndsWith(tail, StringComparison.Ordinal) ? line.Length - tail.Length : line.Length;
		var sides = line[lead.Length..end];
		var split = -1;
		for (var at = sides.IndexOf(separator, StringComparison.Ordinal); at >= 0; at = sides.IndexOf(separator, at + 1, StringComparison.Ordinal))
		{
			var (left, right) = (sides[..at], sides[(at + separator.Length)..]);
			if (!IsSide(left) || !IsSide(right))
			{
				continue;
			}

			split = at;
			if (left.TrimStart('"')[1..] == right.TrimStart('"')[1..])
			{
				break;
			}
		}

		return split < 0
			? line
			: $"{lead}{PrefixSide(sides[..split], name)}{separator}{PrefixSide(sides[(split + separator.Length)..], name)}{line[end..]}";
	}

	private static bool IsSide(string side) => side == "/dev/null"
		|| side.TrimStart('"').StartsWith("a/", StringComparison.Ordinal)
		|| side.TrimStart('"').StartsWith("b/", StringComparison.Ordinal);

	private static string PrefixSide(string side, string name)
	{
		if (side == "/dev/null" || !IsSide(side))
		{
			return side;
		}

		var start = side.StartsWith('"') ? 3 : 2;
		return $"{side[..start]}{name}/{side[start..]}";
	}
}

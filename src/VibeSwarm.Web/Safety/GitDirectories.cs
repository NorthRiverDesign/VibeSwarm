namespace VibeSwarm.Web.Safety;

/// <summary>Where a checkout's git data is, read from the files themselves because running git would obey its config.</summary>
/// <param name="GitDirectory">The checkout's own git directory: <c>.git</c>, or a linked worktree's folder under it.</param>
/// <param name="CommonDirectory">The main repository's git directory, which holds the config and hooks.</param>
internal sealed record GitDirectories(string GitDirectory, string CommonDirectory)
{
	private const int MaxModules = 200;

	public static GitDirectories? Find(string? directory)
	{
		for (var current = directory; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
		{
			var dotGit = Path.Combine(current, ".git");
			if (Directory.Exists(dotGit))
			{
				return new GitDirectories(dotGit, dotGit);
			}

			if (File.Exists(dotGit))
			{
				return FromPointer(current, dotGit);
			}
		}

		return null;
	}

	/// <summary>
	/// The config files and hook folders git reads programs to run from: the repository's own and
	/// its submodules'. Only those that exist, but the repository's hooks folder is created, so it
	/// can be held read-only.
	/// </summary>
	public IEnumerable<string> ProgramSources()
	{
		Directory.CreateDirectory(Path.Combine(CommonDirectory, "hooks"));
		return SourcesOf(CommonDirectory).Concat(FindModules(Path.Combine(CommonDirectory, "modules")).Take(MaxModules).SelectMany(SourcesOf));
	}

	private static IEnumerable<string> SourcesOf(string gitDirectory) =>
		((string[])["config", "config.worktree", "hooks"])
			.Select(name => Path.Combine(gitDirectory, name))
			.Where(Path.Exists);

	private static IEnumerable<string> FindModules(string directory)
	{
		if (!Directory.Exists(directory))
		{
			yield break;
		}

		foreach (var child in Directory.EnumerateDirectories(directory))
		{
			if (File.Exists(Path.Combine(child, "config")) && File.Exists(Path.Combine(child, "HEAD")))
			{
				yield return child;
				foreach (var nested in FindModules(Path.Combine(child, "modules")))
				{
					yield return nested;
				}
			}
			else
			{
				// A submodule named "libs/x" sits a folder deeper.
				foreach (var nested in FindModules(child))
				{
					yield return nested;
				}
			}
		}
	}

	private static GitDirectories? FromPointer(string checkout, string dotGitFile)
	{
		const string prefix = "gitdir:";
		var pointer = File.ReadAllText(dotGitFile).Trim();
		if (!pointer.StartsWith(prefix, StringComparison.Ordinal))
		{
			return null;
		}

		var gitDirectory = Path.GetFullPath(pointer[prefix.Length..].Trim(), checkout);
		if (!Directory.Exists(gitDirectory))
		{
			return null;
		}

		// A linked worktree's folder is <common>/worktrees/<name>. Its "commondir" file says so too,
		// but code in a sandbox can rewrite that one.
		var parent = Path.GetDirectoryName(gitDirectory);
		var common = Path.GetFileName(parent) == "worktrees" ? Path.GetDirectoryName(parent)! : gitDirectory;
		return new GitDirectories(gitDirectory, common);
	}
}

namespace VibeSwarm.Web.Safety;

/// <summary>
/// The folder on this host holding what VibeSwarm keeps about a project that belongs in none of its
/// repositories: the memory file, attachments, screenshots and the like, in <c>.vibeswarm</c>. A job
/// of a project with several repositories starts here, beside a link to each one it works in.
/// </summary>
public static class ProjectFiles
{
	public const string OwnFolderName = ".vibeswarm";

	public static string GetFolder(Guid projectId) => Path.Combine(CheckoutSafety.DataRoot, "projects", projectId.ToString("N"));

	/// <summary>The project's folder, created if this is its first use.</summary>
	public static string Open(Guid projectId)
	{
		var folder = GetFolder(projectId);
		var ownFolder = Path.Combine(folder, OwnFolderName);
		// A job in the sandbox can write here, so it could have left a link to somewhere else.
		CheckoutSafety.EnsureStaysInside(ownFolder, folder);
		Directory.CreateDirectory(ownFolder);
		return folder;
	}

	/// <summary>
	/// Where a file stored under <paramref name="relativePath"/> is. Older releases kept these in the
	/// project's checkout, at the same relative path, and what they stored is still read from there.
	/// Null when the path would lead out of both.
	/// </summary>
	public static string? Resolve(Guid projectId, string? workingPath, string? relativePath)
	{
		var paths = FindAll(projectId, workingPath, relativePath).ToList();
		return paths.FirstOrDefault(File.Exists) ?? paths.FirstOrDefault();
	}

	/// <summary>Each place a stored file can be: the project's folder, then its checkout.</summary>
	public static IEnumerable<string> FindAll(Guid projectId, string? workingPath, string? relativePath)
	{
		if (string.IsNullOrWhiteSpace(relativePath))
		{
			yield break;
		}

		foreach (var root in Roots(projectId, workingPath))
		{
			var path = Path.GetFullPath(Path.Combine(root, relativePath));
			if (path != root && CheckoutSafety.IsInside(path, root))
			{
				yield return path;
			}
		}
	}

	/// <summary>The project's folder and, when it has one, its checkout.</summary>
	public static IEnumerable<string> Roots(Guid projectId, string? workingPath) => string.IsNullOrWhiteSpace(workingPath)
		? [GetFolder(projectId)]
		: [GetFolder(projectId), Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingPath.Trim()))];

	/// <summary>
	/// Links the repositories a job works in into the project's folder, and removes the links to any
	/// others. Something else in a link's place is moved aside, never deleted.
	/// </summary>
	public static void LinkRepositories(Guid projectId, IReadOnlyCollection<(string Name, string Path)> repositories)
	{
		var folder = Open(projectId);
		RemoveLinks(folder);
		foreach (var (name, path) in repositories)
		{
			var link = Path.Combine(folder, name);
			if (Path.Exists(link))
			{
				Directory.Move(link, $"{link}-{DateTime.UtcNow:yyyyMMddHHmmss}");
			}

			Directory.CreateSymbolicLink(link, path);
		}
	}

	/// <summary>Deletes a deleted project's folder. What its links lead to stays.</summary>
	public static void Delete(Guid projectId)
	{
		var folder = GetFolder(projectId);
		if (Directory.Exists(folder))
		{
			RemoveLinks(folder);
			Directory.Delete(folder, recursive: true);
		}
	}

	private static void RemoveLinks(string folder)
	{
		foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(entry => entry.LinkTarget != null).ToList())
		{
			entry.Delete();
		}
	}
}

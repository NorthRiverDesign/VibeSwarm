using System.Collections.Concurrent;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers.Claude;

namespace VibeSwarm.Web.Safety;

/// <summary>
/// A checkout whose code isn't trusted. Everything that could run its code goes through
/// <see cref="Sandbox"/>, which gives the project a home folder of its own.
/// </summary>
public sealed record ProtectedCheckout(Guid ProjectId, string Root)
{
	/// <summary>The project's other repositories, each in a folder of its own.</summary>
	public IReadOnlyList<string> OtherRoots { get; init; } = [];

	/// <summary>Every repository of the project.</summary>
	public IEnumerable<string> Roots => OtherRoots.Prepend(Root);

	private string SandboxDirectory => Path.Combine(CheckoutSafety.DataRoot, "sandbox", ProjectId.ToString("N"));

	/// <summary>The project's home folder inside the sandbox: package caches and tool state, kept between jobs.</summary>
	public string HomeDirectory => Path.Combine(SandboxDirectory, "home");

	/// <summary>Where VibeSwarm puts its own copies of the code, such as a temporary merge worktree.</summary>
	public string WorkDirectory => Path.Combine(SandboxDirectory, "work");

	/// <summary>Where the project's swarm worktrees go (see <c>SwarmWorktrees</c>).</summary>
	public string WorktreesDirectory => Path.Combine(CheckoutSafety.DataRoot, "worktrees", ProjectId.ToString("N")[..8]);

	/// <summary>The project's VibeSwarm folder (see <see cref="ProjectFiles"/>).</summary>
	public string FilesDirectory => ProjectFiles.GetFolder(ProjectId);
}

/// <summary>
/// Which folders hold code VibeSwarm must not run on the host. Kept in memory so the places that
/// start processes (providers, git, build commands) can look a folder up themselves, whoever
/// called them. The database is the source: it is read at startup, on every project change, and
/// again as each job starts.
/// </summary>
public static class CheckoutSafety
{
	private sealed record Entry(ProtectedCheckout Checkout, IReadOnlyList<string> RealRoots, bool Trusted);

	private static readonly ConcurrentDictionary<Guid, Entry> Entries = new();

	/// <summary>VibeSwarm's data folder, which holds worktrees and sandbox homes. Settable for tests.</summary>
	internal static string DataRoot { get; set; } = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "VibeSwarm");

	/// <param name="project">Loaded with its <see cref="Project.AdditionalRepositories"/>: one left out isn't protected.</param>
	public static void Set(Project project) =>
		Set(project.Id, project.WorkingPath, project.IsTrusted, project.AdditionalRepositories.Select(repository => repository.Path));

	public static void Set(Guid projectId, string? workingPath, bool trusted, IEnumerable<string>? otherRepositories = null)
	{
		if (projectId == Guid.Empty || string.IsNullOrWhiteSpace(workingPath))
		{
			return;
		}

		var checkout = new ProtectedCheckout(projectId, Normalize(workingPath))
		{
			OtherRoots = (otherRepositories ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Select(Normalize).ToList()
		};
		Entries[projectId] = new Entry(checkout, checkout.Roots.Select(RealPath).ToList(), trusted);
	}

	/// <summary>Forgets a deleted project and deletes its sandbox home and its VibeSwarm folder.</summary>
	public static void Forget(Guid projectId)
	{
		Entries.TryRemove(projectId, out _);
		var sandbox = Path.GetDirectoryName(new ProtectedCheckout(projectId, string.Empty).HomeDirectory)!;
		TryDelete(() => ProjectFiles.Delete(projectId));
		TryDelete(() =>
		{
			if (Directory.Exists(sandbox))
			{
				Directory.Delete(sandbox, recursive: true);
			}
		});

		static void TryDelete(Action delete)
		{
			try
			{
				delete();
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Package caches can hold read-only folders. What is left is out of every project's reach.
			}
		}
	}

	/// <summary>
	/// The protected checkout <paramref name="path"/> belongs to: one of the project's repositories,
	/// its VibeSwarm folder, one of its worktrees or a copy VibeSwarm made of it. Null for a trusted project, or a folder that is
	/// no project's. The innermost project wins, and a protected one wins over a trusted one that
	/// shares its folder.
	/// </summary>
	public static ProtectedCheckout? Find(string? path)
	{
		if (string.IsNullOrWhiteSpace(path) || Entries.IsEmpty)
		{
			return null;
		}

		return FindExact(Normalize(path)) ?? FindExact(RealPath(path));
	}

	/// <summary>
	/// A folder for VibeSwarm's own copy of a project's code. A protected project's copies stay
	/// where they are still recognised as its code; any other project's go to <paramref name="fallback"/>.
	/// </summary>
	public static string GetWorkPath(string checkout, string name, string fallback)
	{
		if (Find(checkout) is not { } found)
		{
			return fallback;
		}

		Directory.CreateDirectory(found.WorkDirectory);
		return Path.Combine(found.WorkDirectory, name);
	}

	/// <summary>
	/// Whether a link in a protected checkout leads <paramref name="path"/> out of
	/// <paramref name="folder"/>. VibeSwarm itself isn't in the sandbox, so before it reads or
	/// writes a file a job could have replaced, it checks where the path really goes.
	/// </summary>
	public static bool LeadsOutside(string path, string folder) =>
		(Find(folder) ?? Find(path)) != null && !IsInside(RealPath(path), RealPath(folder));

	/// <summary>Throws when <see cref="LeadsOutside"/>.</summary>
	public static void EnsureStaysInside(string path, string folder)
	{
		if (LeadsOutside(path, folder))
		{
			throw new IOException($"{path} is a link that leads out of the project, so VibeSwarm didn't use it. Delete the link, or mark the project as your own code.");
		}
	}

	internal static bool IsInside(string path, string root) =>
		string.Equals(path, root, StringComparison.Ordinal)
		|| path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

	internal static string RealPath(string path)
	{
		try
		{
			return ClaudeWorkspaceTrust.ResolveRealPath(Normalize(path));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
		{
			return Normalize(path);
		}
	}

	private static ProtectedCheckout? FindExact(string path)
	{
		Entry? best = null;
		var bestLength = -1;
		foreach (var entry in Entries.Values)
		{
			var length = MatchLength(entry, path);
			if (length > bestLength || (length == bestLength && length >= 0 && !entry.Trusted))
			{
				best = entry;
				bestLength = length;
			}
		}

		return best is { Trusted: false } ? best.Checkout : null;
	}

	private static int MatchLength(Entry entry, string path)
	{
		var checkout = entry.Checkout;
		return checkout.Roots.Concat(entry.RealRoots).Concat([checkout.WorkDirectory, checkout.WorktreesDirectory, checkout.FilesDirectory])
			.Where(root => IsInside(path, root))
			.Select(root => root.Length)
			.DefaultIfEmpty(-1)
			.Max();
	}

	private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
}

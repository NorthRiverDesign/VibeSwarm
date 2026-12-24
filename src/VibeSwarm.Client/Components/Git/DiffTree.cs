using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Client.Components.Git;

/// <summary>A folder of a <see cref="DiffTree"/>. One that only holds another folder is joined to it, as "src/App".</summary>
public sealed record DiffTreeFolder(
	string Path,
	string Name,
	IReadOnlyList<DiffTreeFolder> Folders,
	IReadOnlyList<DiffTreeFile> Files,
	IReadOnlyList<int> AllFiles,
	int Additions,
	int Deletions);

/// <param name="Index">Its position in the diff. A diff can hold one path twice, so the path doesn't identify it.</param>
public sealed record DiffTreeFile(int Index, string Name, DiffFile File);

/// <summary>A visible line of the tree: a folder or a file.</summary>
public readonly record struct DiffTreeRow(int Depth, DiffTreeFolder? Folder, DiffTreeFile? File);

/// <summary>The files of a diff arranged by folder, folders first and each level in alphabetical order.</summary>
public sealed class DiffTree
{
	/// <summary>How many rows a tree may start with. Folders start open only as deep as this allows.</summary>
	public const int StartingRows = 20;

	private readonly DiffTreeFolder _root;
	private readonly HashSet<string> _startsOpen = new(StringComparer.Ordinal);

	public DiffTree(IReadOnlyList<DiffFile> files)
	{
		_root = CreateFolder(string.Empty, string.Empty, files
			.Select((file, index) => (File: new DiffTreeFile(index, file.FileName, file), Segments: file.FileName.Split('/', StringSplitOptions.RemoveEmptyEntries)))
			.ToList(), 0);

		OpenLevelsThatFit();
	}

	/// <summary>Whether every folder starts open, so the whole diff can be seen at once.</summary>
	public bool StartsFullyOpen { get; private set; }

	public bool StartsOpen(DiffTreeFolder folder) => _startsOpen.Contains(folder.Path);

	/// <summary>The files to open when a diff is first shown: the top one, unless the diff is large enough that its overview comes first.</summary>
	public static HashSet<int> GetStartingFiles(IReadOnlyList<DiffFile> files)
	{
		var tree = new DiffTree(files);
		return tree.StartsFullyOpen && tree.GetRows(_ => true).FirstOrDefault(row => row.File != null).File is { } first
			? [first.Index]
			: [];
	}

	/// <summary>The lines to draw, top to bottom, leaving out what is inside a closed folder.</summary>
	public IEnumerable<DiffTreeRow> GetRows(Func<DiffTreeFolder, bool> isOpen) => GetRows(_root, 0, isOpen);

	/// <summary>The folders a file is in, outermost first.</summary>
	public IEnumerable<DiffTreeFolder> GetFoldersOf(int fileIndex)
	{
		var folder = _root;
		while ((folder = folder.Folders.FirstOrDefault(child => child.AllFiles.Contains(fileIndex))) != null)
		{
			yield return folder;
		}
	}

	private static IEnumerable<DiffTreeRow> GetRows(DiffTreeFolder parent, int depth, Func<DiffTreeFolder, bool> isOpen)
	{
		foreach (var folder in parent.Folders)
		{
			yield return new DiffTreeRow(depth, folder, null);
			if (isOpen(folder))
			{
				foreach (var row in GetRows(folder, depth + 1, isOpen))
				{
					yield return row;
				}
			}
		}

		foreach (var file in parent.Files)
		{
			yield return new DiffTreeRow(depth, null, file);
		}
	}

	private static DiffTreeFolder CreateFolder(string path, string name, List<(DiffTreeFile File, string[] Segments)> entries, int depth)
	{
		var files = entries
			.Where(entry => entry.Segments.Length <= depth + 1)
			.Select(entry => entry.Segments.Length == 0 ? entry.File : entry.File with { Name = entry.Segments[^1] })
			.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
			.ToList();
		var folders = entries
			.Where(entry => entry.Segments.Length > depth + 1)
			.GroupBy(entry => entry.Segments[depth], StringComparer.Ordinal)
			.OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
			.Select(group => CreateFolder(depth == 0 ? group.Key : $"{path}/{group.Key}", group.Key, group.ToList(), depth + 1))
			.ToList();

		if (depth > 0 && files.Count == 0 && folders.Count == 1)
		{
			return folders[0] with { Name = $"{name}/{folders[0].Name}" };
		}

		return new DiffTreeFolder(path, name, folders, files,
			entries.Select(entry => entry.File.Index).ToList(),
			entries.Sum(entry => entry.File.File.Additions),
			entries.Sum(entry => entry.File.File.Deletions));
	}

	// Whole levels at a time, so neighbouring folders start the same way.
	private void OpenLevelsThatFit()
	{
		var rows = _root.Folders.Count + _root.Files.Count;
		var level = _root.Folders;
		while (level.Count > 0)
		{
			rows += level.Sum(folder => folder.Folders.Count + folder.Files.Count);
			if (rows > StartingRows)
			{
				return;
			}

			_startsOpen.UnionWith(level.Select(folder => folder.Path));
			level = level.SelectMany(folder => folder.Folders).ToList();
		}

		StartsFullyOpen = true;
	}
}

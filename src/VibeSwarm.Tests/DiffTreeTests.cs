using VibeSwarm.Client.Components.Git;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

public sealed class DiffTreeTests
{
	[Fact]
	public void GetRows_ListsFoldersFirst_AndJoinsFoldersThatOnlyHoldAnother()
	{
		var tree = new DiffTree(CreateFiles("README.md", "src/App/Pages/Home.razor", "src/App/Pages/About.razor", "tests/Unit/HomeTests.cs", "tests/Setup.cs"));

		Assert.Equal(
			["0 src/App/Pages/", "1 About.razor", "1 Home.razor", "0 tests/", "1 Unit/", "2 HomeTests.cs", "1 Setup.cs", "0 README.md"],
			Describe(tree.GetRows(_ => true)));
	}

	[Fact]
	public void GetRows_LeavesOutWhatIsInAClosedFolder()
	{
		var tree = new DiffTree(CreateFiles("src/One.cs", "src/Nested/Two.cs", "README.md"));

		Assert.Equal(["0 src/", "0 README.md"], Describe(tree.GetRows(_ => false)));
	}

	[Fact]
	public void Folder_CountsEveryFileAndLineBelowIt()
	{
		var tree = new DiffTree(CreateFiles("src/One.cs", "src/Nested/Two.cs", "README.md"));

		var folder = tree.GetRows(_ => false).First().Folder!;

		Assert.Equal("src", folder.Path);
		Assert.Equal([0, 1], folder.AllFiles);
		Assert.Equal(4, folder.Additions);
		Assert.Equal(2, folder.Deletions);
	}

	[Fact]
	public void GetRows_KeepsBothEntries_WhenADiffHoldsAFileTwice()
	{
		var tree = new DiffTree(CreateFiles("src/One.cs", "src/One.cs"));

		Assert.Equal([0, 1], tree.GetRows(_ => true).Where(row => row.File != null).Select(row => row.File!.Index));
	}

	[Fact]
	public void SmallDiff_StartsFullyOpen_WithItsTopFile()
	{
		var files = CreateFiles("README.md", "src/One.cs", "src/Two.cs");
		var tree = new DiffTree(files);

		Assert.True(tree.StartsFullyOpen);
		Assert.Equal(4, tree.GetRows(tree.StartsOpen).Count());
		Assert.Equal([1], DiffTree.GetStartingFiles(files));
	}

	[Fact]
	public void LargeDiff_StartsWithOnlyTheLevelsThatFit()
	{
		var files = CreateFiles(Enumerable.Range(0, 300).Select(index => $"src/Area{index % 5}/File{index}.cs").ToArray());
		var tree = new DiffTree(files);

		Assert.False(tree.StartsFullyOpen);
		Assert.Equal(["0 src/", "1 Area0/", "1 Area1/", "1 Area2/", "1 Area3/", "1 Area4/"], Describe(tree.GetRows(tree.StartsOpen)));
		Assert.Empty(DiffTree.GetStartingFiles(files));
	}

	[Fact]
	public void GetFoldersOf_ListsTheFoldersAroundAFile()
	{
		var tree = new DiffTree(CreateFiles("src/App/Pages/Home.razor", "src/App/Program.cs", "README.md"));

		Assert.Equal(["src/App", "src/App/Pages"], tree.GetFoldersOf(0).Select(folder => folder.Path));
		Assert.Empty(tree.GetFoldersOf(2));
	}

	private static IEnumerable<string> Describe(IEnumerable<DiffTreeRow> rows)
		=> rows.Select(row => $"{row.Depth} {(row.Folder != null ? row.Folder.Name + "/" : row.File!.Name)}");

	private static List<DiffFile> CreateFiles(params string[] paths)
		=> paths.Select(path => new DiffFile { FileName = path, Additions = 2, Deletions = 1 }).ToList();
}

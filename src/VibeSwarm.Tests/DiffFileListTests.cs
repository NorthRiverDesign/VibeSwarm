using AngleSharp.Dom;
using Bunit;
using VibeSwarm.Client.Components.Git;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

public sealed class DiffFileListTests
{
	private static readonly string[] SmallDiff = ["src/App/One.cs", "src/App/Two.cs", "tests/OneTests.cs"];

	[Fact]
	public void LargeDiff_ShowsFolders_AndDrawsNoDiffUntilAFileOpens()
	{
		using var context = new BunitContext();
		var cut = Render(context, Enumerable.Range(0, 300).Select(index => $"src/Area{index % 5}/File{index}.cs").ToArray());

		Assert.Equal(6, cut.FindAll("button").Count);
		Assert.Contains("300 files", FindRow(cut, "src").TextContent);

		FindRow(cut, "src/Area2").Click();
		Assert.Equal(66, cut.FindAll("button").Count);
		Assert.Empty(cut.FindAll(".terminal-output"));

		FindRow(cut, "src/Area2/File2.cs").Click();
		Assert.Contains("text of src/Area2/File2.cs", Assert.Single(cut.FindAll(".terminal-output")).TextContent);
	}

	[Fact]
	public void ClosingAFolder_HidesItsFiles_AndClosesThem()
	{
		using var context = new BunitContext();
		var cut = Render(context, SmallDiff, 0, 2);

		FindRow(cut, "src/App").Click();

		Assert.Equal("false", FindRow(cut, "src/App").GetAttribute("aria-expanded"));
		Assert.Empty(cut.FindAll("button[title='src/App/One.cs']"));
		Assert.Equal([2], cut.Instance.Expanded);
	}

	[Fact]
	public void ClosingTheLastOpenFile_KeepsItsFolderOpen()
	{
		using var context = new BunitContext();
		var cut = Render(context, SmallDiff);
		FindRow(cut, "src/App").Click();

		cut.Render(parameters => parameters.Add(list => list.Expanded, [0]));
		Assert.Equal("true", FindRow(cut, "src/App").GetAttribute("aria-expanded"));

		FindRow(cut, "src/App/One.cs").Click();
		Assert.Empty(cut.Instance.Expanded);
		Assert.Equal("true", FindRow(cut, "src/App").GetAttribute("aria-expanded"));
	}

	[Fact]
	public void FolderChoices_OutliveAReload()
	{
		using var context = new BunitContext();
		var cut = Render(context, SmallDiff);
		FindRow(cut, "src/App").Click();

		cut.Render(parameters => parameters.Add(list => list.Files, CreateFiles([.. SmallDiff, "tests/TwoTests.cs"])));

		Assert.Equal("false", FindRow(cut, "src/App").GetAttribute("aria-expanded"));
		Assert.NotNull(FindRow(cut, "tests/TwoTests.cs"));
	}

	private static IRenderedComponent<DiffFileList> Render(BunitContext context, string[] paths, params int[] expanded)
	{
		IRenderedComponent<DiffFileList>? cut = null;
		cut = context.Render<DiffFileList>(parameters => parameters
			.Add(list => list.Files, CreateFiles(paths))
			.Add(list => list.Expanded, expanded.ToHashSet())
			.Add(list => list.ExpandedChanged, (HashSet<int> next) => cut!.Render(again => again.Add(list => list.Expanded, next))));
		return cut;
	}

	private static IElement FindRow(IRenderedComponent<DiffFileList> cut, string path) => cut.Find($"button[title='{path}']");

	private static List<DiffFile> CreateFiles(string[] paths)
		=> paths.Select(path => new DiffFile { FileName = path, Additions = 1, DiffContent = $"diff --git a/{path} b/{path}\n@@ -0,0 +1 @@\n+text of {path}" }).ToList();
}

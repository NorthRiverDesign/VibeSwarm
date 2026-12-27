using System.Text.RegularExpressions;

namespace VibeSwarm.Tests;

/// <summary>The README and docs/ link to each other and to files here; these catch a link left behind by a rename.</summary>
public partial class DocumentationTests
{
	private static readonly string RepositoryRoot = FindRepositoryRoot();

	private static IEnumerable<string> DocsPages() =>
		Directory.EnumerateFiles(Path.Combine(RepositoryRoot, "docs"), "*.md")
			.Select(file => $"docs/{Path.GetFileName(file)}")
			.Order(StringComparer.Ordinal);

	public static TheoryData<string> Pages() => new(["README.md", "CHANGELOG.md", .. DocsPages()]);

	[Theory]
	[MemberData(nameof(Pages))]
	public void LocalLinks_PointAtFilesAndHeadingsThatExist(string page)
	{
		var path = Path.Combine(RepositoryRoot, page);
		var broken = new List<string>();
		foreach (Match match in LocalLink().Matches(CodeBlock().Replace(File.ReadAllText(path), string.Empty)))
		{
			var target = match.Groups["file"].Value;
			var anchor = match.Groups["anchor"].Value;
			var file = target.Length == 0 ? path : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, target));
			if (!File.Exists(file) || (anchor.Length > 0 && !HeadingAnchors(file).Contains(anchor)))
			{
				broken.Add(match.Value);
			}
		}

		Assert.Empty(broken);
	}

	[Fact]
	public void Readme_LinksToEveryDocsPage()
	{
		var readme = File.ReadAllText(Path.Combine(RepositoryRoot, "README.md"));

		Assert.All(DocsPages(), page => Assert.Contains($"({page})", readme));
	}

	// GitHub's anchor for a heading: lowercase, punctuation dropped, spaces as hyphens.
	private static HashSet<string> HeadingAnchors(string file) =>
		Heading().Matches(CodeBlock().Replace(File.ReadAllText(file), string.Empty))
			.Select(match => Punctuation().Replace(match.Groups[1].Value.Trim().ToLowerInvariant(), string.Empty).Replace(' ', '-'))
			.ToHashSet(StringComparer.Ordinal);

	[GeneratedRegex(@"\]\((?!https?:|mailto:)(?<file>[^)#\s]*)(?:#(?<anchor>[^)\s]+))?\)")]
	private static partial Regex LocalLink();

	[GeneratedRegex(@"^```.*?^```", RegexOptions.Multiline | RegexOptions.Singleline)]
	private static partial Regex CodeBlock();

	[GeneratedRegex(@"^#{1,6} (.+?)\r?$", RegexOptions.Multiline)]
	private static partial Regex Heading();

	[GeneratedRegex(@"[^\p{L}\p{N} _-]")]
	private static partial Regex Punctuation();

	private static string FindRepositoryRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VibeSwarm.sln")))
		{
			directory = directory.Parent;
		}

		return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
	}
}

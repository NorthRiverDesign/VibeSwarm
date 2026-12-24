using System.Text.RegularExpressions;

namespace VibeSwarm.Tests;

/// <summary>
/// Pages compose components; only Components/Common/Primitives names the CSS framework's own
/// components. That is what keeps a change of framework to one folder.
/// </summary>
public sealed class UiPrimitivesTests
{
	private static readonly string[] PrimitivesFolder = ["Components", "Common", "Primitives"];

	/// <summary>Bootstrap's component classes. Layout, spacing and text utilities are not listed.</summary>
	private static readonly Regex ComponentClass = new(
		@"^(?:\w+:)?(?:btn(-\w+)*|badge(-\w+)*|alert(-\w+)*|card(-\w+)*|list-group(-\w+)*|menu(-item|-header|-divider|-panel|-scrollable)?"
		+ @"|form-(control|label|text|field|select)(-\w+)*|input-group(-\w+)*|check|radio|switch|nav|nav-(link|item|tabs|pills|underline)"
		+ @"|accordion(-\w+)*|spinner-\w+(-\w+)*|dialog(-\w+)*|breadcrumb(-\w+)*|pagination|page-(item|link)|progress(-\w+)*"
		+ @"|theme-\w+|toast(-\w+)*|bi|bi-[\w-]+)$",
		RegexOptions.Compiled);

	/// <summary>
	/// What is left outside the folder. Lower a number, or drop its line, when a file loses one.
	/// Raising one means a primitive is missing: add it, or a parameter to an existing one.
	/// </summary>
	private static readonly Dictionary<string, int> Allowed = new()
	{
		["Components/Common/DragDropList.razor"] = 2,
		["Components/Dashboard/DashboardMetricChart.razor"] = 2,
		["Shared/MainLayout.razor"] = 1,
		["Shared/SideNavLink.razor"] = 2,
		["Shared/ToastContainer.razor"] = 1,
	};

	[Fact]
	public void ComponentClasses_AreNamedOnlyByPrimitives()
	{
		var client = Path.Combine(GetRepositoryRoot(), "src", "VibeSwarm.Client");
		var found = new Dictionary<string, List<string>>();

		foreach (var file in Directory.EnumerateFiles(client, "*.razor", SearchOption.AllDirectories))
		{
			var path = Path.GetRelativePath(client, file).Replace(Path.DirectorySeparatorChar, '/');
			if (path.StartsWith("bin/", StringComparison.Ordinal) || path.StartsWith("obj/", StringComparison.Ordinal)
				|| path.StartsWith(string.Join('/', PrimitivesFolder), StringComparison.Ordinal))
			{
				continue;
			}

			var classes = ReadClasses(File.ReadAllText(file)).Where(name => ComponentClass.IsMatch(name)).ToList();
			if (classes.Count > 0)
			{
				found[path] = classes;
			}
		}

		var changed = found.Keys.Union(Allowed.Keys)
			.Where(path => (found.GetValueOrDefault(path)?.Count ?? 0) != Allowed.GetValueOrDefault(path))
			.Select(path => $"{path}: allowed {Allowed.GetValueOrDefault(path)}, found [{string.Join(' ', found.GetValueOrDefault(path) ?? [])}]");
		Assert.Empty(changed);
	}

	[Fact]
	public void ReadClasses_SeesIntoExpressionsAndComponentParameters()
	{
		var classes = ReadClasses("""<div class="d-flex @(on ? "btn-solid" : "x") card"><Foo Class="@($"badge {(on ? "a" : "")}")" title="alert" />""").ToList();

		Assert.Contains("btn-solid", classes);
		Assert.Contains("card", classes);
		Assert.Contains("badge", classes);
		Assert.DoesNotContain("alert", classes);
	}

	/// <summary>Every word of every class attribute, including those inside its C# expressions.</summary>
	private static IEnumerable<string> ReadClasses(string markup)
	{
		foreach (Match start in Regex.Matches(markup, @"\b\w*[cC]lass=""", RegexOptions.None))
		{
			var end = start.Index + start.Length;
			var depth = 0;
			while (end < markup.Length && (depth > 0 || markup[end] != '"'))
			{
				depth += markup[end] switch { '(' => 1, ')' => -1, _ => 0 };
				end++;
			}

			var value = markup[(start.Index + start.Length)..end];
			foreach (var name in Regex.Split(value, @"[\s""()?:{}$@]+(?<!\w:)").Where(name => name.Length > 0))
			{
				yield return name;
			}
		}
	}

	private static string GetRepositoryRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VibeSwarm.sln")))
		{
			directory = directory.Parent;
		}

		return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find the repository root.");
	}
}

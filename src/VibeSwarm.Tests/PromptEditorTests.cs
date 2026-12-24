using Bunit;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;

namespace VibeSwarm.Tests;

public sealed class PromptEditorTests : IDisposable
{
	private readonly BunitContext _context = new();
	private string _value = string.Empty;

	public void Dispose() => _context.Dispose();

	[Fact]
	public void EmptyPrompt_StartsWithASummaryAndAnObjective()
	{
		var cut = Render(string.Empty);

		Assert.Equal(["Summary", "Objective"], Labels(cut));
		Field(cut, "summary").Input("Tidy the app");
		Assert.Equal("<summary>Tidy the app</summary>", _value);
		Assert.Equal("31/20,000 characters", cut.Find("#promptLength").TextContent);
	}

	[Fact]
	public void AddedSections_GoWhereTheyBelong_AndOnlyObjectivesRepeat()
	{
		var cut = Render("<summary>Tidy the app</summary>\n<objective>One</objective>");

		Click(cut, "Add Objective");
		cut.FindAll("textarea")[^1].Input("Two");
		Click(cut, "Add Context");
		Field(cut, "context").Input("A small shop");

		Assert.Equal(["Summary", "Context", "Objective 1", "Objective 2"], Labels(cut));
		Assert.Equal("<summary>Tidy the app</summary>\n<context>A small shop</context>\n<objective>One</objective>\n<objective>Two</objective>", _value);
		Assert.Empty(cut.FindAll("button[aria-label='Add Context']"));
		Assert.Single(cut.FindAll("button[aria-label='Add Objective']"));
	}

	[Fact]
	public void RemovedSection_CanBeBroughtBackInPlace()
	{
		const string prompt = "<summary>Tidy the app</summary>\n<objective>One</objective>\n<objective>Two</objective>";
		var cut = Render(prompt);

		Click(cut, "Remove Objective 1");
		Assert.Equal("<summary>Tidy the app</summary>\n<objective>Two</objective>", _value);

		cut.FindAll("button").Single(button => button.TextContent.Contains("Undo remove")).Click();
		Assert.Equal(prompt, _value);
	}

	[Fact]
	public void PlainPrompt_OpensAsRawText_AndBecomesTheSummaryWhenSwitched()
	{
		var cut = Render("Update the dependencies.");
		Assert.Equal("Update the dependencies.", cut.Find("#prompt").GetAttribute("value"));

		Switch(cut, "XML");
		Assert.Equal("<summary>Update the dependencies.</summary>", _value);

		// Nothing was edited, so going back returns the prompt as it was.
		Switch(cut, "Raw text");
		Assert.Equal("Update the dependencies.", _value);

		Switch(cut, "XML");
		Field(cut, "objective").Input("Read the migration guides");
		Switch(cut, "Raw text");
		Assert.Equal("<summary>Update the dependencies.</summary>\n<objective>Read the migration guides</objective>", cut.Find("#prompt").GetAttribute("value"));
	}

	[Fact]
	public void TagsTheEditorDoesNotOffer_AreKept()
	{
		var cut = Render("<notes>Ask first</notes>\n<summary>Tidy the app</summary>");

		Assert.Equal(["notes", "Summary"], Labels(cut));
		Field(cut, "summary").Input("Tidy it");
		Assert.Equal("<notes>Ask first</notes>\n<summary>Tidy it</summary>", _value);
	}

	[Fact]
	public void PromptReplacedFromOutside_IsReadAgain()
	{
		var cut = Render("<summary>Tidy the app</summary>");

		cut.Render(parameters => parameters.Add(editor => editor.Value, "Plain words"));

		Assert.Equal("Plain words", cut.Find("#prompt").GetAttribute("value"));
	}

	private IRenderedComponent<PromptEditor> Render(string value)
	{
		_value = value;
		IRenderedComponent<PromptEditor>? cut = null;
		cut = _context.Render<PromptEditor>(parameters => parameters
			.Add(editor => editor.Id, "prompt")
			.Add(editor => editor.Value, value)
			.Add(editor => editor.ValueChanged, changed =>
			{
				_value = changed;
				cut!.Render(update => update.Add(editor => editor.Value, changed));
			}));
		return cut;
	}

	private static List<string> Labels(IRenderedComponent<PromptEditor> cut)
		=> cut.FindAll("label.small").Select(label => label.TextContent).ToList();

	private static AngleSharp.Dom.IElement Field(IRenderedComponent<PromptEditor> cut, string tag)
		=> cut.Find($"textarea[id^='prompt-{tag}']");

	private static void Click(IRenderedComponent<PromptEditor> cut, string label) => cut.Find($"button[aria-label='{label}']").Click();

	private static void Switch(IRenderedComponent<PromptEditor> cut, string format)
		=> cut.FindAll("[aria-label='Prompt format'] button").Single(button => button.TextContent == format).Click();
}

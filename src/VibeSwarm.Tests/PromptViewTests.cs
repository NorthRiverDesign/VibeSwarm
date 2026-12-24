using Bunit;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;

namespace VibeSwarm.Tests;

public sealed class PromptViewTests : IDisposable
{
	private readonly BunitContext _context = new();

	public void Dispose() => _context.Dispose();

	[Fact]
	public void TaggedPrompt_ShowsLabelledSections_WithItsObjectivesAsOneList()
	{
		var cut = Render("<summary>Check the forms.</summary>\n<objective>Keep a < b</objective>\n<Objective>Make the <b>Save</b> button bigger</Objective>\n<house_rules>- One\n- Two</house_rules>");

		Assert.Equal(["summary", "objectives", "house_rules"], Labels(cut));
		Assert.Equal(["Keep a < b", "Make the <b>Save</b> button bigger"], cut.FindAll("ol > li").Select(item => item.TextContent));
		Assert.Contains("- One\n- Two", cut.Find("div").TextContent);
		Assert.DoesNotContain("<summary>", cut.Find("div").TextContent);
	}

	[Fact]
	public void SectionsKeepTheirOrder_SoOnlyNeighboursAreJoined()
	{
		var cut = Render("<objective>One</objective>\n<context>A shop</context>\n<objective>Two</objective>");

		Assert.Equal(["objective", "context", "objective"], Labels(cut));
		Assert.Empty(cut.FindAll("ol"));
	}

	[Theory]
	[InlineData("Update the dependencies.\n\n- Read the changelogs")]
	[InlineData("<summary>Tidy the app</summary>\nand keep the tests green")]
	[InlineData("<objectives>\n<objective>One</objective>\n</objectives>")]
	public void PromptTheEditorOpensAsRawText_ShowsAsWritten(string prompt)
	{
		var cut = Render(prompt);

		Assert.Equal(prompt, cut.Find("div.white-space-pre-wrap").TextContent);
		Assert.Empty(Labels(cut));
	}

	private IRenderedComponent<PromptView> Render(string prompt)
		=> _context.Render<PromptView>(parameters => parameters.Add(component => component.Text, prompt));

	private static IEnumerable<string> Labels(IRenderedComponent<PromptView> cut)
		=> cut.FindAll(".text-eyebrow").Select(label => label.TextContent);
}

using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Tests;

public sealed class StructuredPromptTests
{
	private const string Tagged = "<summary>Check the forms on a phone.</summary>\n<objective>Label every field</objective>\n<objective>Keep a < b as written</objective>";

	[Fact]
	public void TaggedPrompt_ReadsAndWritesBackUnchanged()
	{
		var sections = StructuredPrompt.Parse(Tagged);

		Assert.Equal(["summary", "objective", "objective"], sections.Select(section => section.Tag));
		Assert.Equal(Tagged, StructuredPrompt.Build(sections));
		Assert.True(StructuredPrompt.IsStructured(Tagged));
	}

	[Fact]
	public void Build_LeavesOutEmptySections_AndGivesLongTextItsOwnLines()
	{
		var prompt = StructuredPrompt.Build(
		[
			new PromptSection("summary", "  Tidy the app  "),
			new PromptSection("goal", " "),
			new PromptSection("context", "- One\n- Two")
		]);

		Assert.Equal("<summary>Tidy the app</summary>\n<context>\n- One\n- Two\n</context>", prompt);
		Assert.Equal(string.Empty, StructuredPrompt.Build([new PromptSection("summary", "")]));
	}

	[Theory]
	[InlineData("Update the dependencies.")]
	[InlineData("Make the <b>Save</b> button bigger")]
	[InlineData("<summary>Tidy the app</summary>\nand keep the tests green")]
	[InlineData("<summary>Never closed")]
	[InlineData("<objectives>\n<objective>One</objective>\n</objectives>")]
	[InlineData("")]
	public void PromptThatIsNotAFlatListOfTags_IsNotStructured(string prompt)
		=> Assert.False(StructuredPrompt.IsStructured(prompt));

	[Fact]
	public void TagMentionedInsideItsOwnSection_StaysInTheText()
	{
		const string prompt = "<objective>Wrap it in <objective>x</objective> tags</objective>";

		var section = Assert.Single(StructuredPrompt.Parse(prompt));

		Assert.Equal("Wrap it in <objective>x</objective> tags", section.Text);
		Assert.Equal(prompt, StructuredPrompt.Build([section]));
	}

	[Theory]
	[InlineData(Tagged, "Check the forms on a phone.")]
	[InlineData("<context>A shop</context>\n<goal>Faster checkout</goal>", "Faster checkout")]
	[InlineData("<objective>Label every field</objective>", "Label every field")]
	[InlineData("<task>\n<summary>Tidy the app</summary>\n</task>", "Tidy the app")]
	[InlineData("Fix it.\n<objective>One</objective>", "Fix it.\n<objective>One</objective>")]
	public void Headline_NamesTheTaskWithoutItsTags(string prompt, string headline)
		=> Assert.Equal(headline, StructuredPrompt.GetHeadline(prompt));

	[Fact]
	public void JobTitleAndCommitSubject_ComeFromTheSummary()
	{
		Assert.Equal("Check the forms on a phone.", JobTitleHelper.BuildSafeJobTitle(null, Tagged));
		Assert.Equal("Check the forms on a phone", JobSummaryGenerator.BuildCommitSubject(null, null, Tagged));
	}

	[Fact]
	public void TitleFollowsThePrompt_WhetherItWasTakenWithOrWithoutTags()
	{
		Assert.True(JobTitleHelper.ShouldSyncTitleWithGoalPrompt("Check the forms on a phone.", Tagged));
		// How jobs created before titles left the tags out are stored.
		Assert.True(JobTitleHelper.ShouldSyncTitleWithGoalPrompt(Tagged, Tagged));
		Assert.False(JobTitleHelper.ShouldSyncTitleWithGoalPrompt("My own title", Tagged));
	}
}

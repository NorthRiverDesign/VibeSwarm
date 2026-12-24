using Bunit;
using Microsoft.AspNetCore.Components.Web;
using VibeSwarm.Client.Components.Common.Primitives;

namespace VibeSwarm.Tests;

public sealed class ButtonTests : BunitContext
{
	[Fact]
	public void Loading_ShowsASpinnerAndTheLoadingText_AndDisables()
	{
		var button = Render<Button>(p => p
			.Add(b => b.Type, "submit")
			.AddUnmatched("form", "create-job-form")
			.Add(b => b.Tone, Tone.Primary)
			.Add(b => b.Icon, "plus-lg")
			.Add(b => b.Text, "Create Job")
			.Add(b => b.LoadingText, "Creating...")
			.Add(b => b.IsLoading, true)).Find("button");

		Assert.Equal("submit", button.GetAttribute("type"));
		Assert.Equal("create-job-form", button.GetAttribute("form"));
		Assert.True(button.HasAttribute("disabled"));
		Assert.Contains("theme-primary", button.ClassList);
		Assert.Equal("Creating...", button.TextContent.Trim());
		Assert.NotNull(button.QuerySelector(".spinner-border"));
		Assert.Null(button.QuerySelector("i"));
	}

	[Fact]
	public void Defaults_AreAQuietSolidButtonThatNeverSubmits()
	{
		var button = Render<Button>(p => p.Add(b => b.Text, "Cancel")).Find("button");

		Assert.Equal("button", button.GetAttribute("type"));
		Assert.Equal("btn-solid theme-secondary", button.ClassName);
		Assert.False(button.HasAttribute("disabled"));
		Assert.False(button.HasAttribute("aria-pressed"));
	}

	[Fact]
	public void Link_TakesItsToneAsTextColour()
	{
		var button = Render<Button>(p => p
			.Add(b => b.Variant, ButtonVariant.Link)
			.Add(b => b.Tone, Tone.Danger)
			.Add(b => b.Text, "Delete")).Find("button");

		Assert.Contains("fg-danger", button.ClassList);
		Assert.DoesNotContain("theme-danger", button.ClassList);
	}

	[Fact]
	public void Selected_MarksOneOfAGroupsChoices()
	{
		var chosen = Render<Button>(p => p.Add(b => b.Selected, true)).Find("button");
		var other = Render<Button>(p => p.Add(b => b.Selected, false)).Find("button");

		Assert.Equal("true", chosen.GetAttribute("aria-pressed"));
		Assert.Contains("theme-primary", chosen.ClassList);
		Assert.Equal("false", other.GetAttribute("aria-pressed"));
		Assert.Contains("theme-secondary", other.ClassList);
	}

	[Fact]
	public void Href_RendersALink_AndFor_RendersALabel()
	{
		Assert.Equal("/jobs", Render<Button>(p => p.Add(b => b.Href, "/jobs")).Find("a").GetAttribute("href"));
		Assert.Equal("file", Render<Button>(p => p.Add(b => b.For, "file")).Find("label").GetAttribute("for"));
	}

	[Fact]
	public void MenuButton_IsAButtonThatOpensTheMenuBesideIt()
	{
		var button = Render<MenuButton>(p => p
			.Add(b => b.Icon, "three-dots")
			.Add(b => b.StaysOpen, true)
			.AddUnmatched("title", "Options")).Find("button");

		Assert.Equal("menu", button.GetAttribute("data-bs-toggle"));
		Assert.Equal("bottom-end", button.GetAttribute("data-bs-placement"));
		Assert.Equal("outside", button.GetAttribute("data-bs-auto-close"));
		Assert.Equal("false", button.GetAttribute("aria-expanded"));
		Assert.Equal("Options", button.GetAttribute("title"));
		Assert.False(button.HasAttribute("data-bs-display"));
	}

	[Fact]
	public void Click_ReachesTheHandler()
	{
		var presses = 0;
		var cut = Render<Button>(p => p.Add(b => b.OnClick, (MouseEventArgs _) => presses++));

		cut.Find("button").Click();

		Assert.Equal(1, presses);
	}

	[Fact]
	public void Script_ReachesThePageAsAPlainHandler()
	{
		using var context = new BunitContext();
		var button = context.Render<Button>(parameters => parameters
			.Add(component => component.Script, "vibeSwarmLiveOutput.jumpToLatest(this)")
			.AddUnmatched("hidden", true)).Find("button");

		Assert.Equal("vibeSwarmLiveOutput.jumpToLatest(this)", button.GetAttribute("onclick"));
		Assert.True(button.HasAttribute("hidden"));
	}
}

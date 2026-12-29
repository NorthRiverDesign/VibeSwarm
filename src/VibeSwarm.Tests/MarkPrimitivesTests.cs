using Bunit;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Shared.Providers;

namespace VibeSwarm.Tests;

public sealed class MarkPrimitivesTests
{
	[Fact]
	public void ProjectMark_CarriesADotOnlyWhenItHasSomethingToSay()
	{
		using var context = new BunitContext();

		var quiet = context.Render<ProjectMark>(parameters => parameters.Add(mark => mark.Name, "Ledger API"));
		Assert.Equal("LA", quiet.Find(".app-project-mark").TextContent);
		Assert.Empty(quiet.FindAll(".vs-marked-dot"));

		var running = context.Render<ProjectMark>(parameters => parameters
			.Add(mark => mark.Name, "Ledger API")
			.Add(mark => mark.Status, Tone.Success)
			.Add(mark => mark.Live, true));
		var dot = running.Find(".vs-marked-dot");
		Assert.Contains("bg-data-success", dot.ClassName);
		Assert.Contains("vs-marked-live", dot.ClassName);
		// The same project keeps its colour whatever its state.
		Assert.Equal(quiet.Find(".app-project-mark").ClassName, running.Find(".app-project-mark").ClassName);
	}

	[Fact]
	public void MarkStack_ShowsTheFirstFewAndCountsTheRest()
	{
		using var context = new BunitContext();

		var cut = context.Render<MarkStack>(parameters => parameters
			.Add(stack => stack.Names, ["Alpha", "Beta", "Gamma", "Delta"])
			.Add(stack => stack.Most, 3));

		Assert.Equal(["AL", "BE", "GA"], cut.FindAll(".app-project-mark").Select(mark => mark.TextContent));
		Assert.Contains("+1", cut.Markup);
	}

	[Fact]
	public void ProviderMark_GreysAProviderThatIsOff()
	{
		using var context = new BunitContext();

		var on = context.Render<ProviderMark>(parameters => parameters.Add(mark => mark.Type, ProviderType.Claude));
		var off = context.Render<ProviderMark>(parameters => parameters
			.Add(mark => mark.Type, ProviderType.Claude)
			.Add(mark => mark.IsOff, true));

		Assert.DoesNotContain("vs-mark-off", on.Markup);
		Assert.Contains("vs-mark-off", off.Markup);
		Assert.NotNull(off.Find(".bi-robot"));
	}

	[Fact]
	public void Sparkline_KeepsTheNewestReadingAtTheRightEdge()
	{
		using var context = new BunitContext();

		var cut = context.Render<Sparkline>(parameters => parameters
			.Add(line => line.Values, [20, 50, 140])
			.Add(line => line.Capacity, 5));

		// Five readings fit, three are known, and one over the top is drawn at the top.
		Assert.Equal("M2 80 L3 50 L4 0", cut.Find(".vs-sparkline-line").GetAttribute("d"));
		Assert.Contains("bottom: 100%", cut.Find(".vs-sparkline-dot").GetAttribute("style"));

		// One reading is a point, not a line.
		cut.Render(parameters => parameters.Add(line => line.Values, [20]));
		Assert.Empty(cut.FindAll("svg"));
		Assert.Contains("bottom: 20%", cut.Find(".vs-sparkline-dot").GetAttribute("style"));
	}
}

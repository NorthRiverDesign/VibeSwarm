using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using VibeSwarm.Client.Components.Dashboard;
using VibeSwarm.Client.Models;

namespace VibeSwarm.Tests;

public sealed class DashboardMetricChartTests
{
	private static List<DashboardChartPoint> Days(params double[] values) => values
		.Select((value, index) => new DashboardChartPoint
		{
			Label = $"Day {index + 1}",
			Value = value,
			ValueText = value.ToString("0"),
			ValueLabel = $"{value:0} completed jobs"
		})
		.ToList();

	private static IRenderedComponent<DashboardMetricChart> RenderChart(BunitContext context, IReadOnlyList<DashboardChartPoint> points) =>
		context.Render<DashboardMetricChart>(parameters => parameters
			.Add(component => component.Title, "Completed Jobs")
			.Add(component => component.PrimaryName, "completed")
			.Add(component => component.Points, points)
			.Add(component => component.UseIntegerYAxisTicks, true)
			.Add(component => component.YAxisLabelFormatter, value => value.ToString("0")));

	private static string[] Ticks(IRenderedComponent<DashboardMetricChart> cut) =>
		cut.FindAll(".vs-chart-axis > span").Select(tick => tick.TextContent).ToArray();

	[Fact]
	public void EveryRange_FitsThePanelWithoutScrolling()
	{
		using var context = new BunitContext();

		var cut = RenderChart(context, Days(Enumerable.Range(1, 30).Select(day => (double)day).ToArray()));

		Assert.Equal(30, cut.FindAll(".vs-chart-slot").Count);
		Assert.Contains("--vs-chart-count: 30", cut.Find(".vs-chart").GetAttribute("style"));
		Assert.DoesNotContain("overflow-", cut.Markup);

		// Thirty names would run into each other: a few are kept, always with the newest.
		var labels = cut.FindAll(".vs-chart-labels > span").Select(label => label.TextContent).ToList();
		Assert.Equal(30, labels.Count);
		Assert.InRange(labels.Count(label => label.Length > 0), 4, 7);
		Assert.Equal("Day 30", labels[^1]);
	}

	[Fact]
	public void NothingToShow_SaysSoInsteadOfDrawingAnEmptyPlot()
	{
		using var context = new BunitContext();

		var cut = context.Render<DashboardMetricChart>(parameters => parameters
			.Add(component => component.EmptyTitle, "No completed jobs yet")
			.Add(component => component.Points, Days(0, 0)));

		Assert.Contains("No completed jobs yet", cut.Markup);
		Assert.Empty(cut.FindAll(".vs-chart-slot"));
	}

	[Fact]
	public void AMouse_ReadsTheColumnItIsOver_AndLeavesNothingBehind()
	{
		using var context = new BunitContext();
		var cut = RenderChart(context, Days(3, 6, 9));

		Assert.Empty(cut.FindAll(".vs-chart-tip"));

		cut.FindAll(".vs-chart-slot")[1].PointerEnter(new PointerEventArgs { PointerType = "mouse" });

		var tip = cut.Find(".vs-chart-tip");
		Assert.Contains("Day 2", tip.TextContent);
		Assert.Contains("6 completed", tip.TextContent);
		Assert.Equal("Day 2: 6 completed jobs", cut.Find(".vs-chart-slot.is-active").GetAttribute("aria-label"));

		cut.Find(".vs-chart-plot").PointerLeave(new PointerEventArgs { PointerType = "mouse" });

		Assert.Empty(cut.FindAll(".vs-chart-tip"));
	}

	[Fact]
	public void AClick_KeepsAColumnUntilTheNextOne()
	{
		using var context = new BunitContext();
		var cut = RenderChart(context, Days(3, 6, 9));

		cut.FindAll(".vs-chart-slot")[0].Click();
		cut.Find(".vs-chart-plot").PointerLeave(new PointerEventArgs { PointerType = "mouse" });

		Assert.Equal("true", cut.FindAll(".vs-chart-slot")[0].GetAttribute("aria-pressed"));
		Assert.Contains("3 completed", cut.Find(".vs-chart-tip").TextContent);

		cut.FindAll(".vs-chart-slot")[0].Click();

		Assert.Empty(cut.FindAll(".vs-chart-tip"));
	}

	[Fact]
	public void AFinger_PinsTheColumnItSlidesTo()
	{
		using var context = new BunitContext();
		var cut = RenderChart(context, Days(3, 6, 9));

		// The browser sends a click after the tap; it must not undo the tap.
		cut.FindAll(".vs-chart-slot")[0].PointerEnter(new PointerEventArgs { PointerType = "touch" });
		cut.FindAll(".vs-chart-slot")[0].Click();
		Assert.Contains("3 completed", cut.Find(".vs-chart-tip").TextContent);

		cut.FindAll(".vs-chart-slot")[2].PointerEnter(new PointerEventArgs { PointerType = "touch" });
		cut.Find(".vs-chart-plot").PointerLeave(new PointerEventArgs { PointerType = "touch" });

		Assert.Contains("9 completed", cut.Find(".vs-chart-tip").TextContent);

		// The slide ended without a click, and a tap on the pinned column still lets go of it.
		cut.FindAll(".vs-chart-slot")[2].PointerEnter(new PointerEventArgs { PointerType = "touch" });
		cut.FindAll(".vs-chart-slot")[2].Click();
		Assert.Empty(cut.FindAll(".vs-chart-tip"));
	}

	[Fact]
	public void TheKeyboard_StopsOnceAndMovesWithTheArrows()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var cut = RenderChart(context, Days(3, 6, 9));

		Assert.Equal("Day 3: 9 completed jobs", Assert.Single(cut.FindAll(".vs-chart-slot[tabindex='0']")).GetAttribute("aria-label"));

		cut.FindAll(".vs-chart-slot")[2].Focus();
		Assert.Contains("9 completed", cut.Find(".vs-chart-tip").TextContent);

		cut.FindAll(".vs-chart-slot")[2].KeyDown("ArrowLeft");
		Assert.Single(context.JSInterop.Invocations, call => call.Identifier == "Blazor._internal.domWrapper.focus");
	}

	[Fact]
	public void AnotherMetric_MovesTheSameBars()
	{
		using var context = new BunitContext();
		var cut = RenderChart(context, Days(3, 6, 9));

		cut.FindAll(".vs-chart-slot")[1].Click();
		cut.Render(parameters => parameters
			.Add(component => component.Points, Days(30, 60, 90))
			.Add(component => component.PrimaryName, "tokens"));

		// The column picked is still the same day, now read in the other metric.
		Assert.Contains("60 tokens", cut.Find(".vs-chart-tip").TextContent);
		Assert.Equal(["90", "60", "30", "0"], Ticks(cut));

		cut.Render(parameters => parameters.Add(component => component.Points, Days(1, 2, 3, 4)));

		Assert.Empty(cut.FindAll(".vs-chart-tip"));
	}

	[Fact]
	public void TwoSeries_StackAndAreBothNamed()
	{
		using var context = new BunitContext();
		var points = new[]
		{
			new DashboardChartPoint { Label = "Mon", Value = 6, ValueText = "6", SecondaryValue = 3, SecondaryValueText = "3" }
		};

		var cut = context.Render<DashboardMetricChart>(parameters => parameters
			.Add(component => component.Points, points)
			.Add(component => component.PrimaryName, "completed")
			.Add(component => component.SecondaryName, "failed")
			.Add(component => component.UseIntegerYAxisTicks, true));

		var bars = cut.FindAll(".vs-chart-bar");
		Assert.Contains("66.667%", bars[0].GetAttribute("style"));
		Assert.Contains("33.333%", bars[1].GetAttribute("style"));

		cut.Find(".vs-chart-slot").Click();
		var tip = cut.Find(".vs-chart-tip").TextContent;
		Assert.Contains("6 completed", tip);
		Assert.Contains("3 failed", tip);
	}

	[Fact]
	public void AReferenceLevel_IsDrawnAtItsHeightWithItsNumber()
	{
		using var context = new BunitContext();

		var cut = context.Render<DashboardMetricChart>(parameters => parameters
			.Add(component => component.Points, Days(61, 47, 22))
			.Add(component => component.ReferenceValue, 37.5)
			.Add(component => component.ReferenceLabel, "Average 38m")
			.Add(component => component.YAxisLabelFormatter, value => value.ToString("0")));

		// 61 rounds up to a scale of 75, not to 150.
		Assert.Equal(["75", "50", "25", "0"], Ticks(cut));

		var reference = cut.Find(".vs-chart-reference");
		Assert.Contains("bottom: 50%", reference.GetAttribute("style"));
		Assert.Equal("Average 38m", reference.TextContent);
	}

	[Fact]
	public void AUnitThatIsNotRoundInTens_UsesItsOwnSteps()
	{
		using var context = new BunitContext();

		var cut = context.Render<DashboardMetricChart>(parameters => parameters
			.Add(component => component.Points, Days(2000, 1200))
			.Add(component => component.YAxisSteps, [300, 600, 900, 1800])
			.Add(component => component.YAxisLabelFormatter, value => $"{value / 60:0}m"));

		Assert.Equal(["45m", "30m", "15m", "0m"], Ticks(cut));
	}
}

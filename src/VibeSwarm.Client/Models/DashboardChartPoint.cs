namespace VibeSwarm.Client.Models;

/// <summary>One column of a <c>DashboardMetricChart</c>.</summary>
public sealed class DashboardChartPoint
{
	/// <summary>Names the column under the axis, where room is short: "Tue", "12/5".</summary>
	public string Label { get; init; } = string.Empty;

	/// <summary>Names it in full above its values: "Tuesday, December 5".</summary>
	public string? Heading { get; init; }

	public double Value { get; init; }

	/// <summary>A second series stacked on top of <see cref="Value"/>, such as failed jobs above completed ones.</summary>
	public double SecondaryValue { get; init; }

	public double Total => Value + SecondaryValue;

	/// <summary><see cref="Value"/> as the reader sees it, such as "32m". The number itself when unset.</summary>
	public string? ValueText { get; init; }

	public string? SecondaryValueText { get; init; }

	/// <summary>The whole column in words, for screen readers.</summary>
	public string ValueLabel { get; init; } = string.Empty;
}

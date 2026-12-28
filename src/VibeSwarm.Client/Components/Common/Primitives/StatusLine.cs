namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// One quiet line of short facts under a page's title. Each child is one fact, and a dot stands
/// between two of them; where the line wraps, the next one starts without a dot.
/// </summary>
public sealed class StatusLine : UiElement
{
	protected override string DefaultTag => "p";

	protected override string? CssClass => Ui.Classes("vs-status-line d-flex flex-wrap align-items-center row-gap-1 small fg-1 mb-0", Class);
}

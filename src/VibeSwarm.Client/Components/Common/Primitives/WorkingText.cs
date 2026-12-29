using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// Words that shimmer while they are still true: what an agent is doing right now. Take it away,
/// or swap it for plain text, the moment the work stops.
/// </summary>
public sealed class WorkingText : UiElement
{
	/// <summary>Cuts the text off with an ellipsis instead of wrapping.</summary>
	[Parameter]
	public bool Truncate { get; set; }

	protected override string DefaultTag => "span";

	protected override string? CssClass => Ui.Classes("vs-working", Truncate ? "text-truncate" : null, Class);
}

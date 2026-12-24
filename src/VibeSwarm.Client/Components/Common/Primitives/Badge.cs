using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>A short label on a filled pill.</summary>
public sealed class Badge : UiElement
{
	[Parameter]
	public Tone Tone { get; set; }

	/// <summary>A tint instead of a solid fill, for a label that shouldn't shout.</summary>
	[Parameter]
	public bool Subtle { get; set; }

	/// <summary>A grey pill whose tone colours only the text, for a count at the end of a row.</summary>
	[Parameter]
	public bool Quiet { get; set; }

	[Parameter]
	public bool Pill { get; set; }

	protected override string DefaultTag => "span";

	protected override string? CssClass =>
		Quiet
			? Ui.Classes("badge rounded-pill bg-2 fw-normal", Ui.Text(Tone), Class)
			: Ui.Classes("badge", Subtle ? "badge-subtle" : null, Ui.Theme(Tone), Pill ? "rounded-pill" : null, Class);
}

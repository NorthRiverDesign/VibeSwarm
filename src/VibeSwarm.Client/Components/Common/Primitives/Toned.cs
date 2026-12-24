using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>Text in a tone at the size of whatever surrounds it. <see cref="Note"/> is the small one.</summary>
public sealed class Toned : UiElement
{
	[Parameter]
	public Tone Tone { get; set; }

	[Parameter]
	public bool Strong { get; set; }

	/// <summary>Cuts the text off with an ellipsis instead of wrapping.</summary>
	[Parameter]
	public bool Truncate { get; set; }

	protected override string DefaultTag => "span";

	protected override string? CssClass => Ui.Classes(
		Ui.Text(Tone), Strong ? "fw-semibold" : null, Truncate ? "text-truncate" : null, Class);
}

using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>Small text beside or under something more important: a second line, a status, an error.</summary>
public sealed class Note : UiElement
{
	[Parameter]
	public Tone Tone { get; set; } = Tone.Muted;

	[Parameter]
	public bool Strong { get; set; }

	/// <summary>Cuts the text off with an ellipsis instead of wrapping.</summary>
	[Parameter]
	public bool Truncate { get; set; }

	/// <summary>Breaks inside long words, paths and URLs.</summary>
	[Parameter]
	public bool Break { get; set; }

	/// <summary>The code typeface, for paths, branches and commits.</summary>
	[Parameter]
	public bool Mono { get; set; }

	protected override string DefaultTag => "span";

	protected override string? CssClass => Ui.Classes(
		"small",
		Ui.Text(Tone),
		Strong ? "fw-semibold" : null,
		Truncate ? "text-truncate" : null,
		Break ? "text-break" : null,
		Mono ? "font-monospace" : null,
		Class);
}

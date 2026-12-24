using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>Children one below another with even gaps. Pages and sections are stacks.</summary>
public sealed class Stack : UiElement
{
	[Parameter]
	public Space Gap { get; set; }

	[Parameter]
	public Align Align { get; set; }

	[Parameter]
	public Justify Justify { get; set; }

	protected override string? CssClass =>
		Ui.Classes("d-flex flex-column", Ui.Align(Align), Ui.Justify(Justify), Ui.Gap(Gap), Class);
}

/// <summary>Children side by side with even gaps, centred on one line unless told otherwise.</summary>
public sealed class Inline : UiElement
{
	[Parameter]
	public Space Gap { get; set; }

	[Parameter]
	public Align Align { get; set; } = Align.Center;

	[Parameter]
	public Justify Justify { get; set; }

	/// <summary>Moves children to a new line when they run out of room.</summary>
	[Parameter]
	public bool Wrap { get; set; }

	protected override string? CssClass =>
		Ui.Classes("d-flex", Wrap ? "flex-wrap" : null, Ui.Align(Align), Ui.Justify(Justify), Ui.Gap(Gap), Class);
}

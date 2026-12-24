using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>Holds the <see cref="AccordionSection"/>s or <see cref="AccordionItem"/>s of one stack.</summary>
public sealed class Accordion : UiElement
{
	/// <summary>Draws a border around the stack, for one that isn't already inside a card.</summary>
	[Parameter]
	public bool Framed { get; set; }

	protected override string? CssClass => Ui.Classes("accordion", Framed ? "border rounded" : null, Class);
}

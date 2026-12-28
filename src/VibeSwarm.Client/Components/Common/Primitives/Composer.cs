using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// The box a message or an idea is written in: a borderless textarea over a row of round
/// buttons, with Send last. The box is the field, so it takes the focus ring.
/// </summary>
public sealed class Composer : UiElement
{
	/// <summary>Lets the box into the panel it sits in, rather than raising it off the page.</summary>
	[Parameter]
	public bool Inset { get; set; }

	protected override string? CssClass => Ui.Classes(Inset ? "composer-card composer-card-inset" : "card composer-card", Class);
}

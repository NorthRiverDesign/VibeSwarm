using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>A bordered panel for content that isn't a list. Prefer a <see cref="GroupedList"/> for rows.</summary>
public sealed class Card : UiElement
{
	protected override string? CssClass => Ui.Classes("card", Class);
}

public sealed class CardHeader : UiElement
{
	/// <summary>Lays the header out as a row: a title, then its actions.</summary>
	[Parameter]
	public bool Row { get; set; }

	protected override string? CssClass => Ui.Classes("card-header", Row ? "flex-row align-items-center" : null, Class);
}

public sealed class CardBody : UiElement
{
	protected override string? CssClass => Ui.Classes("card-body", Class);
}

public sealed class CardFooter : UiElement
{
	protected override string? CssClass => Ui.Classes("card-footer", Class);
}

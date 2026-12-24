using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>Buttons joined into one control, for a choice between a few views or a pair of steps.</summary>
public sealed class ButtonGroup : UiElement
{
	[Parameter]
	public ButtonSize Size { get; set; } = ButtonSize.Small;

	protected override string? CssClass => Ui.Classes("btn-group", Size == ButtonSize.Small ? "btn-group-sm" : null, Class);

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, As ?? DefaultTag);
		builder.AddAttribute(1, "class", CssClass);
		builder.AddAttribute(2, "role", "group");
		builder.AddMultipleAttributes(3, Attributes);
		builder.AddContent(4, ChildContent);
		builder.CloseElement();
	}
}

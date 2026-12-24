using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>The label of a form control, for the few places <see cref="Field"/> doesn't fit.</summary>
public sealed class FieldLabel : UiElement
{
	/// <summary>The id of the control this labels. Without one it is a plain heading over a group.</summary>
	[Parameter]
	public string? For { get; set; }

	/// <summary>A smaller label, for fields inside an opened row.</summary>
	[Parameter]
	public bool Quiet { get; set; }

	protected override string DefaultTag => "label";

	protected override string? CssClass => Ui.Classes("form-label", Quiet ? "small fg-1 mb-1" : null, Class);

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, As ?? DefaultTag);
		builder.AddAttribute(1, "for", For);
		builder.AddAttribute(2, "class", CssClass);
		builder.AddMultipleAttributes(3, Attributes);
		builder.AddContent(4, ChildContent);
		builder.CloseElement();
	}
}

/// <summary>A quiet line under a form control saying what it does.</summary>
public sealed class HelpText : UiElement
{
	/// <summary>Sends its parts to opposite ends of the line, for a character count or a link beside the help.</summary>
	[Parameter]
	public bool Spread { get; set; }

	protected override string? CssClass => Ui.Classes("form-text", Spread ? "d-flex gap-3 justify-content-between flex-wrap" : null, Class);
}

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// Switches a page or panel between views, scrolling sideways when the tabs don't fit. Fill it
/// with <see cref="Tab"/>s. A track with one raised thumb suits a page; Underline suits a strip along the top of a card.
/// </summary>
public sealed class Tabs : UiElement
{
	[Parameter]
	public bool Underline { get; set; }

	/// <summary>False where a parent already scrolls.</summary>
	[Parameter]
	public bool Scrolls { get; set; } = true;

	protected override string DefaultTag => "ul";

	protected override string? CssClass => Ui.Classes(
		Underline ? "nav nav-underline flex-nowrap min-w-0" : "vs-segmented nav small flex-nowrap",
		!Underline && Scrolls ? "overflow-x-auto overflow-y-hidden overscroll-contain" : null,
		Class);

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, As ?? DefaultTag);
		builder.AddAttribute(1, "class", CssClass);
		builder.AddMultipleAttributes(2, Attributes);
		builder.OpenComponent<CascadingValue<bool>>(3);
		builder.AddComponentParameter(4, nameof(CascadingValue<bool>.Value), Underline);
		builder.AddComponentParameter(5, nameof(CascadingValue<bool>.IsFixed), true);
		builder.AddComponentParameter(6, nameof(CascadingValue<bool>.ChildContent), ChildContent);
		builder.CloseComponent();
		builder.CloseElement();
	}
}

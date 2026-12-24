using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace VibeSwarm.Client.Components.Common.Primitives;

public enum ListItemLayout
{
	/// <summary>Children side by side, centred: an icon, the text, a control.</summary>
	Row,

	/// <summary>Children one below another, as in an opened row.</summary>
	Stack,

	/// <summary>Children flow as they are.</summary>
	Block
}

/// <summary>
/// A bare row of a <see cref="GroupedList"/>. It is a link with <see cref="Href"/>, a button with
/// <see cref="OnClick"/> and otherwise a plain element. Reach for <see cref="ListRow"/> first.
/// </summary>
public sealed class ListItem : UiElement
{
	[Parameter]
	public ListItemLayout Layout { get; set; }

	[Parameter]
	public Space Gap { get; set; } = Space.Medium;

	[Parameter]
	public Align Align { get; set; } = Align.Center;

	/// <summary>Lights up under a pointer or finger. Links and buttons always do.</summary>
	[Parameter]
	public bool Interactive { get; set; }

	/// <summary>Marks the current choice.</summary>
	[Parameter]
	public bool Active { get; set; }

	[Parameter]
	public string? Href { get; set; }

	[Parameter]
	public EventCallback<MouseEventArgs> OnClick { get; set; }

	private bool IsLink => Href is not null;

	private bool IsButton => !IsLink && OnClick.HasDelegate;

	protected override string DefaultTag => IsLink ? "a" : IsButton ? "button" : "div";

	protected override string? CssClass => Ui.Classes(
		"list-group-item",
		Interactive || IsLink || IsButton ? "list-group-item-action" : null,
		Layout switch
		{
			ListItemLayout.Row => Ui.Classes("d-flex", Ui.Align(Align), Ui.Gap(Gap)),
			ListItemLayout.Stack => Ui.Classes("d-flex flex-column", Ui.Gap(Gap)),
			_ => null
		},
		Active ? "active" : null,
		Class);

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, As ?? DefaultTag);
		builder.AddAttribute(1, "href", Href);
		builder.AddAttribute(2, "type", IsButton ? "button" : null);
		builder.AddAttribute(3, "class", CssClass);
		builder.AddAttribute(4, "onclick", OnClick);
		builder.AddMultipleAttributes(5, Attributes);
		builder.AddContent(6, ChildContent);
		builder.CloseElement();
	}
}

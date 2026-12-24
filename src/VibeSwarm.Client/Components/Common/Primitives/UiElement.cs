using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// A primitive that is exactly one HTML element: a tag, the classes its parameters stand for,
/// and whatever else the page passes (id, title, aria-*, data-*). It adds no wrapper, because
/// stylesheets and menus depend on which element sits directly inside which.
/// </summary>
public abstract class UiElement : ComponentBase
{
	/// <summary>The tag to render.</summary>
	[Parameter]
	public string? As { get; set; }

	/// <summary>Where the element sits in its parent: margin, growth, width. Its look comes from the other parameters.</summary>
	[Parameter]
	public string? Class { get; set; }

	[Parameter]
	public RenderFragment? ChildContent { get; set; }

	[Parameter(CaptureUnmatchedValues = true)]
	public IReadOnlyDictionary<string, object>? Attributes { get; set; }

	protected virtual string DefaultTag => "div";

	protected abstract string? CssClass { get; }

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, As ?? DefaultTag);
		builder.AddAttribute(1, "class", CssClass);
		builder.AddMultipleAttributes(2, Attributes);
		builder.AddContent(3, ChildContent);
		builder.CloseElement();
	}
}

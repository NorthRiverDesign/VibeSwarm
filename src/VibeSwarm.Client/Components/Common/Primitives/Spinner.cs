using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// The spinner that sits in a line of text or a row. A button shows its own with
/// <see cref="Button.IsLoading"/>, and <see cref="LoadingSpinner"/> fills a page or panel.
/// </summary>
public sealed class Spinner : ComponentBase
{
	/// <summary>Read out by screen readers when nothing beside the spinner says what is happening.</summary>
	[Parameter]
	public string? Label { get; set; }

	/// <summary>Stands alone at the size of a heading glyph.</summary>
	[Parameter]
	public bool Large { get; set; }

	/// <summary>The size of a <see cref="StatusMark"/>, for a list where the two take turns.</summary>
	[Parameter]
	public bool Mark { get; set; }

	[Parameter]
	public Tone Tone { get; set; }

	[Parameter]
	public string? Class { get; set; }

	[Parameter(CaptureUnmatchedValues = true)]
	public IReadOnlyDictionary<string, object>? Attributes { get; set; }

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, "span");
		builder.AddAttribute(1, "class", Ui.Classes(Large ? "spinner-border fs-2xl" : Mark ? "spinner-border vs-spinner-mark" : "spinner-border spinner-sm", Ui.Text(Tone), Class));
		builder.AddAttribute(2, "role", "status");
		builder.AddAttribute(3, "aria-label", Label);
		builder.AddMultipleAttributes(4, Attributes);
		builder.CloseElement();
	}
}

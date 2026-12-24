using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>A glyph from the icon font. The only place that knows which font that is.</summary>
public sealed class Icon : ComponentBase
{
	/// <summary>The Bootstrap Icons name, without its "bi-" prefix.</summary>
	[Parameter, EditorRequired]
	public string? Name { get; set; }

	[Parameter]
	public Tone Tone { get; set; }

	/// <summary>Turns the glyph while something runs.</summary>
	[Parameter]
	public bool Spin { get; set; }

	[Parameter]
	public string? Class { get; set; }

	[Parameter(CaptureUnmatchedValues = true)]
	public IReadOnlyDictionary<string, object>? Attributes { get; set; }

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, "i");
		builder.AddAttribute(1, "class", Ui.Classes("bi", $"bi-{Name}", Ui.Text(Tone), Spin ? "spinner-rotate" : null, Class));
		builder.AddMultipleAttributes(2, Attributes);
		builder.CloseElement();
	}
}

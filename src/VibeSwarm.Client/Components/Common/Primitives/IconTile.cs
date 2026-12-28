using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// A glyph standing in a small rounded square, to open an empty state or a panel. A row of a
/// <see cref="GroupedList"/> gives its leading <see cref="Icon"/> the same tile by itself.
/// </summary>
public sealed class IconTile : ComponentBase
{
	/// <summary>An <see cref="Icon"/> name.</summary>
	[Parameter, EditorRequired]
	public string? Icon { get; set; }

	[Parameter]
	public Tone Tone { get; set; }

	[Parameter]
	public bool Large { get; set; }

	[Parameter]
	public string? Class { get; set; }

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenComponent<Icon>(0);
		builder.AddComponentParameter(1, nameof(Primitives.Icon.Name), Icon);
		builder.AddComponentParameter(2, nameof(Primitives.Icon.Tone), Tone);
		builder.AddComponentParameter(3, nameof(Primitives.Icon.Class), Ui.Classes("vs-tile", Large ? "vs-tile-lg" : null, Class));
		builder.CloseComponent();
	}
}

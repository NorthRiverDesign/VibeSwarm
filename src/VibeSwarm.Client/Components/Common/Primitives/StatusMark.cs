using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// How something went, as one filled disc: a tick on green, a cross on red. Hollow is for what
/// hasn't happened yet. Something under way is a <see cref="Spinner"/>, which is the same size.
/// </summary>
public sealed class StatusMark : ComponentBase
{
	/// <summary>An <see cref="Primitives.Icon"/> name. Pick a bare glyph, not one that brings its own circle.</summary>
	[Parameter, EditorRequired]
	public string? Icon { get; set; }

	[Parameter]
	public Tone Tone { get; set; } = Tone.Secondary;

	/// <summary>An empty ring in place of the fill.</summary>
	[Parameter]
	public bool Hollow { get; set; }

	/// <summary>Fits a line of small text.</summary>
	[Parameter]
	public bool Small { get; set; }

	[Parameter]
	public string? Class { get; set; }

	[Parameter(CaptureUnmatchedValues = true)]
	public IReadOnlyDictionary<string, object>? Attributes { get; set; }

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenComponent<Icon>(0);
		builder.AddComponentParameter(1, nameof(Primitives.Icon.Name), Icon);
		builder.AddComponentParameter(2, nameof(Primitives.Icon.Class), Ui.Classes(
			"vs-status",
			Hollow ? "vs-status-hollow" : Ui.Theme(Tone),
			Small ? "vs-status-sm" : null,
			Class));
		builder.AddMultipleAttributes(3, Attributes);
		builder.CloseComponent();
	}
}

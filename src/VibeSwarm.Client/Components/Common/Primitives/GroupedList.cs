using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// The rounded, bordered list every page groups its rows in. Fill it with <see cref="ListRow"/>
/// or <see cref="SwitchRow"/>, or with a <see cref="ListItem"/> when a row needs its own layout.
/// </summary>
public sealed class GroupedList : UiElement
{
	/// <summary>Drops the outer border and rounding, for a list that fills a panel edge to edge.</summary>
	[Parameter]
	public bool Flush { get; set; }

	/// <summary>Lets the list into a padded <see cref="Card"/>, as a field is, so its rows read as one choice.</summary>
	[Parameter]
	public bool Inset { get; set; }

	protected override string? CssClass =>
		Ui.Classes("list-group", Flush ? "list-group-flush" : "rounded-9", Inset ? "vs-inset" : null, Class);
}

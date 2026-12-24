using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>The list a <see cref="MenuButton"/> opens, holding <see cref="MenuItem"/>s.</summary>
public sealed class Menu : UiElement
{
	/// <summary>A header panel (queue, notifications, account) rather than a list of actions.</summary>
	[Parameter]
	public bool Panel { get; set; }

	/// <summary>Opens the panel upward, from the foot of the sidebar.</summary>
	[Parameter]
	public bool Upward { get; set; }

	/// <summary>Scrolls once the list is taller than the menu may be.</summary>
	[Parameter]
	public bool Scrollable { get; set; }

	protected override string? CssClass => Ui.Classes(
		"menu",
		Panel ? "menu-panel" : null,
		Panel && Upward ? "menu-panel-up" : null,
		Panel ? "shadow-xl shadow-opacity-100" : null,
		Scrollable ? "menu-scrollable" : null,
		Class);
}

/// <summary>Names a group of items in a <see cref="Menu"/>.</summary>
public sealed class MenuHeader : UiElement
{
	protected override string DefaultTag => "h6";

	protected override string? CssClass => Ui.Classes("menu-header", Class);
}

/// <summary>A line between groups of items in a <see cref="Menu"/>.</summary>
public sealed class MenuDivider : UiElement
{
	protected override string DefaultTag => "hr";

	protected override string? CssClass => Ui.Classes("menu-divider", Class);
}

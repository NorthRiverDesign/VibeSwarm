using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// A <see cref="Button"/> that opens the <see cref="Menu"/> right after it. The two must be
/// siblings: that is how the toggle finds its menu.
/// </summary>
public sealed class MenuButton : Button
{
	/// <summary>Which corner of the button the menu grows from. End placements keep it off a phone's right edge.</summary>
	[Parameter]
	public string Placement { get; set; } = "bottom-end";

	/// <summary>Leaves positioning to the stylesheet, for the panels that open under the header.</summary>
	[Parameter]
	public bool Static { get; set; }

	/// <summary>Lets the menu escape an ancestor that clips, such as an accordion inside a dialog.</summary>
	[Parameter]
	public bool Fixed { get; set; }

	/// <summary>Keeps the menu open while its items are pressed, for a menu of checkboxes.</summary>
	[Parameter]
	public bool StaysOpen { get; set; }

	protected override IReadOnlyDictionary<string, object> ElementAttributes
	{
		get
		{
			var attributes = Attributes is null ? [] : new Dictionary<string, object>(Attributes);
			attributes["data-bs-toggle"] = "menu";
			attributes["data-bs-placement"] = Placement;
			attributes["aria-expanded"] = "false";
			if (Static)
			{
				attributes["data-bs-display"] = "static";
			}

			if (Fixed)
			{
				attributes["data-bs-strategy"] = "fixed";
			}

			if (StaysOpen)
			{
				attributes["data-bs-auto-close"] = "outside";
			}

			return attributes;
		}
	}
}

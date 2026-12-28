using Microsoft.AspNetCore.Components;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// A file, command or commit named in passing, in the code typeface on its own small plate. It
/// cuts long values off. A <see cref="Badge"/> labels a state; this quotes a thing.
/// </summary>
public sealed class Chip : UiElement
{
	protected override string DefaultTag => "span";

	protected override string? CssClass => Ui.Classes("vs-chip text-truncate", Class);
}

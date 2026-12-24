namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// The CSS framework's name for each design choice. Only primitives call this, so changing
/// framework means changing this file and the components beside it.
/// </summary>
internal static class Ui
{
	/// <summary>The fill colour of a button, badge, alert or menu item.</summary>
	public static string? Theme(Tone tone) => tone switch
	{
		Tone.Default => null,
		Tone.Primary => "theme-primary",
		Tone.Success => "theme-success",
		Tone.Danger => "theme-danger",
		Tone.Warning or Tone.Attention => "theme-warning",
		Tone.Info => "theme-info",
		Tone.Inverse => "theme-inverse",
		_ => "theme-secondary"
	};

	/// <summary>The colour of text or a glyph.</summary>
	public static string? Text(Tone tone) => tone switch
	{
		Tone.Muted => "fg-1",
		Tone.Faint => "fg-2",
		Tone.Primary => "fg-primary",
		Tone.Secondary => "fg-secondary",
		Tone.Success => "fg-success",
		Tone.Danger => "fg-danger",
		Tone.Warning => "fg-warning",
		Tone.Info => "fg-info",
		Tone.Attention => "fg-emphasis-warning",
		_ => null
	};

	/// <summary>The fill of a meter or chart bar, which has to stand out from the page rather than carry text.</summary>
	public static string? Fill(Tone tone) => tone switch
	{
		Tone.Primary => "bg-data-primary",
		Tone.Success => "bg-data-success",
		Tone.Danger => "bg-data-danger",
		Tone.Warning or Tone.Attention => "bg-data-warning",
		Tone.Info => "bg-data-info",
		_ => null
	};

	public static string? Gap(Space space) => space switch
	{
		Space.ExtraSmall => "gap-1",
		Space.Small => "gap-3",
		Space.Medium => "gap-5",
		Space.Large => "gap-7",
		Space.ExtraLarge => "gap-12",
		_ => null
	};

	public static string? Align(Align align) => align switch
	{
		Primitives.Align.Start => "align-items-start",
		Primitives.Align.Center => "align-items-center",
		Primitives.Align.End => "align-items-end",
		Primitives.Align.Baseline => "align-items-baseline",
		_ => null
	};

	public static string? Justify(Justify justify) => justify switch
	{
		Primitives.Justify.Center => "justify-content-center",
		Primitives.Justify.End => "justify-content-end",
		Primitives.Justify.Between => "justify-content-between",
		_ => null
	};

	/// <summary>Joins class names, skipping the empty ones. Null when none are left, so no attribute is rendered.</summary>
	public static string? Classes(params ReadOnlySpan<string?> names)
	{
		var joined = string.Empty;
		foreach (var name in names)
		{
			if (!string.IsNullOrWhiteSpace(name))
			{
				joined = joined.Length == 0 ? name : $"{joined} {name}";
			}
		}

		return joined.Length == 0 ? null : joined;
	}
}

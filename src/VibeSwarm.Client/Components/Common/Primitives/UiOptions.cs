namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>What a colour means. Components take a tone, never a framework colour class; <see cref="Ui"/> turns it into one.</summary>
public enum Tone
{
	/// <summary>The component's own resting colour.</summary>
	Default,

	/// <summary>Second lines and labels.</summary>
	Muted,

	/// <summary>Quieter still: chevrons, timestamps, things switched off.</summary>
	Faint,
	Primary,
	Secondary,
	Success,
	Danger,
	Warning,
	Info,

	/// <summary>Readable text for something that needs doing, where <see cref="Warning"/> is for glyphs and fills.</summary>
	Attention,
	Inverse
}

/// <summary>The steps of the spacing scale the app uses.</summary>
public enum Space
{
	None,

	/// <summary>4px.</summary>
	ExtraSmall,

	/// <summary>8px.</summary>
	Small,

	/// <summary>16px.</summary>
	Medium,

	/// <summary>24px.</summary>
	Large,

	/// <summary>48px.</summary>
	ExtraLarge
}

/// <summary>Where children sit across a stack's direction.</summary>
public enum Align
{
	Stretch,
	Start,
	Center,
	End,
	Baseline
}

/// <summary>Where children sit along a stack's direction.</summary>
public enum Justify
{
	Start,
	Center,
	End,
	Between
}

public enum ButtonVariant
{
	Solid,
	Outline,

	/// <summary>A quiet text action that lines up with the text around it.</summary>
	Link,

	/// <summary>A link with a button's padding, for actions that stand on their own.</summary>
	Ghost,

	/// <summary>No fill or link colour, for a glyph at the end of a row.</summary>
	Plain,

	/// <summary>One view of a <see cref="Primitives.Tabs"/> strip.</summary>
	Tab
}

public enum ButtonSize
{
	Default,
	Small,
	Large
}

public enum ButtonShape
{
	Default,
	Pill,

	/// <summary>A circle around a single icon.</summary>
	Round
}

/// <summary>How tall a <see cref="Meter"/>'s bar is.</summary>
public enum MeterSize
{
	Default,
	Thin,
	Hairline
}

using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Common.Primitives;

/// <summary>
/// The framework's classes for a form control. The components below apply them. A native
/// element takes one of these itself when it needs something a component can't give it: an
/// element reference, a handler that prevents the default, or a number bound as you type.
/// </summary>
public static class Css
{
	public const string Control = "form-control";

	public const string SmallControl = "form-control form-control-sm";

	public const string Check = "check";

	public const string Radio = "radio";

	internal static IReadOnlyDictionary<string, object> Apply(IReadOnlyDictionary<string, object>? attributes, bool small, bool mono, string? extra)
	{
		var applied = attributes is null ? [] : new Dictionary<string, object>(attributes);
		applied["class"] = Ui.Classes(small ? SmallControl : Control, mono ? "font-monospace" : null, extra)!;
		return applied;
	}
}

/// <summary>A one-line text box. Pass <c>type</c> for a password, search or URL box.</summary>
public sealed class TextInput : InputText
{
	/// <summary>Updates the value on every key rather than when the box loses focus.</summary>
	[Parameter]
	public bool Immediate { get; set; }

	[Parameter]
	public bool Small { get; set; }

	/// <summary>The code typeface, for paths, commands and keys.</summary>
	[Parameter]
	public bool Mono { get; set; }

	[Parameter]
	public string? Class { get; set; }

	protected override void OnParametersSet()
	{
		base.OnParametersSet();
		AdditionalAttributes = Css.Apply(AdditionalAttributes, Small, Mono, Class);
	}

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		if (!Immediate)
		{
			base.BuildRenderTree(builder);
			return;
		}

		builder.OpenElement(0, "input");
		builder.AddMultipleAttributes(1, AdditionalAttributes);
		builder.AddAttribute(2, "class", CssClass);
		builder.AddAttribute(3, "value", CurrentValueAsString);
		builder.AddAttribute(4, "oninput", EventCallback.Factory.CreateBinder<string?>(this, value => CurrentValueAsString = value, CurrentValueAsString));
		builder.SetUpdatesAttributeName("value");
		builder.CloseElement();
	}
}

/// <summary>A text box of several lines.</summary>
public sealed class TextAreaInput : InputTextArea
{
	/// <summary>Updates the value on every key rather than when the box loses focus.</summary>
	[Parameter]
	public bool Immediate { get; set; }

	/// <summary>Grows with its text, up to a share of the screen.</summary>
	[Parameter]
	public bool AutoGrow { get; set; }

	[Parameter]
	public bool Small { get; set; }

	/// <summary>The code typeface.</summary>
	[Parameter]
	public bool Mono { get; set; }

	[Parameter]
	public string? Class { get; set; }

	protected override void OnParametersSet()
	{
		base.OnParametersSet();
		AdditionalAttributes = Css.Apply(AdditionalAttributes, Small, Mono, Ui.Classes(AutoGrow ? "textarea-autogrow" : null, Class));
	}

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		if (!Immediate)
		{
			base.BuildRenderTree(builder);
			return;
		}

		builder.OpenElement(0, "textarea");
		builder.AddMultipleAttributes(1, AdditionalAttributes);
		builder.AddAttribute(2, "class", CssClass);
		builder.AddAttribute(3, "value", CurrentValueAsString);
		builder.AddAttribute(4, "oninput", EventCallback.Factory.CreateBinder<string?>(this, value => CurrentValueAsString = value, CurrentValueAsString));
		builder.SetUpdatesAttributeName("value");
		builder.CloseElement();
	}
}

/// <summary>A drop-down list; its options are the child content.</summary>
public sealed class SelectInput<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TValue> : InputSelect<TValue>
{
	[Parameter]
	public bool Small { get; set; }

	[Parameter]
	public string? Class { get; set; }

	protected override void OnParametersSet()
	{
		base.OnParametersSet();
		AdditionalAttributes = Css.Apply(AdditionalAttributes, Small, mono: false, Class);
	}
}

/// <summary>A number box, updated when it loses focus.</summary>
public sealed class NumberInput<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TValue> : InputNumber<TValue>
{
	[Parameter]
	public string? Class { get; set; }

	protected override void OnParametersSet()
	{
		base.OnParametersSet();
		AdditionalAttributes = Css.Apply(AdditionalAttributes, small: false, mono: false, Class);
	}
}

/// <summary>A control joined to the text, icon or button beside it.</summary>
public sealed class InputGroup : UiElement
{
	[Parameter]
	public bool Small { get; set; }

	protected override string? CssClass => Ui.Classes("input-group", Small ? "input-group-sm" : null, Class);
}

/// <summary>The unit, icon or prefix inside an <see cref="InputGroup"/>.</summary>
public sealed class InputAddon : UiElement
{
	protected override string DefaultTag => "span";

	protected override string? CssClass => Ui.Classes("input-group-text", Class);
}

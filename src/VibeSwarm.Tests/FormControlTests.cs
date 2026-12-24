using Bunit;
using VibeSwarm.Client.Components.Common.Primitives;

namespace VibeSwarm.Tests;

public sealed class FormControlTests
{
	[Fact]
	public void TextInput_WaitsForTheChangeUnlessImmediate()
	{
		using var context = new BunitContext();
		string? text = "before";
		var cut = context.Render<TextInput>(parameters => parameters.Bind(input => input.Value, text, value => text = value));

		Assert.Throws<MissingEventHandlerException>(() => cut.Find("input").Input("typed"));
		cut.Find("input").Change("typed");

		Assert.Equal("typed", text);
	}

	[Fact]
	public void TextInput_ImmediateUpdatesOnEveryKey()
	{
		using var context = new BunitContext();
		string? text = null;
		var cut = context.Render<TextInput>(parameters => parameters
			.Bind(input => input.Value, text, value => text = value)
			.Add(input => input.Immediate, true)
			.AddUnmatched("placeholder", "Name"));

		cut.Find("input").Input("t");

		Assert.Equal("t", text);
		Assert.Equal("t", cut.Find("input").GetAttribute("value"));
		Assert.Equal("Name", cut.Find("input").GetAttribute("placeholder"));
	}

	[Fact]
	public void TextAreaInput_ImmediateUpdatesOnEveryKeyAndCanBeEmptied()
	{
		using var context = new BunitContext();
		string? text = "draft";
		var cut = context.Render<TextAreaInput>(parameters => parameters
			.Bind(input => input.Value, text, value => text = value)
			.Add(input => input.Immediate, true)
			.Add(input => input.AutoGrow, true));

		cut.Find("textarea").Input("draft 2");
		Assert.Equal("draft 2", text);
		Assert.Contains("textarea-autogrow", cut.Find("textarea").ClassList);

		cut.Render(parameters => parameters.Add(input => input.Value, string.Empty));
		Assert.Equal(string.Empty, cut.Find("textarea").GetAttribute("value"));
	}

	[Fact]
	public void Controls_KeepOneSetOfClassesHoweverOftenTheyRender()
	{
		using var context = new BunitContext();
		string? text = null;
		var cut = context.Render<TextInput>(parameters => parameters
			.Bind(input => input.Value, text, value => text = value)
			.Add(input => input.Mono, true)
			.Add(input => input.Class, "mt-3"));

		cut.Render(parameters => parameters.Add(input => input.Value, "again"));

		Assert.Equal("form-control font-monospace mt-3", cut.Find("input").ClassName);
	}

	[Fact]
	public void SelectInput_BindsAnEnumAndAnOptionalId()
	{
		using var context = new BunitContext();
		var day = DayOfWeek.Monday;
		var days = context.Render<SelectInput<DayOfWeek>>(parameters => parameters
			.Bind(input => input.Value, day, value => day = value)
			.AddChildContent("<option value=\"Monday\">Mon</option><option value=\"Friday\">Fri</option>"));
		days.Find("select").Change("Friday");
		Assert.Equal(DayOfWeek.Friday, day);

		Guid? id = Guid.NewGuid();
		var ids = context.Render<SelectInput<Guid?>>(parameters => parameters
			.Bind(input => input.Value, id, value => id = value)
			.AddChildContent("<option value=\"\">None</option>"));
		ids.Find("select").Change(string.Empty);
		Assert.Null(id);
	}

	[Theory]
	[InlineData(false, null, "checkbox")]
	[InlineData(true, null, "checkbox")]
	[InlineData(false, "visibility", "radio")]
	public void CheckField_LabelsItsControlAndReportsTheChoice(bool isSwitch, string? group, string type)
	{
		using var context = new BunitContext();
		bool? chosen = null;
		var cut = context.Render<CheckField>(parameters => parameters
			.Add(field => field.Id, "choice")
			.Add(field => field.Label, "Public")
			.Add(field => field.Switch, isSwitch)
			.Add(field => field.Group, group)
			.Add(field => field.ValueChanged, value => chosen = value));

		var input = cut.Find("input");
		Assert.Equal(type, input.GetAttribute("type"));
		Assert.Equal(input.Id, cut.Find("label").GetAttribute("for"));

		// Browsers send a radio button's value attribute, not a bool.
		if (group is null)
		{
			input.Change(true);
		}
		else
		{
			input.Change("on");
		}

		Assert.True(chosen);
	}
}

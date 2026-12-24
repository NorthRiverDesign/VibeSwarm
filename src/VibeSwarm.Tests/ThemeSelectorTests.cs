using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Shared.Data;

namespace VibeSwarm.Tests;

public sealed class ThemeSelectorTests
{
	[Fact]
	public async Task ThemeSelector_HighlightsSelectedTheme()
	{
		var services = new ServiceCollection();
		services.AddLogging();

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(ThemeSelector.SelectedTheme)] = ThemePreference.Dark
			});

			var output = await renderer.RenderComponentAsync<ThemeSelector>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("Theme", html);
		Assert.Contains("bi-moon-stars-fill", html);
		// Only the chosen theme takes the accent colour, and screen readers hear which one it is.
		var chosen = Assert.Single(Regex.Matches(html, @"<button[^>]*btn-solid theme-primary[^>]*>.*?</button>", RegexOptions.Singleline));
		Assert.Contains("Dark", chosen.Value, StringComparison.Ordinal);
		Assert.Contains("aria-pressed=\"true\"", chosen.Value, StringComparison.Ordinal);
	}
}

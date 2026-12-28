using System.Text.RegularExpressions;
using Bunit;
using VibeSwarm.Client.Components.Common.Primitives;

namespace VibeSwarm.Tests;

public sealed class MobileShellCssTests
{
	[Fact]
	public void SiteCss_LetsIosSizeTheShellWithDynamicViewportHeight()
	{
		var css = ReadSiteCss();

		// Only iOS Safari applies -webkit-fill-available. Declared after the 100dvh rules, it
		// replaced them on every iPhone and left an empty strip along the bottom of the screen.
		Assert.DoesNotContain("-webkit-fill-available", css);
		Assert.Matches(new Regex(@"\.app-layout\s*\{[^}]*height:\s*100dvh;"), css);
	}

	[Fact]
	public void SiteCss_SizesTheHomeScreenAppShellToTheWholeScreen()
	{
		var standalone = Regex.Match(ReadSiteCss(), @"@media all and \(display-mode: standalone\)\s*\{(?<body>(?:[^{}]|\{[^{}]*\})*)\}");
		Assert.True(standalone.Success);

		// A Home Screen app sometimes works out dvh without the status bar, which lifted the
		// tab bar off the bottom of the screen; there 100vh is always the whole screen.
		var rules = standalone.Groups["body"].Value;
		Assert.Matches(new Regex(@"(?<![-\w])html\s*\{[^}]*height:\s*100vh;"), rules);
		Assert.Matches(new Regex(@"body:has\(\.app-layout\),\s*\.app-layout\s*\{[^}]*min-height:\s*100vh;[^}]*height:\s*100vh;"), rules);
	}

	[Fact]
	public void LiveTranscript_FollowsToTheRealEndOfItsScroller()
	{
		var index = File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "wwwroot", "index.html"));
		var sync = Regex.Match(index, @"sync: function \(element\) \{[\s\S]*?live\.showJumpButton\(element, state\);\s*\}\s*\};");
		Assert.True(sync.Success);

		// When the transcript shrinks under it, iOS can leave the page scrolled past the last
		// message; following puts it back and never aims past the end.
		Assert.Contains("var end = Math.max(0, scroller.scrollHeight - scroller.clientHeight);", sync.Value);
		Assert.Matches(new Regex(@"if \(scroller\.scrollTop > end\) \{\s*scroller\.scrollTop = end;"), sync.Value);
		Assert.Matches(new Regex(@"scroller\.scrollTo\(\{\s*top: end,"), sync.Value);
		Assert.DoesNotContain("top: scroller.scrollHeight,", index);
		Assert.DoesNotContain("top: state.scroller.scrollHeight,", index);
	}

	[Fact]
	public void SiteCss_ClearsTheHomeIndicatorOnlyAtTheBottomEdgeOfTheScreen()
	{
		var css = ReadSiteCss();

		Assert.Contains("--vs-safe-area-bottom: env(safe-area-inset-bottom, 0px);", css);
		// On phones the tab bar is the bottom band, so it clears the home indicator and the
		// page content above it doesn't add the inset a second time.
		Assert.Matches(new Regex(@"\.app-tab-bar\s*\{[^}]*padding-bottom:\s*var\(--vs-safe-area-bottom\);"), css);
		Assert.DoesNotMatch(new Regex(@"\.main-content\s*\{[^}]*safe-area-bottom"), css);
		// A full-screen dialog pads whichever band is last, never the body and the footer both.
		Assert.Matches(new Regex(@"\.dialog \.dialog-body:last-child\s*\{[^}]*max\("), css);
		Assert.Matches(new Regex(@"\.dialog \.dialog-footer\s*\{[^}]*padding-bottom:\s*max\(0\.75rem, var\(--vs-safe-area-bottom\)\);"), css);
	}

	[Fact]
	public void SiteCss_KeepsIosFromZoomingIntoSmallFields()
	{
		var css = ReadSiteCss();

		// iOS zooms the page into any focused field under 16px, small fields included; small
		// buttons keep their small text.
		Assert.Matches(new Regex(@"@media \(pointer: coarse\)\s*\{[^@]*\.form-control\s*\{\s*--bs-control-font-size: var\(--vs-text-body\);"), css);
		Assert.DoesNotContain("--bs-btn-input-sm-font-size", css);
	}

	[Fact]
	public void FloatingBanners_SitAboveTheTabBar()
	{
		foreach (var banner in new[] { "AppUpdateBanner.razor", "InstallPromptBanner.razor" })
		{
			var markup = File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "Components", "Common", banner));

			Assert.Contains("app-floating-banner", markup);
			Assert.DoesNotContain("bottom-0", markup);
		}

		Assert.Matches(new Regex(@"\.app-floating-banner\s*\{[^}]*bottom:\s*calc\(var\(--vs-tab-bar-height\) \+ var\(--vs-safe-area-bottom\)\);"), ReadSiteCss());
	}

	[Fact]
	public void SiteCss_DrawsNoFocusRingRoundThePageHeadingAfterNavigation()
	{
		// FocusOnNavigate focuses each new page's <h1> so screen readers announce it; iOS drew
		// a focus ring round the heading after every tab switch.
		Assert.Contains("<FocusOnNavigate", File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "App.razor")));
		Assert.Matches(new Regex(@"h1:focus\s*\{\s*outline:\s*none;"), ReadSiteCss());
	}

	[Fact]
	public void ComposerFields_GrowWithTheirText()
	{
		Assert.Matches(new Regex(@"textarea\.textarea-autogrow\s*\{[^}]*field-sizing:\s*content;[^}]*max-height:\s*40dvh;"), ReadSiteCss());

		// Browsers without field-sizing are sized from index.html, which also catches the value
		// Blazor sets when it empties a field after sending.
		var index = File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "wwwroot", "index.html"));
		Assert.Contains("CSS.supports('field-sizing', 'content')", index);
		Assert.Contains("getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')", index);

		var ideasPanel = File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "Components", "Ideas", "IdeasPanel.razor"));
		Assert.Matches(new Regex(@"<textarea class=""[^""]*\btextarea-autogrow\b[^""]*""[^>]*aria-label=""New idea"""), ideasPanel);

		foreach (var composer in new[]
		{
			new[] { "Ideas", "IdeaListItem.razor" },
			new[] { "Jobs", "JobSessionPanel.razor" },
			new[] { "Common", "PromptEditor.razor" },
			new[] { "Jobs", "EditJobModal.razor" },
			new[] { "Projects", "ProjectChangesTab.razor" },
		})
		{
			var markup = File.ReadAllText(GetRepositoryPath(["src", "VibeSwarm.Client", "Components", .. composer]));
			Assert.Matches(new Regex(@"\btextarea-autogrow\b|<TextAreaInput\b[^>]*\bAutoGrow=""true"""), markup);
		}
	}

	[Fact]
	public void GlobalSearch_ShowsKeyboardHintsOnlyOnDesktop()
	{
		var markup = File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "Components", "Common", "GlobalSearchModal.razor"));

		Assert.Matches(new Regex(@"<div class=""[^""]*\bd-none lg:d-flex\b[^""]*"">\s*<Inline[^>]*>\s*<kbd[^>]*>↑↓</kbd> navigate"), markup);
	}

	[Fact]
	public void SiteCss_SlidesHeaderPanelsWithTranslateSoPhoneCentringSurvives()
	{
		var css = ReadSiteCss();

		// On phones the header panels are centred with `transform: translateX(-50%) !important`,
		// so a transform slide never moves there. The standalone translate property composes
		// with it, and display stays in the list so the panel fades out before it is hidden.
		var panel = Regex.Match(css, @"\.menu\.menu-panel\s*\{(?<body>[^}]*)\}");
		Assert.True(panel.Success);
		Assert.Matches(new Regex(@"--bs-menu-transition-property:[^;]*\btranslate\b[^;]*\bdisplay\b"), panel.Groups["body"].Value);
		Assert.Matches(new Regex(@"(?<![-\w])translate:\s*0 -0\.5rem;"), panel.Groups["body"].Value);
		Assert.Matches(new Regex(@"@starting-style\s*\{\s*\.menu\.menu-panel\.show\s*\{\s*translate:"), css);
		Assert.DoesNotMatch(new Regex(@"\.menu-panel[^{]*\{[^}]*transform:\s*translate"), css);
	}

	[Fact]
	public void SiteCss_MenusAndPressesMoveOnTheSharedMotionTokens()
	{
		var css = ReadSiteCss();

		// Plain menus grow with the standalone scale and translate, never a transform, and keep
		// display in the list so a dismissed menu fades before it is hidden.
		var menu = Regex.Match(css, @"\.menu:not\(\.menu-panel\)\s*\{(?<body>[^}]*)\}");
		Assert.True(menu.Success);
		Assert.Matches(new Regex(@"--bs-menu-transition-property:\s*opacity, scale, translate, display;"), menu.Groups["body"].Value);
		Assert.Matches(new Regex(@"@starting-style\s*\{\s*\.menu\.show:not\(\.menu-panel\)\s*\{\s*scale:"), css);

		// A pressed button sinks, but never one joined to its neighbours.
		Assert.Matches(new Regex(@":active:not\([^)]*\.input-group > \*,\s*\.btn-group > \*"), css);

		// Reduced motion stills every duration the utilities and components draw on, and the sink.
		var reduced = Regex.Match(css, @"@media \(prefers-reduced-motion: reduce\)\s*\{\s*:root\s*\{(?<body>[^}]*)\}");
		Assert.True(reduced.Success);
		foreach (var token in new[] { "--vs-duration-press", "--vs-duration-fast", "--vs-duration-base", "--vs-duration-slow" })
		{
			Assert.Matches(new Regex(Regex.Escape(token) + @":\s*0s;"), reduced.Groups["body"].Value);
		}
		Assert.Matches(new Regex(@"--vs-press-scale:\s*1;"), reduced.Groups["body"].Value);
	}

	[Fact]
	public void NavbarMenus_AllUseThePanelStyle()
	{
		// The user menu used to be a plain menu: it zoomed on desktop, only faded on phones and
		// cast a lighter shadow than the bell and queue panels beside it.
		var menusByFile = new[] { "LoginDisplay.razor", "NotificationsPanel.razor", "QueueDropdownPanel.razor" }
			.ToDictionary(file => file, file =>
			{
				var folder = file == "LoginDisplay.razor" ? new[] { "Shared" } : new[] { "Components", "Common" };
				var markup = File.ReadAllText(GetRepositoryPath(["src", "VibeSwarm.Client", .. folder, file]));
				return Regex.Matches(markup, @"<Menu\s[^>]*>").Select(match => match.Value).ToList();
			});

		Assert.Equal(2, menusByFile["LoginDisplay.razor"].Count);
		Assert.All(menusByFile.Values, Assert.NotEmpty);
		foreach (var menu in menusByFile.Values.SelectMany(menus => menus))
		{
			Assert.Contains(@"Panel=""true""", menu);
		}

		using var context = new BunitContext();
		var classes = context.Render<Menu>(parameters => parameters.Add(menu => menu.Panel, true)).Find("div").ClassList;
		Assert.Contains("menu-panel", classes);
		Assert.Contains("shadow-xl", classes);
		Assert.Contains("shadow-opacity-100", classes);

		// The desktop gear sits at the foot of the sidebar, so its menu rises like its neighbours'.
		Assert.Single(menusByFile["LoginDisplay.razor"], menu => menu.Contains(@"Upward=""true"""));
	}

	[Fact]
	public void SiteCss_MovesEveryNavbarPanelOnOneMotion()
	{
		var css = ReadSiteCss();

		Assert.Contains("--vs-panel-ease: cubic-bezier(0.32, 0.72, 0, 1);", css);
		Assert.Matches(new Regex(@"--vs-panel-in:\s*0\.3s;"), css);
		Assert.Matches(new Regex(@"--vs-panel-out:\s*0\.2s;"), css);

		// Header menus come in on the shared curve and leave a little faster.
		var panel = RuleBody(css, @"\.menu\.menu-panel");
		Assert.Contains("--bs-menu-transition-timing: var(--vs-panel-ease);", panel);
		Assert.Contains("--bs-menu-transition-duration: var(--vs-panel-out);", panel);
		Assert.Contains("--bs-menu-transition-duration: var(--vs-panel-in);", RuleBody(css, @"\.menu\.menu-panel\.show"));

		// The search palette moves the same way, over the same dim.
		var search = RuleBody(css, @"\.dialog\.vs-search-dialog");
		Assert.Contains("--bs-dialog-transition-timing: var(--vs-panel-ease);", search);
		Assert.Contains("--bs-dialog-transition-duration: var(--vs-panel-in);", search);
		Assert.Contains("--bs-dialog-backdrop-bg: var(--vs-scrim-bg);", search);
		Assert.Contains("--bs-dialog-transition-duration: var(--vs-panel-out);", RuleBody(css, @"\.dialog\.vs-search-dialog\.hiding"));
		Assert.Contains("transform: translateY(-0.5rem);", RuleBody(css, @"\.dialog\.vs-search-dialog:is\(:not\(\[open\]\), \.hiding\)"));
	}

	[Fact]
	public void SiteCss_SlidesOnlyFullScreenDialogsUpFromTheBottom()
	{
		var css = ReadSiteCss();

		// On phones the search palette sits under the header; it used to fly up from below the
		// screen like the full-screen sheets.
		var sheets = Regex.Matches(css, @"(?<selector>[^{};]+)\{[^}]*translateY\(100%\)");
		Assert.NotEmpty(sheets);
		Assert.All(sheets, sheet => Assert.Contains(@".dialog.sm-down\:dialog-fullscreen", sheet.Groups["selector"].Value));
	}

	[Fact]
	public void SiteCss_OpensEveryHeaderPanelInOneFrameOnPhones()
	{
		var css = ReadSiteCss();

		// One spot and one width for every header panel, whatever width its markup gives it
		// for the desktop sidebar (inline widths used to win on phones).
		var menu = RuleBody(css, @"\.app-header \.mobile-header-dropdown > \.menu");
		Assert.Contains("top: var(--vs-panel-top) !important;", menu);
		Assert.Contains("width: var(--vs-panel-width) !important;", menu);
		Assert.Contains("max-width: none !important;", menu);
		Assert.Matches(new Regex(@"@media \(width < 1024px\)\s*\{\s*\.dialog\.vs-search-dialog\s*\{[^}]*margin-block-start:\s*var\(--vs-panel-top\);"), css);
		Assert.Matches(new Regex(@"@media \(width < 576px\)\s*\{\s*\.dialog\.vs-search-dialog\s*\{[^}]*--bs-dialog-width:\s*var\(--vs-panel-width\);"), css);
	}

	[Fact]
	public void SiteCss_DimsThePageBehindAnOpenHeaderPanel()
	{
		var css = ReadSiteCss();

		// The dim sits under the sticky header, so another header icon still answers in one tap,
		// and catches a tap on the page so it only closes the panel.
		Assert.Contains("z-index: calc(var(--bs-z-sticky) - 1);", RuleBody(css, @"\.app-layout::after"));
		// The job page's sticky bar shares the header's sticky z-index; the page's own stacking
		// layer keeps it under the dim.
		Assert.Matches(new Regex(@"@media \(width < 1024px\)\s*\{[^@]*\.app-main\s*\{[^}]*isolation:\s*isolate;"), css);
		var open = RuleBody(css, @"\.app-layout:has\(> \.app-header \.menu\.show\)::after");
		Assert.Contains("opacity: 1;", open);
		Assert.Contains("pointer-events: auto;", open);
		Assert.Matches(new Regex(@"@media \(prefers-reduced-motion: no-preference\)\s*\{\s*\.app-layout::after\s*\{\s*transition:"), css);
	}

	private static string RuleBody(string css, string selectorPattern)
	{
		var rule = Regex.Match(css, @"(?<![-\w.:>])" + selectorPattern + @"\s*\{(?<body>[^}]*)\}");
		Assert.True(rule.Success, $"No rule for {selectorPattern}");
		return rule.Groups["body"].Value;
	}

	[Fact]
	public void StickyBars_DeclareAZIndexSoScrollingContentNeverCoversThem()
	{
		// Open accordion items (z 2) and focused input-group controls (z 5) raise their own
		// z-index. A sticky bar without one let form content scroll over the project dialog's
		// Cancel/Save on a phone. sticky-top and sticky-bottom bring Bootstrap's z-index with them.
		var css = ReadSiteCss();
		var stickyElements = new List<string>();
		var unstacked = new List<string>();

		foreach (var file in Directory.EnumerateFiles(GetRepositoryPath("src", "VibeSwarm.Client"), "*.razor", SearchOption.AllDirectories))
		{
			var segments = file.Split(Path.DirectorySeparatorChar);
			if (segments.Contains("bin") || segments.Contains("obj"))
			{
				continue;
			}

			foreach (Match match in Regex.Matches(File.ReadAllText(file), @"[cC]lass=""(?<classes>[^""]*\bposition-sticky\b[^""]*)"""))
			{
				var classes = match.Groups["classes"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
				var element = $"{Path.GetFileName(file)}: {match.Groups["classes"].Value}";
				stickyElements.Add(element);
				var stacked = classes.Any(name => name.StartsWith("z-", StringComparison.Ordinal)
					|| Regex.IsMatch(css, $@"\.{Regex.Escape(name)}\s*\{{[^}}]*z-index:"));
				if (!stacked)
				{
					unstacked.Add(element);
				}
			}
		}

		foreach (Match rule in Regex.Matches(css, @"(?<selector>[^{}]+)\{(?<body>[^{}]*position:\s*sticky;[^{}]*)\}"))
		{
			stickyElements.Add(rule.Groups["selector"].Value.Trim());
			if (!rule.Groups["body"].Value.Contains("z-index:"))
			{
				unstacked.Add(rule.Groups["selector"].Value.Trim());
			}
		}

		Assert.Contains(stickyElements, element => element.Contains("vs-dialog-sticky-actions"));
		Assert.Contains(stickyElements, element => element.Contains(".project-detail-tabs"));
		Assert.Empty(unstacked);
	}

	[Fact]
	public void JobSessionTabs_PinUnderTheJobNavigationBarOnPhones()
	{
		// Phones scroll a job's transcript with the page, so its Activity and Messages tabs pin
		// right under the job's navigation bar, which is always the height they pin under.
		var css = ReadSiteCss();
		var phones = Regex.Match(css, @"@media \(width < 1024px\)\s*\{\s*\.job-session-tabs\s*\{(?<body>[^}]*)\}");

		Assert.True(phones.Success);
		Assert.Matches(new Regex(@"position:\s*sticky;"), phones.Groups["body"].Value);
		Assert.Matches(new Regex(@"top:\s*var\(--vs-job-nav-height\);"), phones.Groups["body"].Value);
		// A card's header is see-through, so the pinned one needs a fill or the transcript shows through it.
		Assert.Matches(new Regex(@"background:\s*var\(--vs-surface\);"), phones.Groups["body"].Value);
		// Below the bar's own z-index, so the bar's menus open over the pinned tabs.
		Assert.Matches(new Regex(@"z-index:\s*calc\(var\(--bs-z-sticky\) - 1\);"), phones.Groups["body"].Value);
		Assert.Matches(new Regex(@"\.job-nav-bar\s*\{[^}]*min-height:\s*var\(--vs-job-nav-height\);"), css);
		Assert.Matches(new Regex(@"@media \(pointer: coarse\)\s*\{\s*:root\s*\{[^}]*--vs-job-nav-height:"), css);

		// sticky-top in markup would beat the rule above and pin the tabs behind the bar.
		var panel = File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "Components", "Jobs", "JobSessionPanel.razor"));
		var header = Regex.Match(panel, @"<CardHeader Class=""(?<classes>[^""]*)""");
		Assert.Contains("job-session-tabs", header.Groups["classes"].Value);
		Assert.DoesNotContain("sticky", header.Groups["classes"].Value.Replace("job-session-tabs", string.Empty));
	}

	[Fact]
	public void MainContent_KeepsItsDesktopWidthCap()
	{
		// Bootstrap 6 utilities sit in a later cascade layer than site.css's components, so a
		// max-w-100 on .main-content silently replaced the 1400px cap and every page ran
		// edge to edge on a wide screen.
		var layout = File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "Shared", "MainLayout.razor"));
		var mainContent = Regex.Match(layout, "<div class=\"(?<classes>main-content[^\"]*)\"");

		Assert.True(mainContent.Success);
		Assert.DoesNotMatch(new Regex(@"\b(max-w|mw)-"), mainContent.Groups["classes"].Value);
		Assert.Matches(new Regex(@"\.main-content\s*\{[^}]*max-width:\s*1400px;"), ReadSiteCss());
	}

	private static string ReadSiteCss()
		=> File.ReadAllText(GetRepositoryPath("src", "VibeSwarm.Client", "wwwroot", "css", "site.css"));

	private static string GetRepositoryPath(params string[] segments)
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);

		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VibeSwarm.sln")))
		{
			directory = directory.Parent;
		}

		Assert.NotNull(directory);
		return Path.Combine([directory.FullName, .. segments]);
	}
}

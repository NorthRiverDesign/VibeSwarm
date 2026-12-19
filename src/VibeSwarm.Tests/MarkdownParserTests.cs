using System.Diagnostics;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Client.Components.Chat;
using VibeSwarm.Shared.Data;

namespace VibeSwarm.Tests;

public sealed class MarkdownParserTests
{
	[Fact]
	public void Parse_ReadsInlineCodeBoldAndItalic()
	{
		var inlines = SingleParagraph("Run `dotnet test`, then **commit** the *rest*.");

		Assert.Collection(inlines,
			span => Assert.Equal("Run ", Assert.IsType<MarkdownTextSpan>(span).Text),
			span => Assert.Equal("dotnet test", Assert.IsType<MarkdownCodeSpan>(span).Code),
			span => Assert.Equal(", then ", Assert.IsType<MarkdownTextSpan>(span).Text),
			span => AssertEmphasis(span, MarkdownEmphasisKind.Bold, "commit"),
			span => Assert.Equal(" the ", Assert.IsType<MarkdownTextSpan>(span).Text),
			span => AssertEmphasis(span, MarkdownEmphasisKind.Italic, "rest"),
			span => Assert.Equal(".", Assert.IsType<MarkdownTextSpan>(span).Text));
	}

	[Theory]
	[InlineData("snake_case_name and __init__.py")]
	[InlineData("2 * 3 * 4 is arithmetic")]
	[InlineData("Globs like src/**/*.cs and **/*.razor stay")]
	[InlineData("A lone ` backtick stays as typed")]
	[InlineData("Home is ~/source, about ~5 minutes")]
	[InlineData("**unclosed bold")]
	[InlineData("<script>alert(1)</script>")]
	public void Parse_LeavesTextWithoutMarkdownAsWritten(string text)
	{
		var inlines = SingleParagraph(text);

		Assert.Equal(text, Assert.IsType<MarkdownTextSpan>(Assert.Single(inlines)).Text);
	}

	[Fact]
	public void Parse_KeepsSingleLineBreaksInAParagraph()
	{
		var inlines = SingleParagraph("First line\nsecond line");

		Assert.Equal("First line\nsecond line", Assert.IsType<MarkdownTextSpan>(Assert.Single(inlines)).Text);
	}

	[Fact]
	public void Parse_ReadsFencedCodeWithItsLanguage()
	{
		var blocks = MarkdownParser.Parse("Build it:\n\n```bash\ndotnet build\n  -v q\n```\nDone.");

		Assert.Collection(blocks,
			block => Assert.IsType<MarkdownParagraph>(block),
			block =>
			{
				var code = Assert.IsType<MarkdownCodeBlock>(block);
				Assert.Equal("bash", code.Language);
				Assert.Equal("dotnet build\n  -v q", code.Code);
			},
			block => Assert.IsType<MarkdownParagraph>(block));
	}

	[Fact]
	public void Parse_RunsAnUnclosedFenceToTheEnd()
	{
		var code = Assert.IsType<MarkdownCodeBlock>(Assert.Single(MarkdownParser.Parse("```\nstill **streaming**\n- not a list")));

		Assert.Null(code.Language);
		Assert.Equal("still **streaming**\n- not a list", code.Code);
	}

	[Fact]
	public void Parse_ReadsHeadingsAndRules()
	{
		var blocks = MarkdownParser.Parse("## Summary ##\ntext\n\n---\n#hashtag");

		Assert.Collection(blocks,
			block =>
			{
				var heading = Assert.IsType<MarkdownHeading>(block);
				Assert.Equal(2, heading.Level);
				Assert.Equal("Summary", Assert.IsType<MarkdownTextSpan>(Assert.Single(heading.Inlines)).Text);
			},
			block => Assert.IsType<MarkdownParagraph>(block),
			block => Assert.IsType<MarkdownRule>(block),
			block => Assert.Equal("#hashtag", Assert.IsType<MarkdownTextSpan>(Assert.Single(Assert.IsType<MarkdownParagraph>(block).Inlines)).Text));
	}

	[Fact]
	public void Parse_ReadsAListStraightAfterAParagraphWithNestedItems()
	{
		var blocks = MarkdownParser.Parse("What changed:\n- Parser\n  - inline code\n  - lists\n- Styles\nAfter the list");

		Assert.Equal(3, blocks.Count);
		var list = Assert.IsType<MarkdownList>(blocks[1]);
		Assert.False(list.Ordered);
		Assert.Equal(2, list.Items.Count);
		var nested = Assert.IsType<MarkdownList>(list.Items[0].Blocks[1]);
		Assert.Equal(2, nested.Items.Count);
		Assert.Equal("After the list", Assert.IsType<MarkdownTextSpan>(Assert.Single(Assert.IsType<MarkdownParagraph>(blocks[2]).Inlines)).Text);
	}

	[Fact]
	public void Parse_KeepsOrderedListNumbersAcrossBlankLinesAndInterruptions()
	{
		var blocks = MarkdownParser.Parse("1. First\n\n   More on first\n\n2. Second\n   - detail\n\nA note\n\n3. Third");

		var first = Assert.IsType<MarkdownList>(blocks[0]);
		Assert.True(first.Ordered);
		Assert.Equal(1, first.Start);
		Assert.Equal(2, first.Items.Count);
		Assert.Equal(2, first.Items[0].Blocks.Count);
		Assert.IsType<MarkdownList>(first.Items[1].Blocks[1]);
		Assert.IsType<MarkdownParagraph>(blocks[1]);
		Assert.Equal(3, Assert.IsType<MarkdownList>(blocks[2]).Start);
	}

	[Fact]
	public void Parse_ReadsTaskItems()
	{
		var list = Assert.IsType<MarkdownList>(Assert.Single(MarkdownParser.Parse("- [x] Build\n- [ ] Test")));

		Assert.Equal([true, false], list.Items.Select(item => item.Checked));
		Assert.Equal("Test", Assert.IsType<MarkdownTextSpan>(Assert.Single(Assert.IsType<MarkdownParagraph>(list.Items[1].Blocks[0]).Inlines)).Text);
	}

	[Fact]
	public void Parse_ReadsTablesWithAlignment()
	{
		var table = Assert.IsType<MarkdownTable>(Assert.Single(MarkdownParser.Parse("| File | Lines |\n|:---|---:|\n| `a.cs` | 12 |\n| b \\| c | 3 |")));

		Assert.Equal([MarkdownAlignment.Left, MarkdownAlignment.Right], table.Alignments);
		Assert.Equal(2, table.Rows.Count);
		Assert.IsType<MarkdownCodeSpan>(Assert.Single(table.Rows[0][0]));
		Assert.Equal("b | c", Assert.IsType<MarkdownTextSpan>(Assert.Single(table.Rows[1][0])).Text);
	}

	[Fact]
	public void Parse_ReadsQuotes()
	{
		var quote = Assert.IsType<MarkdownQuote>(Assert.Single(MarkdownParser.Parse("> **Note:** read this\n> twice")));

		Assert.IsType<MarkdownParagraph>(Assert.Single(quote.Blocks));
	}

	[Theory]
	[InlineData("[docs](https://example.com/a_b)", "https://example.com/a_b", true)]
	[InlineData("[ChatMessage.razor](src/Components/ChatMessage.razor#L12)", "src/Components/ChatMessage.razor#L12", false)]
	[InlineData("[click](javascript:alert(1))", "javascript:alert(1)", false)]
	public void Parse_OnlyNavigatesToWebLinks(string text, string url, bool navigable)
	{
		var link = Assert.IsType<MarkdownLink>(Assert.Single(SingleParagraph(text)));

		Assert.Equal(url, link.Url);
		Assert.Equal(navigable, link.IsNavigable);
	}

	[Fact]
	public void Parse_LinksBareUrlsWithoutTheirTrailingPunctuation()
	{
		var inlines = SingleParagraph("Opened (https://github.com/o/r/pull/12).");

		var link = Assert.IsType<MarkdownLink>(inlines[1]);
		Assert.Equal("https://github.com/o/r/pull/12", link.Url);
		Assert.Equal(").", Assert.IsType<MarkdownTextSpan>(inlines[2]).Text);
	}

	[Fact]
	public void Parse_StaysFastOnUnmatchedDelimiters()
	{
		var text = string.Concat(Enumerable.Repeat("*a `b [c ~~d ", 20_000));

		var stopwatch = Stopwatch.StartNew();
		MarkdownParser.Parse(text);

		Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Parsing took {stopwatch.Elapsed}.");
	}

	[Fact]
	public async Task RenderedAgentMessage_StylesMarkdownAndKeepsHtmlAsText()
	{
		var html = await RenderChatMessageAsync(MessageRole.Assistant,
			"## Done\nRan `dotnet test` **green**.\n- one\n- two\n\n<b>raw</b>");

		Assert.Contains("<h4>Done</h4>", html);
		Assert.Contains("<code>dotnet test</code>", html);
		Assert.Contains("<strong>green</strong>", html);
		Assert.Contains("<li><span class=\"white-space-pre-wrap\">one</span></li>", html);
		Assert.Contains("&lt;b&gt;raw&lt;/b&gt;", html);
		Assert.DoesNotContain("<b>raw</b>", html);
	}

	[Fact]
	public void MarkdownView_ReRendersNewTextAsAFreshRenderWould()
	{
		string[] texts =
		[
			"plain",
			"**bold** plain",
			"plain",
			"- one\n- two\n  - nested",
			"| a | b |\n|---|:-:|\n| `1` | [x](https://example.com) |",
			"## Heading\n```\ncode\n```",
			"> quote with *em* and ~~gone~~",
			"plain"
		];
		using var context = new BunitContext();
		var cut = context.Render<MarkdownView>(parameters => parameters.Add(view => view.Text, texts[0]));

		foreach (var text in texts.Skip(1))
		{
			cut.Render(parameters => parameters.Add(view => view.Text, text));
			var fresh = context.Render<MarkdownView>(parameters => parameters.Add(view => view.Text, text));

			cut.MarkupMatches(fresh.Markup);
		}
	}

	[Fact]
	public async Task RenderedUserMessage_StaysAsTyped()
	{
		var html = await RenderChatMessageAsync(MessageRole.User, "Use `git` **now**");

		Assert.Contains("**now**", html);
		Assert.DoesNotContain("<code>", html);
		Assert.DoesNotContain("<strong>", html);
	}

	private static IReadOnlyList<MarkdownInline> SingleParagraph(string text)
		=> Assert.IsType<MarkdownParagraph>(Assert.Single(MarkdownParser.Parse(text))).Inlines;

	private static void AssertEmphasis(MarkdownInline inline, MarkdownEmphasisKind kind, string text)
	{
		var emphasis = Assert.IsType<MarkdownEmphasis>(inline);
		Assert.Equal(kind, emphasis.Kind);
		Assert.Equal(text, Assert.IsType<MarkdownTextSpan>(Assert.Single(emphasis.Children)).Text);
	}

	private static async Task<string> RenderChatMessageAsync(MessageRole role, string content)
	{
		var services = new ServiceCollection();
		services.AddLogging();

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		return await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(ChatMessage.Role)] = role,
				[nameof(ChatMessage.Content)] = content,
				[nameof(ChatMessage.Source)] = role == MessageRole.User ? MessageSource.User : MessageSource.Provider,
				[nameof(ChatMessage.Timestamp)] = DateTime.UtcNow
			});

			var output = await renderer.RenderComponentAsync<ChatMessage>(parameters);
			return output.ToHtmlString();
		});
	}
}

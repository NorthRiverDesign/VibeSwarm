using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VibeSwarm.Client.Components.Chat;

/// <summary>
/// Shows an agent's message with its Markdown styled: code, emphasis, headings, lists, quotes,
/// tables and links. It builds elements itself rather than emitting HTML, so whatever the agent
/// writes, tags included, stays text. It parses only when <see cref="Text"/> changes.
/// </summary>
public sealed class MarkdownView : ComponentBase
{
	[Parameter]
	public string? Text { get; set; }

	/// <summary>Extra classes for the wrapper, such as <c>fst-italic</c> for thinking.</summary>
	[Parameter]
	public string? Class { get; set; }

	private string? _parsedText;
	private IReadOnlyList<MarkdownBlock> _blocks = [];

	protected override void OnParametersSet()
	{
		if (string.Equals(Text, _parsedText, StringComparison.Ordinal))
			return;

		_blocks = MarkdownParser.Parse(Text);
		_parsedText = Text;
	}

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		builder.OpenElement(0, "div");
		builder.AddAttribute(1, "class", string.IsNullOrWhiteSpace(Class)
			? "chat-markdown prose max-w-100 min-w-0 lh-md"
			: $"chat-markdown prose max-w-100 min-w-0 lh-md {Class}");
		builder.OpenRegion(2);
		RenderBlocks(builder, _blocks);
		builder.CloseRegion();
		builder.CloseElement();
	}

	private static void RenderBlocks(RenderTreeBuilder builder, IReadOnlyList<MarkdownBlock> blocks)
	{
		foreach (var block in blocks)
		{
			builder.OpenRegion(0);
			RenderBlock(builder, block);
			builder.CloseRegion();
		}
	}

	private static void RenderBlock(RenderTreeBuilder builder, MarkdownBlock block)
	{
		switch (block)
		{
			case MarkdownParagraph paragraph:
				builder.OpenElement(0, "p");
				builder.AddAttribute(1, "class", "white-space-pre-wrap");
				RenderInlines(builder, paragraph.Inlines, insideLink: false);
				builder.CloseElement();
				break;

			case MarkdownHeading heading:
				// The page owns h1 and h2; a message's headings sit below them on the app's scale.
				builder.OpenElement(10, heading.Level switch { 1 => "h3", 2 => "h4", 3 => "h5", _ => "h6" });
				RenderInlines(builder, heading.Inlines, insideLink: false);
				builder.CloseElement();
				break;

			case MarkdownCodeBlock code:
				builder.OpenElement(20, "pre");
				builder.AddAttribute(21, "class", "white-space-pre-wrap m-0 p-3 rounded small text-break overflow-auto");
				builder.OpenElement(22, "code");
				if (!string.IsNullOrEmpty(code.Language))
					builder.AddAttribute(23, "data-language", code.Language);
				builder.AddContent(24, code.Code);
				builder.CloseElement();
				builder.CloseElement();
				break;

			case MarkdownList list:
				builder.OpenElement(30, list.Ordered ? "ol" : "ul");
				if (list.Ordered && list.Start != 1)
					builder.AddAttribute(31, "start", list.Start);
				foreach (var item in list.Items)
				{
					builder.OpenElement(32, "li");
					if (item.Checked is { } isChecked)
					{
						builder.AddAttribute(33, "data-task", isChecked ? "done" : "todo");
						builder.OpenElement(34, "i");
						builder.AddAttribute(35, "class", isChecked ? "bi bi-check-square fg-success me-1" : "bi bi-square fg-2 me-1");
						builder.AddAttribute(36, "role", "img");
						builder.AddAttribute(37, "aria-label", isChecked ? "Done" : "Not done");
						builder.CloseElement();
					}

					builder.OpenRegion(38);
					RenderListItem(builder, item);
					builder.CloseRegion();
					builder.CloseElement();
				}

				builder.CloseElement();
				break;

			case MarkdownQuote quote:
				builder.OpenElement(40, "blockquote");
				builder.OpenRegion(41);
				RenderBlocks(builder, quote.Blocks);
				builder.CloseRegion();
				builder.CloseElement();
				break;

			case MarkdownRule:
				builder.OpenElement(50, "hr");
				builder.CloseElement();
				break;

			case MarkdownTable table:
				builder.OpenRegion(60);
				RenderTable(builder, table);
				builder.CloseRegion();
				break;
		}
	}

	// An item that is one line of text reads inline beside its marker; anything more lays out
	// as blocks.
	private static void RenderListItem(RenderTreeBuilder builder, MarkdownListItem item)
	{
		if (item.Blocks.Count > 0 && item.Blocks[0] is MarkdownParagraph lead)
		{
			builder.OpenElement(0, "span");
			builder.AddAttribute(1, "class", "white-space-pre-wrap");
			RenderInlines(builder, lead.Inlines, insideLink: false);
			builder.CloseElement();
			builder.OpenRegion(2);
			RenderBlocks(builder, item.Blocks.Skip(1).ToList());
			builder.CloseRegion();
			return;
		}

		builder.OpenRegion(3);
		RenderBlocks(builder, item.Blocks);
		builder.CloseRegion();
	}

	private static void RenderTable(RenderTreeBuilder builder, MarkdownTable table)
	{
		// A wide table scrolls inside the bubble instead of widening the page.
		builder.OpenElement(0, "div");
		builder.AddAttribute(1, "class", "overflow-auto min-w-0");
		builder.OpenElement(2, "table");
		builder.OpenElement(3, "thead");
		builder.OpenElement(4, "tr");
		for (var column = 0; column < table.Header.Count; column++)
			RenderCell(builder, "th", table.Header[column], table.Alignments[column]);
		builder.CloseElement();
		builder.CloseElement();

		if (table.Rows.Count > 0)
		{
			builder.OpenElement(5, "tbody");
			foreach (var row in table.Rows)
			{
				builder.OpenElement(6, "tr");
				for (var column = 0; column < row.Count; column++)
					RenderCell(builder, "td", row[column], table.Alignments[column]);
				builder.CloseElement();
			}

			builder.CloseElement();
		}

		builder.CloseElement();
		builder.CloseElement();
	}

	private static void RenderCell(RenderTreeBuilder builder, string tag, IReadOnlyList<MarkdownInline> inlines, MarkdownAlignment alignment)
	{
		builder.OpenElement(0, tag);
		var alignClass = alignment switch
		{
			MarkdownAlignment.Center => "text-center",
			MarkdownAlignment.Right => "text-end",
			_ => null
		};
		if (alignClass != null)
			builder.AddAttribute(1, "class", alignClass);
		builder.OpenRegion(2);
		RenderInlines(builder, inlines, insideLink: false);
		builder.CloseRegion();
		builder.CloseElement();
	}

	private static void RenderInlines(RenderTreeBuilder builder, IReadOnlyList<MarkdownInline> inlines, bool insideLink)
	{
		foreach (var inline in inlines)
		{
			builder.OpenRegion(0);
			RenderInline(builder, inline, insideLink);
			builder.CloseRegion();
		}
	}

	private static void RenderInline(RenderTreeBuilder builder, MarkdownInline inline, bool insideLink)
	{
		switch (inline)
		{
			case MarkdownTextSpan span:
				builder.AddContent(0, span.Text);
				break;

			case MarkdownCodeSpan code:
				builder.OpenElement(10, "code");
				builder.AddContent(11, code.Code);
				builder.CloseElement();
				break;

			case MarkdownEmphasis emphasis:
				builder.OpenRegion(20);
				RenderEmphasis(builder, emphasis, insideLink);
				builder.CloseRegion();
				break;

			case MarkdownLink link when link.IsNavigable && !insideLink:
				builder.OpenElement(30, "a");
				builder.AddAttribute(31, "href", link.Url);
				builder.AddAttribute(32, "target", "_blank");
				builder.AddAttribute(33, "rel", "noopener noreferrer");
				builder.OpenRegion(34);
				RenderInlines(builder, link.Children, insideLink: true);
				builder.CloseRegion();
				builder.CloseElement();
				break;

			case MarkdownLink link:
				// A file path or other target the browser can't open: keep the label, and the
				// target on hover.
				builder.OpenElement(40, "span");
				builder.AddAttribute(41, "title", link.Url);
				builder.OpenRegion(42);
				RenderInlines(builder, link.Children, insideLink);
				builder.CloseRegion();
				builder.CloseElement();
				break;
		}
	}

	private static void RenderEmphasis(RenderTreeBuilder builder, MarkdownEmphasis emphasis, bool insideLink)
	{
		var tag = emphasis.Kind switch
		{
			MarkdownEmphasisKind.Italic => "em",
			MarkdownEmphasisKind.Strikethrough => "del",
			_ => "strong"
		};

		builder.OpenElement(0, tag);
		if (emphasis.Kind == MarkdownEmphasisKind.BoldItalic)
			builder.OpenElement(1, "em");
		builder.OpenRegion(2);
		RenderInlines(builder, emphasis.Children, insideLink);
		builder.CloseRegion();
		if (emphasis.Kind == MarkdownEmphasisKind.BoldItalic)
			builder.CloseElement();
		builder.CloseElement();
	}
}

using System.Text;

namespace VibeSwarm.Client.Components.Chat;

/// <summary>A block of an agent's Markdown message, as <see cref="MarkdownParser"/> reads it.</summary>
public abstract record MarkdownBlock;

/// <summary>Running text. Its single line breaks are kept, as the agent wrote them.</summary>
public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

/// <summary>A fenced code block; one left open (a message still streaming) runs to the end.</summary>
public sealed record MarkdownCodeBlock(string? Language, string Code) : MarkdownBlock;

public sealed record MarkdownList(bool Ordered, int Start, IReadOnlyList<MarkdownListItem> Items) : MarkdownBlock;

/// <summary>A list item; <see cref="Checked"/> is set for a task item (<c>- [ ]</c> or <c>- [x]</c>).</summary>
public sealed record MarkdownListItem(bool? Checked, IReadOnlyList<MarkdownBlock> Blocks);

public sealed record MarkdownQuote(IReadOnlyList<MarkdownBlock> Blocks) : MarkdownBlock;

public sealed record MarkdownRule : MarkdownBlock;

public sealed record MarkdownTable(
	IReadOnlyList<MarkdownAlignment> Alignments,
	IReadOnlyList<IReadOnlyList<MarkdownInline>> Header,
	IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows) : MarkdownBlock;

public enum MarkdownAlignment
{
	None,
	Left,
	Center,
	Right
}

/// <summary>A span of text inside a block.</summary>
public abstract record MarkdownInline;

public sealed record MarkdownTextSpan(string Text) : MarkdownInline;

public sealed record MarkdownCodeSpan(string Code) : MarkdownInline;

public sealed record MarkdownEmphasis(MarkdownEmphasisKind Kind, IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public enum MarkdownEmphasisKind
{
	Italic,
	Bold,
	BoldItalic,
	Strikethrough
}

/// <summary>
/// A link. Only web and mail addresses are <see cref="IsNavigable"/>; any other target, such as
/// a file path in the agent's checkout, shows as its text.
/// </summary>
public sealed record MarkdownLink(string Url, IReadOnlyList<MarkdownInline> Children) : MarkdownInline
{
	public bool IsNavigable => MarkdownParser.IsNavigableUrl(Url);
}

/// <summary>
/// Reads the Markdown that coding agents write (fenced code, inline code, bold and italic,
/// headings, lists, quotes, tables and links) into blocks for <see cref="MarkdownView"/>.
/// It is deliberately forgiving and conservative: text it doesn't recognise stays literal, a
/// lone backtick or <c>**</c> is just a character, and <c>_</c> never means emphasis, so
/// <c>snake_case</c> and <c>__init__.py</c> read as written. Raw HTML is never interpreted.
/// </summary>
public static class MarkdownParser
{
	// Quotes and lists nest by recursion; past this depth the rest reads as plain text.
	private const int MaxDepth = 8;

	public static IReadOnlyList<MarkdownBlock> Parse(string? text)
	{
		if (string.IsNullOrEmpty(text))
			return [];

		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		for (var index = 0; index < lines.Length; index++)
			lines[index] = ExpandLeadingTabs(lines[index]);

		return ParseBlocks(lines, 0);
	}

	public static IReadOnlyList<MarkdownInline> ParseInlines(string text)
		=> new InlineParser(text).Parse(0, text.Length);

	internal static bool IsNavigableUrl(string url)
		=> url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
			|| url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
			|| url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

	private static List<MarkdownBlock> ParseBlocks(IReadOnlyList<string> lines, int depth)
	{
		var blocks = new List<MarkdownBlock>();
		if (depth >= MaxDepth)
		{
			var plain = string.Join('\n', lines).Trim('\n');
			if (plain.Length > 0)
				blocks.Add(new MarkdownParagraph([new MarkdownTextSpan(plain)]));
			return blocks;
		}

		var index = 0;
		while (index < lines.Count)
		{
			var line = lines[index];
			if (IsBlank(line))
			{
				index++;
				continue;
			}

			if (TryOpenFence(line, out var fence))
			{
				var code = new List<string>();
				index++;
				while (index < lines.Count && !IsClosingFence(lines[index], fence))
				{
					code.Add(RemoveIndent(lines[index], fence.Indent));
					index++;
				}

				index++;
				blocks.Add(new MarkdownCodeBlock(fence.Language, string.Join('\n', code)));
				continue;
			}

			if (TryHeading(line, out var level, out var headingText))
			{
				blocks.Add(new MarkdownHeading(level, ParseInlines(headingText)));
				index++;
				continue;
			}

			if (IsRule(line))
			{
				blocks.Add(new MarkdownRule());
				index++;
				continue;
			}

			if (TryQuote(line, out _))
			{
				var quoted = new List<string>();
				while (index < lines.Count && TryQuote(lines[index], out var content))
				{
					quoted.Add(content);
					index++;
				}

				blocks.Add(new MarkdownQuote(ParseBlocks(quoted, depth + 1)));
				continue;
			}

			if (TryTable(lines, index, out var table, out var next))
			{
				blocks.Add(table);
				index = next;
				continue;
			}

			if (TryListMarker(line, out var marker))
			{
				blocks.Add(ParseList(lines, ref index, marker, depth));
				continue;
			}

			// A paragraph runs until a blank line or the start of another block, so a list
			// straight after "Here's what changed:" is still a list.
			var paragraph = new StringBuilder(line.TrimEnd());
			index++;
			while (index < lines.Count && !IsBlank(lines[index]) && !StartsBlock(lines, index))
			{
				paragraph.Append('\n').Append(lines[index].TrimEnd());
				index++;
			}

			blocks.Add(new MarkdownParagraph(ParseInlines(paragraph.ToString())));
		}

		return blocks;
	}

	private static bool StartsBlock(IReadOnlyList<string> lines, int index)
	{
		var line = lines[index];
		return TryOpenFence(line, out _)
			|| TryHeading(line, out _, out _)
			|| IsRule(line)
			|| TryQuote(line, out _)
			|| TryListMarker(line, out _)
			|| TryTable(lines, index, out _, out _);
	}

	private static MarkdownList ParseList(IReadOnlyList<string> lines, ref int index, ListMarker first, int depth)
	{
		var items = new List<MarkdownListItem>();
		var marker = first;
		while (true)
		{
			var itemLines = new List<string> { marker.Content };
			index++;
			ListMarker? sibling = null;
			while (index < lines.Count)
			{
				var line = lines[index];
				if (IsBlank(line))
				{
					// A blank line ends the item unless what follows is indented under it, or is
					// the next item of the same list.
					var ahead = index + 1;
					while (ahead < lines.Count && IsBlank(lines[ahead]))
						ahead++;

					if (ahead < lines.Count && Indent(lines[ahead]) > marker.Indent)
					{
						for (; index < ahead; index++)
							itemLines.Add(string.Empty);
						continue;
					}

					if (ahead < lines.Count
						&& TryListMarker(lines[ahead], out var afterBlank)
						&& afterBlank.Ordered == marker.Ordered
						&& afterBlank.Indent <= marker.Indent)
					{
						index = ahead;
						sibling = afterBlank;
					}

					break;
				}

				var indent = Indent(line);
				if (TryListMarker(line, out var nested))
				{
					// Agents indent sub-items by two or three spaces whatever the parent's marker
					// width, so either reads as nested.
					if (indent >= Math.Min(marker.ContentOffset, marker.Indent + 2))
					{
						itemLines.Add(RemoveIndent(line, Math.Min(indent, marker.ContentOffset)));
						index++;
						continue;
					}

					if (nested.Ordered == marker.Ordered)
						sibling = nested;
					break;
				}

				if (indent <= marker.Indent)
					break;

				itemLines.Add(RemoveIndent(line, Math.Min(indent, marker.ContentOffset)));
				index++;
			}

			items.Add(BuildItem(itemLines, depth));
			if (sibling is null)
				break;
			marker = sibling.Value;
		}

		return new MarkdownList(first.Ordered, first.Number, items);
	}

	private static MarkdownListItem BuildItem(List<string> lines, int depth)
	{
		bool? isChecked = null;
		var first = lines[0];
		if (first.Length >= 3 && first[0] == '[' && first[2] == ']' && (first.Length == 3 || first[3] == ' ')
			&& first[1] is ' ' or 'x' or 'X')
		{
			isChecked = first[1] != ' ';
			lines[0] = first.Length > 3 ? first[4..] : string.Empty;
		}

		return new MarkdownListItem(isChecked, ParseBlocks(lines, depth + 1));
	}

	private readonly record struct ListMarker(int Indent, bool Ordered, int Number, int ContentOffset, string Content);

	private static bool TryListMarker(string line, out ListMarker marker)
	{
		marker = default;
		var indent = Indent(line);
		var position = indent;
		if (position >= line.Length)
			return false;

		bool ordered;
		var number = 1;
		if (line[position] is '-' or '*' or '+')
		{
			ordered = false;
			position++;
		}
		else
		{
			var digitsStart = position;
			while (position < line.Length && position - digitsStart < 9 && char.IsAsciiDigit(line[position]))
				position++;

			if (position == digitsStart || position >= line.Length || line[position] is not ('.' or ')'))
				return false;

			ordered = true;
			number = int.Parse(line.AsSpan(digitsStart, position - digitsStart));
			position++;
		}

		var markerEnd = position;
		while (position < line.Length && line[position] == ' ')
			position++;

		var spaces = position - markerEnd;
		if (position < line.Length && spaces == 0)
			return false;

		// A marker with nothing after it ("-", "2024.") is a character, not an empty item.
		var rest = line[position..].TrimEnd();
		if (rest.Length == 0)
			return false;

		// Five or more spaces after the marker is indented content: the item starts one space in.
		var contentOffset = spaces > 4 ? markerEnd + 1 : position;
		var content = spaces > 4 ? line[(markerEnd + 1)..].TrimEnd() : rest;
		marker = new ListMarker(indent, ordered, number, contentOffset, content);
		return true;
	}

	private readonly record struct Fence(int Indent, char Character, int Length, string? Language);

	private static bool TryOpenFence(string line, out Fence fence)
	{
		fence = default;
		var indent = Indent(line);
		if (indent > 3 || indent >= line.Length || line[indent] is not ('`' or '~'))
			return false;

		var character = line[indent];
		var length = RunLength(line, indent, character);
		if (length < 3)
			return false;

		var info = line[(indent + length)..].Trim();
		// "```code```" on one line is inline code, not a fence.
		if (character == '`' && info.Contains('`'))
			return false;

		var language = info.Length == 0 ? null : info.Split(' ', 2)[0];
		fence = new Fence(indent, character, length, language);
		return true;
	}

	private static bool IsClosingFence(string line, Fence fence)
	{
		var indent = Indent(line);
		if (indent > 3 || indent >= line.Length || line[indent] != fence.Character)
			return false;

		var length = RunLength(line, indent, fence.Character);
		return length >= fence.Length && line[(indent + length)..].Trim().Length == 0;
	}

	private static bool TryHeading(string line, out int level, out string text)
	{
		level = 0;
		text = string.Empty;
		var indent = Indent(line);
		if (indent > 3 || indent >= line.Length || line[indent] != '#')
			return false;

		var hashes = RunLength(line, indent, '#');
		var after = indent + hashes;
		if (hashes > 6 || (after < line.Length && line[after] != ' '))
			return false;

		level = hashes;
		text = line[after..].Trim();
		// A closing run of #s ("## Title ##") isn't part of the title.
		var closing = text.TrimEnd('#');
		if (closing.Length == 0)
			text = string.Empty;
		else if (closing.Length < text.Length && closing[^1] == ' ')
			text = closing.TrimEnd();
		return true;
	}

	private static bool IsRule(string line)
	{
		var trimmed = line.Trim();
		if (Indent(line) > 3 || trimmed.Length < 3 || trimmed[0] is not ('-' or '*' or '_'))
			return false;

		var character = trimmed[0];
		var count = 0;
		foreach (var current in trimmed)
		{
			if (current == character)
				count++;
			else if (current != ' ')
				return false;
		}

		return count >= 3;
	}

	private static bool TryQuote(string line, out string content)
	{
		content = string.Empty;
		var indent = Indent(line);
		if (indent > 3 || indent >= line.Length || line[indent] != '>')
			return false;

		var start = indent + 1;
		if (start < line.Length && line[start] == ' ')
			start++;
		content = line[start..];
		return true;
	}

	private static bool TryTable(IReadOnlyList<string> lines, int index, out MarkdownTable table, out int next)
	{
		table = null!;
		next = index;
		if (index + 1 >= lines.Count || !lines[index].Contains('|') || !lines[index + 1].Contains('|'))
			return false;

		var header = SplitRow(lines[index]);
		var delimiter = SplitRow(lines[index + 1]);
		if (header.Count != delimiter.Count || !TryReadAlignments(delimiter, out var alignments))
			return false;

		var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
		next = index + 2;
		while (next < lines.Count && !IsBlank(lines[next]) && lines[next].Contains('|')
			&& !TryOpenFence(lines[next], out _) && !TryQuote(lines[next], out _) && !TryHeading(lines[next], out _, out _))
		{
			var cells = SplitRow(lines[next]);
			rows.Add([.. Enumerable.Range(0, header.Count).Select(column => ParseInlines(column < cells.Count ? cells[column] : string.Empty))]);
			next++;
		}

		table = new MarkdownTable(alignments, [.. header.Select(ParseInlines)], rows);
		return true;
	}

	private static bool TryReadAlignments(List<string> delimiter, out List<MarkdownAlignment> alignments)
	{
		alignments = new List<MarkdownAlignment>(delimiter.Count);
		foreach (var cell in delimiter)
		{
			var left = cell.StartsWith(':');
			var right = cell.EndsWith(':');
			var dashes = cell.Trim(':');
			if (dashes.Length == 0 || dashes.Any(character => character != '-'))
				return false;

			alignments.Add((left, right) switch
			{
				(true, true) => MarkdownAlignment.Center,
				(true, false) => MarkdownAlignment.Left,
				(false, true) => MarkdownAlignment.Right,
				_ => MarkdownAlignment.None
			});
		}

		return true;
	}

	// Splits "| a | b |" on unescaped pipes; "\|" stays in the cell as "|".
	private static List<string> SplitRow(string line)
	{
		var trimmed = line.Trim();
		if (trimmed.StartsWith('|'))
			trimmed = trimmed[1..];
		if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal))
			trimmed = trimmed[..^1];

		var cells = new List<string>();
		var cell = new StringBuilder();
		for (var index = 0; index < trimmed.Length; index++)
		{
			if (trimmed[index] == '\\' && index + 1 < trimmed.Length && trimmed[index + 1] == '|')
			{
				cell.Append('|');
				index++;
			}
			else if (trimmed[index] == '|')
			{
				cells.Add(cell.ToString().Trim());
				cell.Clear();
			}
			else
			{
				cell.Append(trimmed[index]);
			}
		}

		cells.Add(cell.ToString().Trim());
		return cells;
	}

	private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

	private static int Indent(string line)
	{
		var count = 0;
		while (count < line.Length && line[count] == ' ')
			count++;
		return count;
	}

	private static string RemoveIndent(string line, int columns)
	{
		var remove = 0;
		while (remove < columns && remove < line.Length && line[remove] == ' ')
			remove++;
		return line[remove..];
	}

	private static string ExpandLeadingTabs(string line)
	{
		if (!line.StartsWith('\t') && !line.StartsWith(" \t", StringComparison.Ordinal))
			return line;

		var builder = new StringBuilder();
		var index = 0;
		for (; index < line.Length && line[index] is ' ' or '\t'; index++)
		{
			if (line[index] == '\t')
				builder.Append(' ', 4 - builder.Length % 4);
			else
				builder.Append(' ');
		}

		return builder.Append(line, index, line.Length - index).ToString();
	}

	private static int RunLength(string text, int start, char character, int end = int.MaxValue)
	{
		var limit = Math.Min(end, text.Length);
		var position = start;
		while (position < limit && text[position] == character)
			position++;
		return position - start;
	}

	/// <summary>
	/// Reads spans left to right. Each opener looks ahead for its closer; a search that finds
	/// none is remembered, so text full of unmatched <c>*</c> or backticks stays linear.
	/// </summary>
	private sealed class InlineParser(string text)
	{
		// A link's label or target longer than this is prose with stray brackets.
		private const int MaxLinkPartLength = 2000;

		private readonly Dictionary<(char Character, int Length), (int From, int End)> _misses = [];

		public List<MarkdownInline> Parse(int start, int end)
		{
			var result = new List<MarkdownInline>();
			var buffer = new StringBuilder();
			var index = start;
			while (index < end)
			{
				var character = text[index];
				if (character == '\\' && index + 1 < end && IsAsciiPunctuation(text[index + 1]))
				{
					buffer.Append(text[index + 1]);
					index += 2;
					continue;
				}

				if (character == '`')
				{
					var length = RunLength(text, index, '`', end);
					var close = FindBacktickRun(index + length, end, length);
					if (close >= 0)
					{
						Flush(buffer, result);
						result.Add(new MarkdownCodeSpan(TrimCodeSpan(text[(index + length)..close])));
						index = close + length;
					}
					else
					{
						buffer.Append(text, index, length);
						index += length;
					}

					continue;
				}

				if (character is '*' or '~')
				{
					var length = RunLength(text, index, character, end);
					if (TryEmphasis(index, end, character, length, out var emphasis, out var after))
					{
						Flush(buffer, result);
						result.Add(emphasis);
						index = after;
					}
					else
					{
						buffer.Append(text, index, length);
						index += length;
					}

					continue;
				}

				if (character == '[' || (character == '!' && index + 1 < end && text[index + 1] == '['))
				{
					var labelStart = index + (character == '!' ? 2 : 1);
					if (TryLink(labelStart, end, out var link, out var after))
					{
						Flush(buffer, result);
						result.Add(link);
						index = after;
						continue;
					}

					buffer.Append(character);
					index++;
					continue;
				}

				if (character == '<' && TryAngleLink(index, end, out var angleLink, out var afterAngle))
				{
					Flush(buffer, result);
					result.Add(angleLink);
					index = afterAngle;
					continue;
				}

				if (character is 'h' or 'H' && StartsBareUrl(index, start) && TryBareUrl(index, end, out var url))
				{
					Flush(buffer, result);
					result.Add(new MarkdownLink(url, [new MarkdownTextSpan(url)]));
					index += url.Length;
					continue;
				}

				buffer.Append(character);
				index++;
			}

			Flush(buffer, result);
			return result;
		}

		private static bool IsAsciiPunctuation(char character)
			=> character < 128 && (char.IsPunctuation(character) || char.IsSymbol(character));

		private static void Flush(StringBuilder buffer, List<MarkdownInline> result)
		{
			if (buffer.Length == 0)
				return;
			result.Add(new MarkdownTextSpan(buffer.ToString()));
			buffer.Clear();
		}

		private static string TrimCodeSpan(string code)
		{
			code = code.Replace('\n', ' ');
			return code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0
				? code[1..^1]
				: code;
		}

		private bool TryEmphasis(int index, int end, char character, int length, out MarkdownInline emphasis, out int after)
		{
			emphasis = null!;
			after = index;
			MarkdownEmphasisKind kind;
			if (character == '~')
			{
				// "~~gone~~" only: a single tilde is a home directory or "about".
				if (length != 2)
					return false;
				kind = MarkdownEmphasisKind.Strikethrough;
			}
			else
			{
				switch (length)
				{
					case 1: kind = MarkdownEmphasisKind.Italic; break;
					case 2: kind = MarkdownEmphasisKind.Bold; break;
					case 3: kind = MarkdownEmphasisKind.BoldItalic; break;
					default: return false;
				}
			}

			var contentStart = index + length;
			// An opener must touch the text it emphasises, so "2 * 3" stays arithmetic, and no
			// delimiter touches a slash, so globs such as src/**/*.cs stay paths.
			if (contentStart >= end || char.IsWhiteSpace(text[contentStart]) || text[contentStart] == '/'
				|| (index > 0 && text[index - 1] == '/'))
				return false;

			var close = FindCloser(contentStart, end, character, length);
			if (close < 0)
				return false;

			emphasis = new MarkdownEmphasis(kind, Parse(contentStart, close));
			after = close + length;
			return true;
		}

		// Finds a run of exactly `length` delimiters that follows text, skipping code spans.
		private int FindCloser(int from, int end, char character, int length)
		{
			if (IsKnownMiss(character, length, from, end))
				return -1;

			var position = from;
			while (position < end)
			{
				var current = text[position];
				if (current == '\\')
				{
					position += 2;
					continue;
				}

				if (current == '`')
				{
					var ticks = RunLength(text, position, '`', end);
					var close = FindBacktickRun(position + ticks, end, ticks);
					position = close >= 0 ? close + ticks : position + ticks;
					continue;
				}

				if (current == character)
				{
					var run = RunLength(text, position, character, end);
					if (run == length && !char.IsWhiteSpace(text[position - 1]) && text[position - 1] != '/'
						&& (position + run >= end || text[position + run] != '/'))
						return position;
					position += run;
					continue;
				}

				position++;
			}

			_misses[(character, length)] = (from, end);
			return -1;
		}

		private int FindBacktickRun(int from, int end, int length)
		{
			if (IsKnownMiss('`', length, from, end))
				return -1;

			var position = from;
			while (position < end)
			{
				var found = text.IndexOf('`', position, end - position);
				if (found < 0)
					break;

				var run = RunLength(text, found, '`', end);
				if (run == length)
					return found;
				position = found + run;
			}

			_misses[('`', length)] = (from, end);
			return -1;
		}

		private bool IsKnownMiss(char character, int length, int from, int end)
			=> _misses.TryGetValue((character, length), out var miss) && from >= miss.From && end <= miss.End;

		// [label](target): the label is read as Markdown, the target taken whole.
		private bool TryLink(int labelStart, int end, out MarkdownInline link, out int after)
		{
			link = null!;
			after = labelStart;
			if (IsKnownMiss(']', 0, labelStart, end))
				return false;

			if (text.IndexOf(']', labelStart, end - labelStart) < 0)
			{
				_misses[(']', 0)] = (labelStart, end);
				return false;
			}

			var depth = 0;
			var labelEnd = -1;
			for (var position = labelStart; position < Math.Min(end, labelStart + MaxLinkPartLength); position++)
			{
				var current = text[position];
				if (current == '\\')
					position++;
				else if (current == '[')
					depth++;
				else if (current == ']' && depth-- == 0)
				{
					labelEnd = position;
					break;
				}
			}

			if (labelEnd < 0)
				return false;

			if (labelEnd + 1 >= end || text[labelEnd + 1] != '(')
				return false;

			var targetStart = labelEnd + 2;
			var parentheses = 0;
			var targetEnd = -1;
			for (var position = targetStart; position < Math.Min(end, targetStart + MaxLinkPartLength); position++)
			{
				var current = text[position];
				if (char.IsWhiteSpace(current))
					return false;
				if (current == '(')
					parentheses++;
				else if (current == ')' && parentheses-- == 0)
				{
					targetEnd = position;
					break;
				}
			}

			if (targetEnd <= targetStart)
				return false;

			var target = text[targetStart..targetEnd].Trim('<', '>');
			var label = labelEnd > labelStart ? Parse(labelStart, labelEnd) : [new MarkdownTextSpan(target)];
			link = new MarkdownLink(target, label);
			after = targetEnd + 1;
			return true;
		}

		private bool TryAngleLink(int index, int end, out MarkdownInline link, out int after)
		{
			link = null!;
			after = index;
			var close = -1;
			for (var position = index + 1; position < end; position++)
			{
				if (text[position] == '>')
				{
					close = position;
					break;
				}

				if (char.IsWhiteSpace(text[position]) || text[position] == '<')
					return false;
			}

			if (close < 0)
				return false;

			var url = text[(index + 1)..close];
			if (!IsNavigableUrl(url) || url.Length <= "https://".Length)
				return false;

			link = new MarkdownLink(url, [new MarkdownTextSpan(url)]);
			after = close + 1;
			return true;
		}

		private bool StartsBareUrl(int index, int start)
			=> index == start || char.IsWhiteSpace(text[index - 1]) || text[index - 1] is '(' or '*' or '~' or '"' or '\'';

		private bool TryBareUrl(int index, int end, out string url)
		{
			url = string.Empty;
			var rest = text.AsSpan(index, end - index);
			var scheme = rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8
				: rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7
				: 0;
			if (scheme == 0)
				return false;

			var length = scheme;
			while (length < rest.Length && !char.IsWhiteSpace(rest[length]) && rest[length] is not ('<' or '>' or '`' or '"'))
				length++;

			// Trailing punctuation ends the sentence, not the address; a ")" stays only when it
			// closes a "(" inside the address.
			while (length > scheme)
			{
				var last = rest[length - 1];
				if (last is '.' or ',' or ':' or ';' or '!' or '?' or '*' or '~' or '\'' or ']')
				{
					length--;
					continue;
				}

				if (last == ')' && rest[..length].Count('(') < rest[..length].Count(')'))
				{
					length--;
					continue;
				}

				break;
			}

			if (length == scheme)
				return false;

			url = rest[..length].ToString();
			return true;
		}
	}
}

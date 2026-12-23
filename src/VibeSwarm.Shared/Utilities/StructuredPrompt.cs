using System.Text.RegularExpressions;

namespace VibeSwarm.Shared.Utilities;

/// <summary>One piece of a prompt: the text inside a tag, or loose text when the tag is null.</summary>
public sealed record PromptSection(string? Tag, string Text);

/// <summary>
/// Reads and writes prompts made of flat XML tags, such as one summary and several objectives. The
/// prompt is still plain text for a model to read, so nothing inside a tag is escaped.
/// </summary>
public static partial class StructuredPrompt
{
	public const string SummaryTag = "summary";
	public const string GoalTag = "goal";
	public const string ContextTag = "context";
	public const string ObjectiveTag = "objective";

	// A section starts its line and ends it (or runs straight into the next tag), so markup
	// mentioned mid-sentence stays part of the text around it.
	[GeneratedRegex(@"(?:^|\G)[ \t]*<(?<tag>[A-Za-z][\w-]*)>(?<text>.*?)</\k<tag>>(?=[ \t]*(?:$|<[A-Za-z]))",
		RegexOptions.Multiline | RegexOptions.Singleline)]
	private static partial Regex TaggedSection();

	/// <summary>The prompt's sections in order, with any text outside a tag as sections of its own.</summary>
	public static IReadOnlyList<PromptSection> Parse(string? prompt)
	{
		var text = (prompt ?? string.Empty).Replace("\r\n", "\n");
		var sections = new List<PromptSection>();
		var position = 0;
		foreach (Match match in TaggedSection().Matches(text))
		{
			AddLooseText(text[position..match.Index]);
			sections.Add(new PromptSection(match.Groups["tag"].Value, match.Groups["text"].Value.Trim()));
			position = match.Index + match.Length;
		}

		AddLooseText(text[position..]);
		return sections;

		void AddLooseText(string loose)
		{
			if (!string.IsNullOrWhiteSpace(loose))
			{
				sections.Add(new PromptSection(null, loose.Trim()));
			}
		}
	}

	/// <summary>Writes one tag per section, leaving out empty ones. Text of several lines gets lines of its own.</summary>
	public static string Build(IEnumerable<PromptSection> sections)
		=> string.Join('\n', sections
			.Where(section => !string.IsNullOrWhiteSpace(section.Text))
			.Select(section => Write(section.Tag, section.Text.Trim())));

	/// <summary>Whether the whole prompt is a flat list of tags, with no loose text and no tags inside tags.</summary>
	public static bool IsStructured(string? prompt)
	{
		var sections = Parse(prompt);
		return sections.Count > 0
			&& sections.All(section => section.Tag != null && Parse(section.Text).All(inner => inner.Tag == null));
	}

	/// <summary>
	/// The words that name the task, for titles and one-line excerpts: the summary of a prompt that
	/// opens with a tag, else its goal or first section. Any other prompt is returned as it is.
	/// </summary>
	public static string GetHeadline(string? prompt)
	{
		var sections = Parse(prompt);
		if (sections.Count == 0 || sections[0].Tag == null)
		{
			return prompt?.Trim() ?? string.Empty;
		}

		var headline = Find(SummaryTag) ?? Find(GoalTag) ?? sections.FirstOrDefault(section => section.Text.Length > 0);
		return headline == null ? string.Empty : GetHeadline(headline.Text);

		PromptSection? Find(string tag) => sections.FirstOrDefault(section => section.Text.Length > 0 && Is(section, tag));
	}

	/// <summary>The text of each objective, in order.</summary>
	public static IReadOnlyList<string> GetObjectives(string? prompt)
		=> Parse(prompt)
			.Where(section => section.Text.Length > 0 && Is(section, ObjectiveTag))
			.Select(section => section.Text)
			.ToList();

	private static bool Is(PromptSection section, string tag)
		=> string.Equals(section.Tag, tag, StringComparison.OrdinalIgnoreCase);

	private static string Write(string? tag, string text)
	{
		if (tag == null)
		{
			return text;
		}

		return text.Contains('\n') ? $"<{tag}>\n{text}\n</{tag}>" : $"<{tag}>{text}</{tag}>";
	}
}

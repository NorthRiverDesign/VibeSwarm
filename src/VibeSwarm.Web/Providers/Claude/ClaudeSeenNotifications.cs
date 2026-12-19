using System.Text.Json;
using System.Text.RegularExpressions;
using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Providers.Claude;

/// <summary>
/// Reads the notices Claude Code has shown on this host from <c>seenNotifications</c> in its
/// global config (<c>~/.claude.json</c>).
/// </summary>
/// <remarks>
/// Some of Claude Code's announcements may never reach headless output. "Advisor is deprecated and
/// turns off on ..." (2.1.353) wasn't found in any stored job output or session transcript on the
/// host where it was seen; the lasting trace was the key the CLI files once it has shown it,
/// <c>"advisor-deprecated-2027-01-05-unattended": 1</c>. Jobs and interactive sessions on the host
/// share the file, so reading it catches a notice whichever of them saw it first. Only keys that
/// name a retirement are taken; the rest are badges and tips.
/// </remarks>
internal static partial class ClaudeSeenNotifications
{
	internal const string PropertyName = "seenNotifications";
	internal const string Source = "seenNotifications";

	/// <summary>
	/// The deprecation notices among the keys in <paramref name="configJson"/>. Malformed JSON
	/// gives none.
	/// </summary>
	internal static IReadOnlyList<HarnessNotice> Parse(string? configJson)
	{
		if (string.IsNullOrWhiteSpace(configJson))
		{
			return [];
		}

		try
		{
			using var document = JsonDocument.Parse(configJson, new JsonDocumentOptions
			{
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip,
			});
			if (document.RootElement.ValueKind != JsonValueKind.Object
				|| !document.RootElement.TryGetProperty(PropertyName, out var seen)
				|| seen.ValueKind != JsonValueKind.Object)
			{
				return [];
			}

			return seen.EnumerateObject()
				.Select(property => FromKey(property.Name))
				.OfType<HarnessNotice>()
				.ToList();
		}
		catch (JsonException)
		{
			return [];
		}
	}

	/// <summary>
	/// Reads the file at <paramref name="configFilePath"/>. A missing or unreadable file gives none;
	/// the CLI rewrites it often, so this never locks or writes it.
	/// </summary>
	internal static IReadOnlyList<HarnessNotice> Read(string? configFilePath)
	{
		if (string.IsNullOrWhiteSpace(configFilePath) || !File.Exists(configFilePath))
		{
			return [];
		}

		try
		{
			using var stream = new FileStream(configFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			using var reader = new StreamReader(stream);
			return Parse(reader.ReadToEnd());
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

	/// <summary>
	/// Turns a key such as <c>advisor-deprecated-2027-01-05-unattended</c> into
	/// "Claude Code notice: advisor deprecated (2027-01-05)", or null when the key isn't a retirement.
	/// </summary>
	internal static HarnessNotice? FromKey(string key)
	{
		if (string.IsNullOrWhiteSpace(key) || !RetirementKeyPattern().IsMatch(key))
		{
			return null;
		}

		var date = DatePattern().Match(key);
		var words = DatePattern().Replace(key, " ");
		words = AudienceSuffixPattern().Replace(words, " ");
		words = SeparatorPattern().Replace(words, " ").Trim();
		if (words.Length == 0)
		{
			return null;
		}

		var message = date.Success
			? $"Claude Code notice: {words} ({date.Value})"
			: $"Claude Code notice: {words}";
		return new HarnessNotice(ProviderNoticeKind.Deprecation, message, Source);
	}

	[GeneratedRegex(@"deprecat|sunset|retir|remov|end-of-life|\beol\b|shut-?down|discontinu|closing|closed|closes",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex RetirementKeyPattern();

	[GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
	private static partial Regex DatePattern();

	/// <summary>Who the notice was worded for; the same notice is filed once per audience.</summary>
	[GeneratedRegex(@"(?:^|[-_\s])(?:unattended|interactive|headless|sdk|cli)(?=$|[-_\s])", RegexOptions.IgnoreCase)]
	private static partial Regex AudienceSuffixPattern();

	[GeneratedRegex(@"[-_\s]+")]
	private static partial Regex SeparatorPattern();
}

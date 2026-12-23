using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

public class JobMessage
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Job? Job { get; set; }

    [Required]
    public MessageRole Role { get; set; }

    [Required]
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? ToolName { get; set; }

    /// <summary>
    /// For tool use messages, the tool input (JSON)
    /// </summary>
    public string? ToolInput { get; set; }

    public string? ToolOutput { get; set; }
    public int? TokenCount { get; set; }

    /// <summary>
    /// Where this message originated from. Not persisted — assigned at display time.
    /// </summary>
    [NotMapped]
    public MessageSource Source { get; set; } = MessageSource.System;

	/// <summary>
	/// Severity level for styling. Not persisted — assigned at display time.
	/// </summary>
	[NotMapped]
	public MessageLevel Level { get; set; } = MessageLevel.Normal;

	[NotMapped]
	public MessageDisplayVariant DisplayVariant { get; set; } = MessageDisplayVariant.Standard;

	/// <summary>Files the user attached to this message (a follow-up's pasted images and files), or
	/// the images a tool result returned, such as screenshots.</summary>
	public ICollection<JobMessageAttachment> Attachments { get; set; } = new List<JobMessageAttachment>();
}

/// <summary>
/// A file the user attached to a job message, or an image a tool returned in it. The file lives under the project's git-ignored
/// <c>.vibeswarm/job-attachments</c> folder, at <see cref="RelativePath"/> from the working path.
/// </summary>
public class JobMessageAttachment
{
	public Guid Id { get; set; }
	public Guid JobMessageId { get; set; }

	[JsonIgnore]
	public JobMessage? JobMessage { get; set; }

	[Required]
	[StringLength(ValidationLimits.IdeaAttachmentFileNameMaxLength, MinimumLength = 1)]
	public string FileName { get; set; } = string.Empty;

	[StringLength(ValidationLimits.IdeaAttachmentContentTypeMaxLength)]
	public string? ContentType { get; set; }

	[Required]
	[StringLength(ValidationLimits.IdeaAttachmentRelativePathMaxLength, MinimumLength = 1)]
	public string RelativePath { get; set; } = string.Empty;
	public long SizeBytes { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

	public bool IsImage => ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;
}

public enum MessageRole
{
    User,
    Assistant,
    System,
    ToolUse,
    ToolResult
}

/// <summary>
/// Where a system message originated from.
/// </summary>
public enum MessageSource
{
    /// <summary>The host application (orchestration, status updates).</summary>
    System,
    /// <summary>A CLI coding provider (Claude, Copilot, etc.).</summary>
    Provider,
    /// <summary>User-initiated action.</summary>
    User
}

public enum MessageLevel
{
	Normal,
	Warning,
	Error,
	Success
}

public enum MessageDisplayVariant
{
	Standard,
	Thinking
}

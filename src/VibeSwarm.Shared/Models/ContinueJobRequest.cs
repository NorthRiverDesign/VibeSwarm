namespace VibeSwarm.Shared.Models;

/// <summary>A follow-up for a finished job: the instructions and any files attached to them.</summary>
public sealed class ContinueJobRequest
{
	public string FollowUpPrompt { get; set; } = string.Empty;

	public List<IdeaAttachmentUpload> Attachments { get; set; } = [];
}

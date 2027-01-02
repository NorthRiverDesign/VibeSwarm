using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Keeps the images a run's tools returned, such as screenshots. The provider's output has them
/// only as base64 that is trimmed away, and the agent's own files are often in /tmp, so the ones
/// worth showing on a finished job are written beside the job's other attachments.
/// </summary>
internal static class JobScreenshots
{
	private const string FolderName = "screenshots";

	/// <summary>
	/// Writes the images to the project's VibeSwarm folder and attaches them to their messages, which
	/// the caller saves. Does nothing when the setting is off. A run over the limits keeps its newest images: they show the finished work.
	/// </summary>
	public static async Task AttachAsync(
		VibeSwarmDbContext dbContext,
		Guid jobId,
		IReadOnlyList<(JobMessage Message, IReadOnlyList<ToolResultImage> Images)> results,
		CancellationToken cancellationToken)
	{
		var keep = await dbContext.AppSettings
			.Select(settings => (bool?)settings.KeepJobScreenshots)
			.FirstOrDefaultAsync(cancellationToken);
		if (keep == false)
		{
			return;
		}

		var projectId = await dbContext.Jobs
			.Where(job => job.Id == jobId)
			.Select(job => (Guid?)job.ProjectId)
			.FirstOrDefaultAsync(cancellationToken);
		if (projectId == null)
		{
			return;
		}

		var root = ProjectFiles.Open(projectId.Value);
		var directory = Path.Combine(AttachmentFiles.GetJobDirectory(root, jobId), FolderName);
		var remainingCount = ValidationLimits.JobScreenshotMaxCount;
		var remainingBytes = ValidationLimits.IdeaAttachmentMaxTotalBytes;
		foreach (var (message, images) in results.Reverse())
		{
			var uploads = new List<IdeaAttachmentUpload>();
			foreach (var image in images)
			{
				if (remainingCount == 0
					|| Decode(image) is not { } content
					|| content.LongLength > Math.Min(remainingBytes, ValidationLimits.IdeaAttachmentMaxFileBytes))
				{
					continue;
				}

				remainingCount--;
				remainingBytes -= content.LongLength;
				uploads.Add(new IdeaAttachmentUpload
				{
					FileName = $"screenshot.{image.MediaType["image/".Length..]}",
					ContentType = image.MediaType,
					Content = content
				});
			}

			if (uploads.Count == 0)
			{
				continue;
			}

			foreach (var file in await AttachmentFiles.WriteAsync(root, directory, uploads, cancellationToken))
			{
				message.Attachments.Add(new JobMessageAttachment
				{
					Id = Guid.NewGuid(),
					FileName = file.FileName,
					ContentType = file.ContentType,
					RelativePath = file.RelativePath,
					SizeBytes = file.SizeBytes,
					CreatedAt = message.CreatedAt
				});
			}
		}
	}

	private static byte[]? Decode(ToolResultImage image)
	{
		var buffer = new byte[image.Base64Data.Length / 4 * 3 + 3];
		return Convert.TryFromBase64String(image.Base64Data, buffer, out var length) && length > 0
			? buffer[..length]
			: null;
	}
}

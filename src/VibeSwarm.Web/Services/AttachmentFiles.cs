using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Files a user attaches to an idea or a follow-up: checked against the shared limits, written
/// under the project's git-ignored <c>.vibeswarm</c> folder and listed in the prompt by path.
/// </summary>
internal static class AttachmentFiles
{
	/// <summary>Where a job's follow-up attachments and kept screenshots live, relative to the project's working path.</summary>
	public static readonly string JobAttachmentsFolder = Path.Combine(".vibeswarm", "job-attachments");

	public sealed record StoredFile(string FileName, string? ContentType, string RelativePath, string FullPath, long SizeBytes);

	/// <summary>
	/// Throws a <see cref="ValidationException"/> naming the first upload over the count or size limits.
	/// </summary>
	/// <param name="owners">What the uploads belong to, plural and capitalised ("Ideas").</param>
	/// <param name="owner">The same, singular ("Idea").</param>
	public static void ValidateUploads(IReadOnlyCollection<IdeaAttachmentUpload>? uploads, string owners, string owner)
	{
		if (uploads == null || uploads.Count == 0)
		{
			return;
		}

		if (uploads.Count > ValidationLimits.IdeaAttachmentMaxCount)
		{
			throw new ValidationException($"{owners} can include at most {ValidationLimits.IdeaAttachmentMaxCount} attachments.");
		}

		long totalBytes = 0;
		foreach (var upload in uploads)
		{
			if (upload == null)
			{
				throw new ValidationException("Attachment payload is required.");
			}

			var fileName = Path.GetFileName(upload.FileName?.Trim() ?? string.Empty);
			if (string.IsNullOrWhiteSpace(fileName))
			{
				throw new ValidationException("Attachment file name is required.");
			}

			if (fileName.Length > ValidationLimits.IdeaAttachmentFileNameMaxLength)
			{
				throw new ValidationException($"Attachment file names must be {ValidationLimits.IdeaAttachmentFileNameMaxLength} characters or fewer.");
			}

			if (upload.Content == null || upload.Content.Length == 0)
			{
				throw new ValidationException($"Attachment '{fileName}' is empty.");
			}

			if (upload.Content.LongLength > ValidationLimits.IdeaAttachmentMaxFileBytes)
			{
				throw new ValidationException($"Attachment '{fileName}' exceeds the {ValidationLimits.IdeaAttachmentMaxFileBytes / (1024 * 1024)} MB limit.");
			}

			totalBytes += upload.Content.LongLength;
		}

		if (totalBytes > ValidationLimits.IdeaAttachmentMaxTotalBytes)
		{
			throw new ValidationException($"{owner} attachments exceed the total limit of {ValidationLimits.IdeaAttachmentMaxTotalBytes / (1024 * 1024)} MB.");
		}
	}

	/// <summary>
	/// Writes validated uploads into <paramref name="directory"/>, renaming clashes. If a write fails,
	/// the files already written are removed before the exception surfaces.
	/// </summary>
	public static async Task<List<StoredFile>> WriteAsync(string workingPath, string directory, IReadOnlyCollection<IdeaAttachmentUpload> uploads, CancellationToken cancellationToken)
	{
		var stored = new List<StoredFile>();
		CheckoutSafety.EnsureStaysInside(directory, workingPath);
		Directory.CreateDirectory(directory);

		try
		{
			var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var upload in uploads)
			{
				var safeFileName = Path.GetFileName(upload.FileName.Trim());
				var storedFileName = BuildUniqueFileName(directory, safeFileName, usedNames);
				var fullPath = Path.Combine(directory, storedFileName);
				await File.WriteAllBytesAsync(fullPath, upload.Content, cancellationToken);

				stored.Add(new StoredFile(
					safeFileName,
					string.IsNullOrWhiteSpace(upload.ContentType) ? null : upload.ContentType.Trim(),
					Path.GetRelativePath(workingPath, fullPath),
					fullPath,
					upload.Content.LongLength));
			}
		}
		catch
		{
			foreach (var file in stored)
			{
				TryDeleteFile(file.FullPath);
			}

			throw;
		}

		return stored;
	}

	/// <summary>The absolute path of a stored attachment, or null when it would resolve outside the working path.</summary>
	public static string? ResolvePath(string? workingPath, string? relativePath)
	{
		if (string.IsNullOrWhiteSpace(workingPath) || string.IsNullOrWhiteSpace(relativePath))
		{
			return null;
		}

		var root = Path.GetFullPath(workingPath.Trim());
		var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
		var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
		return fullPath.StartsWith(rootWithSeparator, StringComparison.Ordinal) ? fullPath : null;
	}

	/// <summary>
	/// The prompt section listing attached files by absolute path, or an empty string when there are none.
	/// </summary>
	public static string BuildPromptSection(IEnumerable<(string FileName, string? ContentType, string FullPath)> files)
	{
		var list = files.ToList();
		if (list.Count == 0)
		{
			return string.Empty;
		}

		var sb = new StringBuilder();
		sb.AppendLine("## Attached Context Files");
		sb.AppendLine("The user attached the following files as additional context. Review them before implementing the change.");
		sb.AppendLine();

		foreach (var (fileName, contentType, fullPath) in list)
		{
			sb.Append("- `");
			sb.Append(fileName);
			sb.Append('`');
			if (!string.IsNullOrWhiteSpace(contentType))
			{
				sb.Append(" (");
				sb.Append(contentType);
				sb.Append(')');
			}
			sb.Append(" - path: `");
			sb.Append(fullPath);
			sb.AppendLine("`");
		}

		return sb.ToString().TrimEnd();
	}

	/// <summary>The folder holding a job's attachments, or one follow-up's when <paramref name="messageId"/> is given.</summary>
	public static string GetJobDirectory(string workingPath, Guid jobId, Guid? messageId = null)
	{
		var jobDirectory = Path.Combine(workingPath, JobAttachmentsFolder, jobId.ToString("N"));
		return messageId is { } id ? Path.Combine(jobDirectory, id.ToString("N")) : jobDirectory;
	}

	/// <summary>
	/// Removes deleted jobs' attachments, screenshots included, from their projects' checkouts, best effort: the
	/// jobs are already gone, so nothing here may fail the delete.
	/// </summary>
	public static async Task DeleteJobFilesAsync(VibeSwarmDbContext dbContext, IReadOnlyCollection<(Guid JobId, Guid ProjectId)> jobs)
	{
		if (jobs.Count == 0)
		{
			return;
		}

		Dictionary<Guid, string> workingPaths;
		try
		{
			var projectIds = jobs.Select(job => job.ProjectId).Distinct().ToList();
			workingPaths = await dbContext.Projects
				.Where(project => projectIds.Contains(project.Id))
				.Select(project => new { project.Id, project.WorkingPath })
				.ToDictionaryAsync(project => project.Id, project => project.WorkingPath);
		}
		catch (Exception)
		{
			return;
		}

		foreach (var (jobId, projectId) in jobs)
		{
			if (workingPaths.TryGetValue(projectId, out var workingPath) && !string.IsNullOrWhiteSpace(workingPath))
			{
				TryDeleteDirectory(GetJobDirectory(workingPath.Trim(), jobId));
			}
		}
	}

	/// <summary>Removes a directory of attachments, ignoring one that is already gone or can't be removed.</summary>
	public static void TryDeleteDirectory(string? directory)
	{
		if (string.IsNullOrWhiteSpace(directory))
		{
			return;
		}

		try
		{
			if (Directory.Exists(directory))
			{
				Directory.Delete(directory, recursive: true);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	private static string BuildUniqueFileName(string directoryPath, string originalFileName, HashSet<string> usedNames)
	{
		var baseName = Path.GetFileNameWithoutExtension(originalFileName);
		var extension = Path.GetExtension(originalFileName);
		var candidate = originalFileName;
		var suffix = 1;

		while (File.Exists(Path.Combine(directoryPath, candidate)) || !usedNames.Add(candidate))
		{
			candidate = $"{baseName}-{suffix++}{extension}";
		}

		return candidate;
	}

	private static void TryDeleteFile(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}
}

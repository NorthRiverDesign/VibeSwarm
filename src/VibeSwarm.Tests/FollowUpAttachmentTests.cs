using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Web.Controllers;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>Files pasted or attached to a follow-up: stored in the checkout, named in the prompt, shown with the message.</summary>
public sealed class FollowUpAttachmentTests : IDisposable
{
	private readonly SqliteConnection _connection;
	private readonly DbContextOptions<VibeSwarmDbContext> _dbOptions;
	private readonly string _workingPath;

	public FollowUpAttachmentTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		_dbOptions = new DbContextOptionsBuilder<VibeSwarmDbContext>()
			.UseSqlite(_connection)
			.Options;

		using var dbContext = new VibeSwarmDbContext(_dbOptions);
		dbContext.Database.EnsureCreated();

		_workingPath = Path.Combine(Path.GetTempPath(), $"vibeswarm-follow-up-{Guid.NewGuid():N}");
		Directory.CreateDirectory(_workingPath);
	}

	public void Dispose()
	{
		_connection.Dispose();
		if (Directory.Exists(_workingPath))
		{
			Directory.Delete(_workingPath, recursive: true);
		}
	}

	[Fact]
	public async Task ContinueJobAsync_StoresAttachmentsInTheCheckout_AndListsThemInThePrompt()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath);
		var memory = new RecordingProjectMemoryService();
		var jobService = new JobService(dbContext, CreateServices(memory));
		var screenshot = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };

		var continued = await jobService.ContinueJobAsync(job.Id, "The button is misaligned, see the screenshot.",
		[
			new IdeaAttachmentUpload { FileName = "screenshot.png", ContentType = "image/png", Content = screenshot },
			new IdeaAttachmentUpload { FileName = "notes.txt", ContentType = "text/plain", Content = "padding: 4px"u8.ToArray() }
		]);

		Assert.True(continued);

		// The checkout ignores .vibeswarm/ before any file lands in it.
		Assert.Equal([_workingPath], memory.ExcludedPaths);
		Assert.False(memory.AttachmentsExistedWhenExcluded);

		var message = await dbContext.JobMessages
			.Include(m => m.Attachments)
			.SingleAsync(m => m.JobId == job.Id);
		Assert.Equal("The button is misaligned, see the screenshot.", message.Content);
		Assert.Equal(["notes.txt", "screenshot.png"], message.Attachments.Select(a => a.FileName).Order());

		var image = message.Attachments.Single(a => a.FileName == "screenshot.png");
		Assert.True(image.IsImage);
		Assert.Equal(screenshot.LongLength, image.SizeBytes);
		var imagePath = Path.Combine(_workingPath, image.RelativePath);
		Assert.Equal(AttachmentFiles.GetJobDirectory(_workingPath, job.Id, message.Id), Path.GetDirectoryName(imagePath));
		Assert.Equal(screenshot, await File.ReadAllBytesAsync(imagePath));

		var savedJob = await dbContext.Jobs.AsNoTracking().SingleAsync(j => j.Id == job.Id);
		Assert.Equal(JobStatus.New, savedJob.Status);
		Assert.Contains("Follow-up instructions:\nThe button is misaligned, see the screenshot.\n\n## Attached Context Files", savedJob.GoalPrompt);
		Assert.Contains($"- `screenshot.png` (image/png) - path: `{imagePath}`", savedJob.GoalPrompt);
	}

	[Fact]
	public async Task GetByIdWithMessagesAsync_ReturnsAFollowUpsAttachmentsWithItsMessage()
	{
		Guid jobId;
		await using (var dbContext = new VibeSwarmDbContext(_dbOptions))
		{
			var job = await SeedCompletedJobAsync(dbContext, _workingPath);
			jobId = job.Id;
			var jobService = new JobService(dbContext, CreateServices(new RecordingProjectMemoryService()));
			Assert.True(await jobService.ContinueJobAsync(job.Id, "See attached.",
				[new IdeaAttachmentUpload { FileName = "shot.png", ContentType = "image/png", Content = [1, 2] }]));
		}

		await using var freshContext = new VibeSwarmDbContext(_dbOptions);
		var loaded = await new JobService(freshContext, new ServiceCollection().BuildServiceProvider()).GetByIdWithMessagesAsync(jobId);

		var message = Assert.Single(loaded!.Messages);
		var attachment = Assert.Single(message.Attachments);
		Assert.Equal("shot.png", attachment.FileName);
		Assert.Equal(2, attachment.SizeBytes);
	}

	[Fact]
	public async Task ContinueJobAsync_WithoutAttachments_WritesNothing()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath);
		var memory = new RecordingProjectMemoryService();
		var jobService = new JobService(dbContext, CreateServices(memory));

		Assert.True(await jobService.ContinueJobAsync(job.Id, "Keep going."));

		Assert.Empty(memory.ExcludedPaths);
		Assert.False(Directory.Exists(Path.Combine(_workingPath, AttachmentFiles.JobAttachmentsFolder)));
		Assert.DoesNotContain("Attached Context Files", (await dbContext.Jobs.AsNoTracking().SingleAsync(j => j.Id == job.Id)).GoalPrompt);
	}

	[Fact]
	public async Task ContinueJobAsync_RefusesTooManyAttachments_AndLeavesTheJobAsItWas()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath);
		var jobService = new JobService(dbContext, CreateServices(new RecordingProjectMemoryService()));
		var uploads = Enumerable.Range(0, ValidationLimits.IdeaAttachmentMaxCount + 1)
			.Select(index => new IdeaAttachmentUpload { FileName = $"shot-{index}.png", ContentType = "image/png", Content = [1] })
			.ToList();

		var error = await Assert.ThrowsAsync<ValidationException>(() => jobService.ContinueJobAsync(job.Id, "Look at these.", uploads));

		Assert.Contains($"at most {ValidationLimits.IdeaAttachmentMaxCount} attachments", error.Message);
		await AssertJobUntouchedAsync(job.Id);
	}

	[Fact]
	public async Task ContinueJobAsync_RefusesAttachmentsWhenTheCheckoutIsMissing()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, Path.Combine(_workingPath, "gone"));
		var jobService = new JobService(dbContext, CreateServices(new RecordingProjectMemoryService()));

		await Assert.ThrowsAsync<ValidationException>(() => jobService.ContinueJobAsync(job.Id, "See attached.",
			[new IdeaAttachmentUpload { FileName = "shot.png", ContentType = "image/png", Content = [1, 2] }]));

		await AssertJobUntouchedAsync(job.Id);
	}

	[Fact]
	public async Task ContinueJobAsync_RefusesAttachmentsWhenTheCheckoutCantIgnoreThem()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath);
		var jobService = new JobService(dbContext, new ServiceCollection().BuildServiceProvider());

		await Assert.ThrowsAsync<ValidationException>(() => jobService.ContinueJobAsync(job.Id, "See attached.",
			[new IdeaAttachmentUpload { FileName = "shot.png", ContentType = "image/png", Content = [1, 2] }]));

		await AssertJobUntouchedAsync(job.Id);
	}

	[Fact]
	public async Task ContinueJobAsync_OnARunningJob_WritesNoFiles()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath, JobStatus.Processing);
		var jobService = new JobService(dbContext, CreateServices(new RecordingProjectMemoryService()));

		Assert.False(await jobService.ContinueJobAsync(job.Id, "See attached.",
			[new IdeaAttachmentUpload { FileName = "shot.png", ContentType = "image/png", Content = [1, 2] }]));

		Assert.False(Directory.Exists(Path.Combine(_workingPath, AttachmentFiles.JobAttachmentsFolder)));
	}

	[Fact]
	public async Task ContinueJobAsync_KeepsTheAttachmentListWhenTheFollowUpFillsThePrompt()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath);
		var jobService = new JobService(dbContext, CreateServices(new RecordingProjectMemoryService()));

		Assert.True(await jobService.ContinueJobAsync(job.Id, new string('x', ValidationLimits.JobGoalPromptMaxLength),
			[new IdeaAttachmentUpload { FileName = "shot.png", ContentType = "image/png", Content = [1, 2] }]));

		var goalPrompt = (await dbContext.Jobs.AsNoTracking().SingleAsync(j => j.Id == job.Id)).GoalPrompt;
		Assert.True(goalPrompt.Length <= ValidationLimits.JobGoalPromptMaxLength, $"Prompt is {goalPrompt.Length} characters.");
		Assert.Contains("x...\n\n## Attached Context Files", goalPrompt);
		Assert.EndsWith("shot.png`", goalPrompt);
	}

	[Fact]
	public async Task DeleteAsync_RemovesTheJobsFollowUpAttachments()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath);
		var jobService = new JobService(dbContext, CreateServices(new RecordingProjectMemoryService()));
		Assert.True(await jobService.ContinueJobAsync(job.Id, "See attached.",
			[new IdeaAttachmentUpload { FileName = "shot.png", ContentType = "image/png", Content = [1, 2] }]));
		var jobDirectory = AttachmentFiles.GetJobDirectory(_workingPath, job.Id);
		Assert.True(Directory.Exists(jobDirectory));

		await jobService.DeleteAsync(job.Id);

		Assert.False(Directory.Exists(jobDirectory));
		Assert.Empty(await dbContext.JobMessageAttachments.ToListAsync());
	}

	[Fact]
	public async Task DownloadAttachment_ServesAStoredFollowUpFile_AndNotAnUnknownOne()
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await SeedCompletedJobAsync(dbContext, _workingPath);
		var jobService = new JobService(dbContext, CreateServices(new RecordingProjectMemoryService()));
		Assert.True(await jobService.ContinueJobAsync(job.Id, "See attached.",
			[new IdeaAttachmentUpload { FileName = "shot.png", ContentType = "image/png", Content = [1, 2] }]));
		var attachment = await dbContext.JobMessageAttachments.SingleAsync();
		var controller = new JobsController(new UnusedJobService());

		var result = Assert.IsType<PhysicalFileResult>(await controller.DownloadAttachment(attachment.Id, dbContext, CancellationToken.None));

		Assert.Equal(Path.Combine(_workingPath, attachment.RelativePath), result.FileName);
		Assert.Equal("image/png", result.ContentType);
		Assert.Equal("shot.png", result.FileDownloadName);
		Assert.IsType<NotFoundResult>(await controller.DownloadAttachment(Guid.NewGuid(), dbContext, CancellationToken.None));
	}

	[Theory]
	[InlineData("../other/secret.txt")]
	[InlineData("/etc/passwd")]
	public void ResolvePath_RefusesPathsOutsideTheCheckout(string relativePath)
	{
		Assert.Null(AttachmentFiles.ResolvePath(_workingPath, relativePath));
	}

	[Fact]
	public void ResolvePath_RefusesASiblingFolderSharingTheCheckoutsName()
	{
		Assert.Null(AttachmentFiles.ResolvePath(_workingPath, $"../{Path.GetFileName(_workingPath)}-evil/shot.png"));
		Assert.Equal(Path.Combine(_workingPath, ".vibeswarm", "shot.png"), AttachmentFiles.ResolvePath(_workingPath, ".vibeswarm/shot.png"));
	}

	private async Task AssertJobUntouchedAsync(Guid jobId)
	{
		await using var dbContext = new VibeSwarmDbContext(_dbOptions);
		var job = await dbContext.Jobs.SingleAsync(j => j.Id == jobId);
		Assert.Equal(JobStatus.Completed, job.Status);
		Assert.Equal("Build the settings page", job.GoalPrompt);
		Assert.Empty(await dbContext.JobMessages.Where(m => m.JobId == jobId).ToListAsync());
		Assert.Empty(await dbContext.JobChangeSets.Where(cs => cs.JobId == jobId).ToListAsync());
		Assert.False(Directory.Exists(Path.Combine(_workingPath, AttachmentFiles.JobAttachmentsFolder)));
	}

	private static async Task<Job> SeedCompletedJobAsync(VibeSwarmDbContext dbContext, string workingPath, JobStatus status = JobStatus.Completed)
	{
		var project = new Project { Id = Guid.NewGuid(), Name = "Attachments Project", WorkingPath = workingPath };
		var provider = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude, IsEnabled = true, IsDefault = true };
		var job = new Job
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ProviderId = provider.Id,
			GoalPrompt = "Build the settings page",
			Status = status,
			CompletedAt = status == JobStatus.Completed ? DateTime.UtcNow : null
		};

		dbContext.Projects.Add(project);
		dbContext.Providers.Add(provider);
		dbContext.Jobs.Add(job);
		await dbContext.SaveChangesAsync();
		return job;
	}

	private static ServiceProvider CreateServices(IProjectMemoryService memory)
		=> new ServiceCollection().AddSingleton(memory).BuildServiceProvider();

	private sealed class UnusedJobService : FakeJobServiceBase;

	private sealed class RecordingProjectMemoryService : IProjectMemoryService
	{
		public List<string> ExcludedPaths { get; } = [];

		public bool AttachmentsExistedWhenExcluded { get; private set; }

		public Task EnsureGitExcludeAsync(string workingPath, CancellationToken cancellationToken = default)
		{
			ExcludedPaths.Add(workingPath);
			AttachmentsExistedWhenExcluded |= Directory.Exists(Path.Combine(workingPath, AttachmentFiles.JobAttachmentsFolder));
			return Task.CompletedTask;
		}

		public Task<string?> PrepareMemoryFileAsync(Project? project, CancellationToken cancellationToken = default)
			=> Task.FromResult<string?>(null);

		public Task SyncMemoryFromFileAsync(Guid projectId, string? memoryFilePath, CancellationToken cancellationToken = default)
			=> Task.CompletedTask;
	}
}

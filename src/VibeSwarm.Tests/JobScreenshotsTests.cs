using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>Images a run's tools returned: kept with the job's messages, unless the setting is off.</summary>
public sealed class JobScreenshotsTests : IDisposable
{
	private readonly SqliteConnection _connection;
	private readonly VibeSwarmDbContext _dbContext;
	private readonly string _workingPath;
	private readonly Guid _jobId = Guid.NewGuid();
	private readonly RecordingProjectMemoryService _memory = new();

	public JobScreenshotsTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		_dbContext = new VibeSwarmDbContext(new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).Options);
		_dbContext.Database.EnsureCreated();
		_workingPath = Path.Combine(Path.GetTempPath(), $"vibeswarm-screenshots-{Guid.NewGuid():N}");
		Directory.CreateDirectory(_workingPath);

		var project = new Project { Id = Guid.NewGuid(), Name = "Screenshots Project", WorkingPath = _workingPath };
		var provider = new Provider { Id = Guid.NewGuid(), Name = "Claude", Type = ProviderType.Claude };
		_dbContext.Projects.Add(project);
		_dbContext.Providers.Add(provider);
		_dbContext.Jobs.Add(new Job { Id = _jobId, ProjectId = project.Id, ProviderId = provider.Id, GoalPrompt = "Build it", Status = JobStatus.Processing });
		_dbContext.SaveChanges();
	}

	public void Dispose()
	{
		_dbContext.Dispose();
		_connection.Dispose();
		Directory.Delete(_workingPath, recursive: true);
	}

	[Fact]
	public async Task AttachAsync_KeepsTheImagesWithTheirMessages_UntilTheJobIsDeleted()
	{
		var first = Result([1, 2, 3]);
		var second = Result([4, 5], [6]);
		var jobService = new JobService(_dbContext, new ServiceCollection().BuildServiceProvider());

		await AttachAsync(first, second);
		await jobService.AddMessagesAsync(_jobId, [first.Message, second.Message]);

		_dbContext.ChangeTracker.Clear();
		var messages = (await jobService.GetByIdWithMessagesAsync(_jobId))!.Messages.ToList();
		Assert.Equal([_workingPath], _memory.ExcludedPaths);
		Assert.Equal([[1, 2, 3]], ReadFiles(messages.Single(message => message.Attachments.Count == 1)));
		Assert.Equal([[4, 5], [6]], ReadFiles(messages.Single(message => message.Attachments.Count == 2)));
		Assert.All(messages.SelectMany(message => message.Attachments), attachment => Assert.True(attachment.IsImage));

		await jobService.DeleteAsync(_jobId);
		Assert.False(Directory.Exists(AttachmentFiles.GetJobDirectory(_workingPath, _jobId)));
	}

	[Fact]
	public async Task AttachAsync_KeepsNothingWhenTheSettingIsOff()
	{
		_dbContext.AppSettings.Add(new AppSettings { Id = Guid.NewGuid(), KeepJobScreenshots = false });
		await _dbContext.SaveChangesAsync();
		var result = Result([1, 2, 3]);

		await AttachAsync(result);

		Assert.Empty(result.Message.Attachments);
		Assert.Empty(Directory.EnumerateFileSystemEntries(_workingPath));
	}

	[Fact]
	public async Task AttachAsync_SkipsAnUnreadableImage()
	{
		// Valid characters, but not a whole number of bytes.
		var result = (Message: new JobMessage { Role = MessageRole.ToolResult }, Images: (IReadOnlyList<ToolResultImage>)[ToolResultImage.Create("image/png", "abcde")!, Image([7])]);

		await AttachAsync(result);

		Assert.Equal([[7]], ReadFiles(result.Message));
	}

	[Fact]
	public async Task AttachAsync_KeepsTheNewestImagesOfARunOverTheLimit()
	{
		var results = Enumerable.Range(0, ValidationLimits.JobScreenshotMaxCount + 2).Select(index => Result([(byte)index])).ToArray();

		await AttachAsync(results);

		Assert.All(results[..2], result => Assert.Empty(result.Message.Attachments));
		Assert.All(results[2..], result => Assert.Single(result.Message.Attachments));
	}

	private Task AttachAsync(params (JobMessage Message, IReadOnlyList<ToolResultImage> Images)[] results)
		=> JobScreenshots.AttachAsync(_dbContext, _memory, _jobId, results, CancellationToken.None);

	private List<byte[]> ReadFiles(JobMessage message)
		=> message.Attachments
			.Select(attachment => File.ReadAllBytes(AttachmentFiles.ResolvePath(_workingPath, attachment.RelativePath)!))
			.OrderBy(content => content[0])
			.ToList();

	private static (JobMessage Message, IReadOnlyList<ToolResultImage> Images) Result(params byte[][] images)
		=> (new JobMessage { Role = MessageRole.ToolResult, ToolName = "Read", CreatedAt = DateTime.UtcNow }, images.Select(Image).ToList());

	private static ToolResultImage Image(byte[] content) => ToolResultImage.Create("image/png", Convert.ToBase64String(content))!;

	private sealed class RecordingProjectMemoryService : IProjectMemoryService
	{
		public List<string> ExcludedPaths { get; } = [];

		public Task EnsureGitExcludeAsync(string workingPath, CancellationToken cancellationToken = default)
		{
			ExcludedPaths.Add(workingPath);
			return Task.CompletedTask;
		}

		public Task<string?> PrepareMemoryFileAsync(Project? project, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

		public Task SyncMemoryFromFileAsync(Guid projectId, string? memoryFilePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
	}
}

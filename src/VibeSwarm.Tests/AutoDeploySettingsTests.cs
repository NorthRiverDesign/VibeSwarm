using System.ComponentModel.DataAnnotations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>Saving a project's auto-deploy settings, and what that does to the state the server keeps beside them.</summary>
public sealed class AutoDeploySettingsTests : IDisposable
{
	private readonly SqliteConnection _connection;
	private readonly VibeSwarmDbContext _dbContext;
	private readonly ProjectService _service;

	public AutoDeploySettingsTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		_dbContext = new VibeSwarmDbContext(new DbContextOptionsBuilder<VibeSwarmDbContext>().UseSqlite(_connection).Options);
		_dbContext.Database.EnsureCreated();
		_service = new ProjectService(_dbContext, new NoCredentials(), new NoVersionControlService());
	}

	[Fact]
	public async Task TurningItOn_CountsOnlyFromThen()
	{
		var project = await _service.CreateAsync(NewProject());
		Assert.False(project.AutoDeployEnabled);
		Assert.Null(project.AutoDeployCheckedAtUtc);

		var before = DateTime.UtcNow;
		var saved = await _service.UpdateAsync(Form(project, form => form.AutoDeployEnabled = true));

		Assert.True(saved.AutoDeployEnabled);
		Assert.InRange(saved.AutoDeployCheckedAtUtc!.Value, before, DateTime.UtcNow);
		Assert.Null(saved.AutoDeployNextRunAtUtc);
	}

	[Fact]
	public async Task ASchedule_RunsInTheTimeZoneFromSettings()
	{
		_dbContext.AppSettings.Add(new AppSettings { Id = Guid.NewGuid(), TimeZoneId = "America/New_York" });
		await _dbContext.SaveChangesAsync();

		var saved = await _service.CreateAsync(NewProject(form =>
			(form.AutoDeployEnabled, form.AutoDeployTrigger, form.AutoDeployHour, form.AutoDeployMinute) = (true, AutoDeployTrigger.Schedule, 18, 45)));

		var next = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(saved.AutoDeployNextRunAtUtc!.Value, DateTimeKind.Utc), DateTimeHelper.ResolveTimeZone("America/New_York"));
		Assert.Equal(new TimeSpan(18, 45, 0), next.TimeOfDay);
		Assert.InRange(saved.AutoDeployNextRunAtUtc.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddHours(25));
	}

	[Fact]
	public async Task SavingSomethingElse_LeavesTheServersStateAlone()
	{
		var project = await _service.CreateAsync(NewProject(form => form.AutoDeployEnabled = true));
		var checkedAt = DateTime.UtcNow.AddDays(-1);
		var retryAt = DateTime.UtcNow.AddMinutes(10);
		var conflictJobId = Guid.NewGuid();
		await _dbContext.Projects.ExecuteUpdateAsync(update => update
			.SetProperty(row => row.AutoDeployCheckedAtUtc, checkedAt)
			.SetProperty(row => row.AutoDeployNextRunAtUtc, retryAt)
			.SetProperty(row => row.DeployError, "Origin is down")
			.SetProperty(row => row.DeployConflictJobId, conflictJobId));
		_dbContext.ChangeTracker.Clear();

		await _service.UpdateAsync(Form(project, form => form.Description = "New words"));

		var saved = await ReadAsync();
		Assert.Equal("New words", saved.Description);
		Assert.Equal((checkedAt, retryAt, "Origin is down", conflictJobId),
			(saved.AutoDeployCheckedAtUtc!.Value, saved.AutoDeployNextRunAtUtc!.Value, saved.DeployError, saved.DeployConflictJobId!.Value));

		// Another release branch makes the old failure moot.
		await _service.UpdateAsync(Form(project, form => form.ReleaseBranch = "production"));
		saved = await ReadAsync();
		Assert.Null(saved.DeployError);
		Assert.Null(saved.DeployConflictJobId);
	}

	[Fact]
	public async Task WithoutAReleaseBranch_ItStaysOff()
	{
		var project = await _service.CreateAsync(NewProject(form => (form.AutoDeployEnabled, form.ReleaseBranch) = (true, " ")));
		Assert.False(project.AutoDeployEnabled);

		project = await _service.UpdateAsync(Form(project, form => (form.AutoDeployEnabled, form.ReleaseBranch) = (true, "main")));
		Assert.True(project.AutoDeployEnabled);

		project = await _service.UpdateAsync(Form(project, form => (form.AutoDeployEnabled, form.ReleaseBranch) = (true, null)));
		Assert.False(project.AutoDeployEnabled);
		Assert.Null(project.AutoDeployCheckedAtUtc);
	}

	[Fact]
	public async Task ACadenceThatIsNotOffered_IsRefused()
	{
		await Assert.ThrowsAsync<ValidationException>(() => _service.CreateAsync(NewProject(form => form.AutoDeployFrequency = JobScheduleFrequency.Minutes)));
	}

	private static Project NewProject(Action<Project>? configure = null)
	{
		var project = new Project { Name = "Web", WorkingPath = "/tmp/web", DevelopmentBranch = "develop", ReleaseBranch = "main" };
		configure?.Invoke(project);
		return project;
	}

	/// <summary>What the project form sends: the settings, and none of the server's state.</summary>
	private static Project Form(Project source, Action<Project> change)
	{
		var form = Client.Models.ProjectModalFormModel.FromProject(source).ToProject();
		change(form);
		return form;
	}

	private Task<Project> ReadAsync() => _dbContext.Projects.AsNoTracking().SingleAsync();

	public void Dispose()
	{
		_dbContext.Dispose();
		_connection.Dispose();
	}

	private sealed class NoVersionControlService : FakeVersionControlServiceBase;

	private sealed class NoCredentials : IProjectEnvironmentCredentialService
	{
		public void PrepareForStorage(Project project, IReadOnlyCollection<ProjectEnvironment>? existingEnvironments = null) { }
		public void PopulateForEditing(Project? project) { }
		public void PopulateForExecution(Project? project) { }
		public Dictionary<string, string>? BuildJobEnvironmentVariables(Project? project) => null;
	}
}

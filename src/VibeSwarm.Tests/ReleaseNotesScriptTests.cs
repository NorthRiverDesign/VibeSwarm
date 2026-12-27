using System.Diagnostics;

namespace VibeSwarm.Tests;

/// <summary>Runs .github/scripts/release-notes.sh in a scratch repository, as release.yml does.</summary>
public sealed class ReleaseNotesScriptTests : IDisposable
{
	private readonly string _repo = Directory.CreateTempSubdirectory("release-notes-").FullName;

	public void Dispose()
	{
		foreach (var file in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories))
		{
			File.SetAttributes(file, FileAttributes.Normal);
		}

		Directory.Delete(_repo, recursive: true);
	}

	[Fact]
	public async Task UsesTheVersionsChangelogSection()
	{
		await File.WriteAllTextAsync(Path.Combine(_repo, "CHANGELOG.md"),
			"# Changelog\n\n## 0.2.0 - 2027-02-01\n\nSecond.\n\n### Fixed\n\n- A bug\n\n## 0.1.0\n\nFirst.\n");

		Assert.Equal("Second.\n\n### Fixed\n\n- A bug\n", await RunAsync("v0.2.0"));
		Assert.Equal("First.\n", await RunAsync("v0.1.0"));
		Assert.Equal("Release v0.1.\n", await RunAsync("v0.1"));
	}

	[Fact]
	public async Task WithoutASection_ListsTheCommitsSinceThePreviousRelease()
	{
		await GitAsync("init", "--quiet");
		await CommitAsync("Before the release");
		await GitAsync("tag", "v0.1.0");
		await CommitAsync("Add a page");
		await CommitAsync("Fix a bug");

		var notes = await RunAsync("v0.1.1", "v0.1.0");

		Assert.StartsWith("- Fix a bug\n- Add a page\n", notes);
		Assert.DoesNotContain("Before the release", notes);
		Assert.Contains("/compare/v0.1.0...v0.1.1", notes);
	}

	private Task CommitAsync(string subject) =>
		GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
			"commit", "--quiet", "--allow-empty", "-m", subject);

	private Task<string> GitAsync(params string[] arguments) => StartAsync("git", arguments);

	private Task<string> RunAsync(params string[] arguments) =>
		StartAsync("bash", [Path.Combine(FindRepositoryRoot(), ".github", "scripts", "release-notes.sh"), .. arguments]);

	private async Task<string> StartAsync(string fileName, string[] arguments)
	{
		var start = new ProcessStartInfo(fileName, arguments)
		{
			WorkingDirectory = _repo,
			RedirectStandardError = true,
			RedirectStandardOutput = true,
			UseShellExecute = false
		};
		using var process = Process.Start(start)!;
		var stderr = process.StandardError.ReadToEndAsync();
		var stdout = await process.StandardOutput.ReadToEndAsync();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		await process.WaitForExitAsync(timeout.Token);
		Assert.True(process.ExitCode == 0, await stderr);
		return stdout;
	}

	private static string FindRepositoryRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VibeSwarm.sln")))
		{
			directory = directory.Parent;
		}

		return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
	}
}

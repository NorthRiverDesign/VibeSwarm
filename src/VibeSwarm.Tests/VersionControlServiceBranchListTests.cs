using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.VersionControl;

namespace VibeSwarm.Tests;

/// <summary>Lists a real checkout's branches: local ones, slashed ones, and ones only on origin.</summary>
public sealed class VersionControlServiceBranchListTests : IDisposable
{
	private readonly GitCommandExecutor _git = new();
	private readonly VersionControlService _versionControl;
	private readonly string _root;
	private readonly string _repo;

	public VersionControlServiceBranchListTests()
	{
		_versionControl = new VersionControlService(_git, NullLogger<VersionControlService>.Instance);
		_root = Path.Combine(Path.GetTempPath(), "vibeswarm-tests", Guid.NewGuid().ToString("N"));
		_repo = Path.Combine(_root, "work");
		Directory.CreateDirectory(_root);
	}

	[Fact]
	public async Task LocalBranchWithASlash_IsLocal_AndKeepsItsWholeName()
	{
		await RunAsync(_root, "init -q --bare -b main origin.git");
		await RunAsync(_root, "clone -q origin.git work");
		await RunAsync(_repo, "config user.email tests@example.com");
		await RunAsync(_repo, "config user.name Tests");
		await RunAsync(_repo, "config commit.gpgsign false");
		await File.WriteAllTextAsync(Path.Combine(_repo, "app.txt"), "one\n");
		await RunAsync(_repo, "add -A");
		await RunAsync(_repo, "commit -qm base");
		await RunAsync(_repo, "push -q -u origin main");
		await RunAsync(_repo, "push -q origin main:release/2.0");
		await RunAsync(_repo, "fetch -q origin");
		await RunAsync(_repo, "remote set-head origin main");
		await RunAsync(_repo, "branch release/1.0");

		var branches = await _versionControl.GetBranchesAsync(_repo, includeRemote: true);

		var local = Assert.Single(branches, branch => branch.Name == "release/1.0");
		Assert.False(local.IsRemote);
		Assert.Equal("release/1.0", local.ShortName);
		var remote = Assert.Single(branches, branch => branch.Name == "origin/release/2.0");
		Assert.True(remote.IsRemote);
		Assert.Equal(("origin", "release/2.0"), (remote.RemoteName, remote.ShortName));
		Assert.True(Assert.Single(branches, branch => branch.Name == "main").IsCurrent);
		// origin/HEAD is only a pointer; git lists it as plain "origin".
		Assert.DoesNotContain(branches, branch => branch.Name == "origin" || branch.Name.EndsWith("HEAD", StringComparison.Ordinal));
	}

	private async Task<string> RunAsync(string workingDirectory, string arguments)
	{
		var result = await _git.ExecuteAsync(arguments, workingDirectory);
		Assert.True(result.Success, $"git {arguments} failed: {result.Error}");
		return result.Output.Trim();
	}

	public void Dispose()
	{
		try
		{
			Directory.Delete(_root, recursive: true);
		}
		catch (IOException)
		{
		}
	}
}

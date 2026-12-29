using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Web.Controllers;

[ApiController]
[Route("api/git")]
[Authorize]
public class GitController : ControllerBase
{
    private static readonly TimeSpan GitHubCliAnswerLifetime = TimeSpan.FromMinutes(5);

    private readonly IVersionControlService _gitService;
    private readonly IMemoryCache _cache;

    public GitController(IVersionControlService gitService, IMemoryCache cache)
    {
        _gitService = gitService;
        _cache = cache;
    }

    [HttpGet("available")]
    public async Task<IActionResult> IsAvailable(CancellationToken ct) => Ok(await _gitService.IsGitAvailableAsync(ct));

    [HttpGet("is-repo")]
    public async Task<IActionResult> IsRepo([FromQuery] string path, CancellationToken ct) => Ok(await _gitService.IsGitRepositoryAsync(path, ct));

    [HttpGet("commit-hash")]
    public async Task<IActionResult> GetCommitHash([FromQuery] string path, CancellationToken ct) => Ok(await _gitService.GetCurrentCommitHashAsync(path, ct));

    [HttpGet("branch")]
    public async Task<IActionResult> GetBranch([FromQuery] string path, CancellationToken ct) => Ok(await _gitService.GetCurrentBranchAsync(path, ct));

    [HttpGet("remote-url")]
    public async Task<IActionResult> GetRemoteUrl([FromQuery] string path, [FromQuery] string remote = "origin", CancellationToken ct = default) => Ok(await _gitService.GetRemoteUrlAsync(path, remote, ct));

    [HttpGet("has-changes")]
    public async Task<IActionResult> HasChanges([FromQuery] string path, CancellationToken ct) => Ok(await _gitService.HasUncommittedChangesAsync(path, ct));

    [HttpGet("working-tree-status")]
    public async Task<IActionResult> GetWorkingTreeStatus([FromQuery] string path, CancellationToken ct) => Ok(await _gitService.GetWorkingTreeStatusAsync(path, ct));

    [HttpGet("changed-files")]
    public async Task<IActionResult> GetChangedFiles([FromQuery] string path, [FromQuery] string? baseCommit = null, CancellationToken ct = default) => Ok(await _gitService.GetChangedFilesAsync(path, baseCommit, ct));

    [HttpGet("diff")]
    public async Task<IActionResult> GetDiff([FromQuery] string path, [FromQuery] string? baseCommit = null, CancellationToken ct = default) => Ok(await _gitService.GetWorkingDirectoryDiffAsync(path, baseCommit, ct));

    [HttpGet("diff-range")]
    public async Task<IActionResult> GetDiffRange([FromQuery] string path, [FromQuery] string from, [FromQuery] string? to = null, CancellationToken ct = default) => Ok(await _gitService.GetCommitRangeDiffAsync(path, from, to, ct));

    [HttpGet("diff-summary")]
    public async Task<IActionResult> GetDiffSummary([FromQuery] string path, [FromQuery] string? baseCommit = null, CancellationToken ct = default) => Ok(await _gitService.GetDiffSummaryAsync(path, baseCommit, ct));

    [HttpGet("branches")]
    public async Task<IActionResult> GetBranches([FromQuery] string path, [FromQuery] bool includeRemote = true, CancellationToken ct = default) => Ok(await _gitService.GetBranchesAsync(path, includeRemote, ct));

    [HttpPost("commit")]
    public async Task<IActionResult> Commit([FromBody] CommitRequest req, CancellationToken ct) => Ok(await _gitService.CommitAllChangesAsync(req.Path, req.Message, ct, req.CommitOptions));

    [HttpPost("push")]
    public async Task<IActionResult> Push([FromBody] PushRequest req, CancellationToken ct) => Ok(await _gitService.PushAsync(req.Path, req.Remote ?? "origin", req.Branch, ct));

    [HttpPost("commit-and-push")]
    public async Task<IActionResult> CommitAndPush([FromBody] CommitAndPushRequest req, CancellationToken ct) => Ok(await _gitService.CommitAndPushAsync(req.Path, req.Message, req.Remote ?? "origin", null, ct));

    [HttpPost("create-pull-request")]
    public async Task<IActionResult> CreatePullRequest([FromBody] CreatePullRequestRequest req, CancellationToken ct)
        => Ok(await _gitService.CreatePullRequestAsync(req.Path, req.SourceBranch, req.TargetBranch, req.Title, req.Body, ct));

    [HttpPost("preview-merge-branch")]
    public async Task<IActionResult> PreviewMergeBranch([FromBody] MergeBranchRequest req, CancellationToken ct)
        => Ok(await _gitService.PreviewMergeBranchAsync(req.Path, req.SourceBranch, req.TargetBranch, req.Remote ?? "origin", ct));

    [HttpPost("merge-branch")]
    public async Task<IActionResult> MergeBranch([FromBody] MergeBranchRequest req, CancellationToken ct)
        => Ok(await _gitService.MergeBranchAsync(req.Path, req.SourceBranch, req.TargetBranch, req.Remote ?? "origin", null, ct, req.PushAfterMerge, req.ConflictResolutions, req.PreferRemoteSource));

    [HttpPost("fetch")]
    public async Task<IActionResult> Fetch([FromBody] FetchRequest req, CancellationToken ct) => Ok(await _gitService.FetchAsync(req.Path, req.Remote ?? "origin", req.Prune, ct));

    [HttpGet("remote-sync-status")]
    public async Task<IActionResult> GetRemoteSyncStatus([FromQuery] string path, [FromQuery] string remote = "origin", CancellationToken ct = default) => Ok(await _gitService.GetRemoteSyncStatusAsync(path, remote, ct));

    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutRequest req, CancellationToken ct) => Ok(await _gitService.HardCheckoutBranchAsync(req.Path, req.Branch, req.Remote ?? "origin", null, ct));

    [HttpPost("switch")]
    public async Task<IActionResult> Switch([FromBody] SwitchBranchRequest req, CancellationToken ct) => Ok(await _gitService.SwitchBranchAsync(req.Path, req.Branch, ct));

    [HttpPost("sync")]
    public async Task<IActionResult> Sync([FromBody] SyncRequest req, CancellationToken ct) => Ok(await _gitService.SyncWithOriginAsync(req.Path, req.Remote ?? "origin", null, ct));

    [HttpPost("clone")]
    public async Task<IActionResult> Clone([FromBody] CloneRequest req, CancellationToken ct) => Ok(await _gitService.CloneRepositoryAsync(req.Url, req.Path, req.Branch, null, ct));

    [HttpPost("create-branch")]
    public async Task<IActionResult> CreateBranch([FromBody] CreateBranchRequest req, CancellationToken ct) => Ok(await _gitService.CreateBranchAsync(req.Path, req.Branch, req.SwitchToBranch, ct));

    [HttpPost("discard")]
    public async Task<IActionResult> Discard([FromBody] DiscardRequest req, CancellationToken ct) => Ok(await _gitService.DiscardAllChangesAsync(req.Path, req.IncludeUntracked, ct));

    [HttpPost("preserve")]
    public async Task<IActionResult> Preserve([FromBody] PreserveRequest req, CancellationToken ct) => Ok(await _gitService.PreserveChangesAsync(req.Path, req.Message, ct));

    [HttpGet("commit-log")]
    public async Task<IActionResult> GetCommitLog([FromQuery] string path, [FromQuery] string from, [FromQuery] string? to = null, CancellationToken ct = default) => Ok(await _gitService.GetCommitLogAsync(path, from, to, ct));

    [HttpPost("init")]
    public async Task<IActionResult> Init([FromBody] InitRequest req, CancellationToken ct) => Ok(await _gitService.InitializeRepositoryAsync(req.Path, ct));

    [HttpGet("gh-available")]
    public async Task<IActionResult> IsGitHubCliAvailable(CancellationToken ct) => Ok(await RememberYesAsync("gh-available", () => _gitService.IsGitHubCliAvailableAsync(ct)));

    [HttpGet("gh-authenticated")]
    public async Task<IActionResult> IsGitHubCliAuthenticated(CancellationToken ct) => Ok(await RememberYesAsync("gh-authenticated", () => _gitService.IsGitHubCliAuthenticatedAsync(ct)));

    /// <summary>
    /// Every project page asks this, and each answer starts the GitHub CLI. Only a yes is kept, so
    /// installing or signing in to it shows at once.
    /// </summary>
    private async Task<bool> RememberYesAsync(string key, Func<Task<bool>> ask)
    {
        if (_cache.TryGetValue(key, out _))
        {
            return true;
        }

        var isYes = await ask();
        if (isYes)
        {
            _cache.Set(key, true, GitHubCliAnswerLifetime);
        }

        return isYes;
    }

    [HttpPost("create-github-repo")]
    public async Task<IActionResult> CreateGitHubRepo([FromBody] CreateGitHubRepoRequest req, CancellationToken ct) => Ok(await _gitService.CreateGitHubRepositoryAsync(req.Path, req.Name, req.Description, req.IsPrivate, null, ct, req.GitignoreTemplate, req.LicenseTemplate, req.InitializeReadme));

    [HttpPost("add-remote")]
    public async Task<IActionResult> AddRemote([FromBody] AddRemoteRequest req, CancellationToken ct) => Ok(await _gitService.AddRemoteAsync(req.Path, req.RemoteName, req.RemoteUrl, ct));

    [HttpGet("remotes")]
    public async Task<IActionResult> GetRemotes([FromQuery] string path, CancellationToken ct) => Ok(await _gitService.GetRemotesAsync(path, ct));

    [HttpPost("gh-clone")]
    public async Task<IActionResult> GhClone([FromBody] GhCloneRequest req, CancellationToken ct) => Ok(await _gitService.CloneWithGitHubCliAsync(req.OwnerRepo, req.Path, null, ct));

    [HttpPost("prune")]
    public async Task<IActionResult> Prune([FromBody] PruneRequest req, CancellationToken ct) => Ok(await _gitService.PruneRemoteBranchesAsync(req.Path, req.Remote ?? "origin", ct));

    [HttpGet("detected-tools")]
    public async Task<IActionResult> GetDetectedTools(CancellationToken ct)
    {
        var gitAvailable = await _gitService.IsGitAvailableAsync(ct);
        var ghAvailable = await _gitService.IsGitHubCliAvailableAsync(ct);
        var ghAuthenticated = ghAvailable && await _gitService.IsGitHubCliAuthenticatedAsync(ct);

        return Ok(new
        {
            GitAvailable = gitAvailable,
            GitHubCliAvailable = ghAvailable,
            GitHubCliAuthenticated = ghAuthenticated
        });
    }

    // Request DTOs
    public record CommitRequest(string Path, string Message, GitCommitOptions? CommitOptions = null);
    public record PushRequest(string Path, string? Remote, string? Branch);
    public record CommitAndPushRequest(string Path, string Message, string? Remote);
    public record CreatePullRequestRequest(string Path, string SourceBranch, string TargetBranch, string Title, string? Body);
    public record MergeBranchRequest(string Path, string SourceBranch, string TargetBranch, string? Remote, bool PushAfterMerge = true, IReadOnlyList<MergeConflictResolution>? ConflictResolutions = null, bool PreferRemoteSource = false);
    public record FetchRequest(string Path, string? Remote, bool Prune = true);
    public record CheckoutRequest(string Path, string Branch, string? Remote);
    public record SyncRequest(string Path, string? Remote);
    public record SwitchBranchRequest(string Path, string Branch);
    public record CloneRequest(string Url, string Path, string? Branch);
    public record CreateBranchRequest(string Path, string Branch, bool SwitchToBranch = true);
    public record DiscardRequest(string Path, bool IncludeUntracked = true);
    public record PreserveRequest(string Path, string Message);
    public record InitRequest(string Path);
    public record CreateGitHubRepoRequest(string Path, string Name, string? Description, bool IsPrivate = false, string? GitignoreTemplate = null, string? LicenseTemplate = null, bool InitializeReadme = false);
    public record AddRemoteRequest(string Path, string RemoteName, string RemoteUrl);
    public record GhCloneRequest(string OwnerRepo, string Path);
    public record PruneRequest(string Path, string? Remote);
}

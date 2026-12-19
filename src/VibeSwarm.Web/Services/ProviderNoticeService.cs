using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Providers.Claude;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Files what the provider CLIs say about themselves (retired features, refused options), once per
/// CLI and notice, so a harness change shows on the Providers page instead of surfacing as failed
/// jobs. Job runs report what their output carried; Claude Code's own record of the notices it has
/// shown on this host is read whenever the notices are listed.
/// </summary>
public sealed class ProviderNoticeService : IProviderNoticeService
{
	private static readonly object ClaudeSyncLock = new();
	private static string? _lastClaudeConfigStamp;

	private readonly VibeSwarmDbContext _db;
	private readonly ILogger<ProviderNoticeService> _logger;
	private readonly Func<string?> _claudeConfigPath;

	public ProviderNoticeService(VibeSwarmDbContext db, ILogger<ProviderNoticeService> logger)
		: this(db, logger, () => ClaudeWorkspaceTrust.ResolveConfigFilePath(null))
	{
	}

	internal ProviderNoticeService(VibeSwarmDbContext db, ILogger<ProviderNoticeService> logger, Func<string?> claudeConfigPath)
	{
		_db = db;
		_logger = logger;
		_claudeConfigPath = claudeConfigPath;
	}

	public async Task<IReadOnlyList<ProviderNotice>> GetActiveAsync(CancellationToken cancellationToken = default)
	{
		await SyncClaudeSeenNotificationsAsync(cancellationToken);

		var notices = await _db.ProviderNotices
			.AsNoTracking()
			.Where(notice => notice.DismissedAt == null)
			.ToListAsync(cancellationToken);
		return notices.OrderByDescending(notice => notice.LastSeenAt).ToList();
	}

	public async Task DismissAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var notice = await _db.ProviderNotices.FirstOrDefaultAsync(n => n.Id == id, cancellationToken);
		if (notice == null || notice.DismissedAt != null)
		{
			return;
		}

		notice.DismissedAt = DateTime.UtcNow;
		await _db.SaveChangesAsync(cancellationToken);
	}

	/// <summary>
	/// Files <paramref name="notices"/> for <paramref name="providerType"/>. A notice already on file
	/// gets its last-seen time, count, CLI version and job updated when <paramref name="countRepeat"/>
	/// is true; a new one is added. Returns how many were new.
	/// </summary>
	public async Task<int> RecordAsync(
		ProviderType providerType,
		IReadOnlyCollection<HarnessNotice> notices,
		string? cliVersion,
		Guid? jobId,
		CancellationToken cancellationToken = default,
		bool countRepeat = true)
	{
		if (notices.Count == 0)
		{
			return 0;
		}

		var version = Clip(cliVersion, ProviderNotice.CliVersionMaxLength);
		var byFingerprint = notices
			.GroupBy(notice => notice.Fingerprint, StringComparer.Ordinal)
			.ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

		for (var attempt = 0; ; attempt++)
		{
			var fingerprints = byFingerprint.Keys.ToList();
			var existing = await _db.ProviderNotices
				.Where(notice => notice.ProviderType == providerType && fingerprints.Contains(notice.Fingerprint))
				.ToListAsync(cancellationToken);
			var now = DateTime.UtcNow;

			if (countRepeat)
			{
				foreach (var notice in existing)
				{
					notice.LastSeenAt = now;
					notice.SeenCount++;
					notice.CliVersion = version ?? notice.CliVersion;
					notice.LastJobId = jobId ?? notice.LastJobId;
				}
			}

			var known = existing.Select(notice => notice.Fingerprint).ToHashSet(StringComparer.Ordinal);
			var added = byFingerprint
				.Where(pair => !known.Contains(pair.Key))
				.Select(pair => new ProviderNotice
				{
					ProviderType = providerType,
					Kind = pair.Value.Kind,
					Message = Clip(pair.Value.Message, ProviderNotice.MessageMaxLength) ?? string.Empty,
					Source = Clip(pair.Value.Source, ProviderNotice.SourceMaxLength),
					Fingerprint = pair.Key,
					CliVersion = version,
					FirstSeenAt = now,
					LastSeenAt = now,
					LastJobId = jobId,
				})
				.ToList();
			_db.ProviderNotices.AddRange(added);

			try
			{
				await _db.SaveChangesAsync(cancellationToken);
				foreach (var notice in added)
				{
					_logger.LogWarning("New {ProviderType} CLI notice ({Source}): {Message}", providerType, notice.Source, notice.Message);
				}

				return added.Count;
			}
			catch (DbUpdateException) when (attempt == 0 && added.Count > 0)
			{
				// Two runs filed the same new notice at once. Drop this run's copies and count it
				// against the row the other one wrote.
				foreach (var entry in _db.ChangeTracker.Entries<ProviderNotice>().ToList())
				{
					entry.State = EntityState.Detached;
				}
			}
		}
	}

	/// <summary>
	/// Files the retirement notices Claude Code has recorded as shown on this host. Reads the file
	/// only when it changed since the last look.
	/// </summary>
	internal async Task SyncClaudeSeenNotificationsAsync(CancellationToken cancellationToken)
	{
		try
		{
			var path = _claudeConfigPath();
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
			{
				return;
			}

			var info = new FileInfo(path);
			var stamp = $"{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
			lock (ClaudeSyncLock)
			{
				if (string.Equals(stamp, _lastClaudeConfigStamp, StringComparison.Ordinal))
				{
					return;
				}
			}

			var notices = ClaudeSeenNotifications.Read(path);
			if (notices.Count > 0)
			{
				await RecordAsync(ProviderType.Claude, notices, cliVersion: null, jobId: null, cancellationToken, countRepeat: false);
			}

			lock (ClaudeSyncLock)
			{
				_lastClaudeConfigStamp = stamp;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogDebug(ex, "Could not read Claude Code's shown notices");
		}
	}

	/// <summary>Forgets the last file read, so the next sync reads it again. For tests.</summary>
	internal static void ResetClaudeSyncState()
	{
		lock (ClaudeSyncLock)
		{
			_lastClaudeConfigStamp = null;
		}
	}

	private static string? Clip(string? value, int maxLength)
		=> value == null || value.Length <= maxLength ? value : value[..maxLength];
}

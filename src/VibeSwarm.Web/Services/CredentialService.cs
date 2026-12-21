using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Web.Services;

/// <summary>Gives a starting run the credentials it may use, decrypted.</summary>
public interface IJobCredentialSource
{
	/// <summary>
	/// The job's enabled credentials with their secrets decrypted: the ones it names, or its
	/// project's when it names none. Records each as used by the job.
	/// </summary>
	Task<List<Credential>> GetForRunAsync(Job job, CancellationToken cancellationToken = default);
}

/// <summary>
/// Saved logins for outside services. Secrets are encrypted with Data Protection, as environment
/// logins are, and only whether one is saved goes back to the browser.
/// </summary>
public sealed class CredentialService : ICredentialService, IJobCredentialSource
{
	/// <summary>The most credentials a job can be given; also bounds <see cref="Job.CredentialIds"/>.</summary>
	public const int MaxPerJob = 50;

	private const string ProtectionPurpose = "VibeSwarm.Credentials.v1";

	private readonly VibeSwarmDbContext _dbContext;
	private readonly IDataProtector _protector;
	private readonly ILogger<CredentialService> _logger;

	public CredentialService(VibeSwarmDbContext dbContext, IDataProtectionProvider dataProtectionProvider, ILogger<CredentialService> logger)
	{
		_dbContext = dbContext;
		_protector = dataProtectionProvider.CreateProtector(ProtectionPurpose);
		_logger = logger;
	}

	public async Task<List<Credential>> GetAllAsync(CancellationToken cancellationToken = default)
	{
		var credentials = await _dbContext.Credentials
			.AsNoTracking()
			.Include(credential => credential.ProjectLinks)
			.OrderBy(credential => credential.Name)
			.ToListAsync(cancellationToken);
		foreach (var credential in credentials)
		{
			PopulateForEditing(credential);
		}

		return credentials;
	}

	public async Task<Credential?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var credential = await _dbContext.Credentials
			.AsNoTracking()
			.Include(item => item.ProjectLinks)
			.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
		if (credential != null)
		{
			PopulateForEditing(credential);
		}

		return credential;
	}

	public async Task<Credential> CreateAsync(Credential credential, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(credential);
		var entity = new Credential
		{
			Id = Guid.NewGuid(),
			CreatedAt = DateTime.UtcNow
		};

		await ApplyAsync(entity, credential, cancellationToken);
		_dbContext.Credentials.Add(entity);
		await _dbContext.SaveChangesAsync(cancellationToken);
		return (await GetByIdAsync(entity.Id, cancellationToken))!;
	}

	public async Task<Credential> UpdateAsync(Credential credential, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(credential);
		var entity = await _dbContext.Credentials
			.Include(item => item.ProjectLinks)
			.FirstOrDefaultAsync(item => item.Id == credential.Id, cancellationToken)
			?? throw new InvalidOperationException("That credential no longer exists.");

		await ApplyAsync(entity, credential, cancellationToken);
		entity.UpdatedAt = DateTime.UtcNow;
		await _dbContext.SaveChangesAsync(cancellationToken);
		return (await GetByIdAsync(entity.Id, cancellationToken))!;
	}

	public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var entity = await _dbContext.Credentials
			.Include(item => item.ProjectLinks)
			.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
		if (entity == null)
		{
			return;
		}

		// Jobs that name it keep the id; a run skips ids that no longer exist.
		_dbContext.Credentials.Remove(entity);
		await _dbContext.SaveChangesAsync(cancellationToken);
	}

	public async Task<List<Credential>> GetForRunAsync(Job job, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(job);
		var ids = job.CredentialIds
			?? await _dbContext.CredentialProjects
				.AsNoTracking()
				.Where(link => link.ProjectId == job.ProjectId)
				.Select(link => link.CredentialId)
				.ToListAsync(cancellationToken);
		ids = ids.Distinct().Take(MaxPerJob).ToList();
		if (ids.Count == 0)
		{
			return [];
		}

		var credentials = await _dbContext.Credentials
			.AsNoTracking()
			.Where(credential => ids.Contains(credential.Id) && credential.IsEnabled)
			.OrderBy(credential => credential.Name)
			.ToListAsync(cancellationToken);

		var usable = new List<Credential>(credentials.Count);
		foreach (var credential in credentials)
		{
			try
			{
				credential.Username = Unprotect(credential.UsernameCiphertext);
				credential.Password = Unprotect(credential.PasswordCiphertext);
				credential.TotpSecret = Unprotect(credential.TotpSecretCiphertext);
				credential.ApiToken = Unprotect(credential.ApiTokenCiphertext);
				usable.Add(credential);
			}
			catch (System.Security.Cryptography.CryptographicException ex)
			{
				// Saved under a key this instance no longer has: the job runs without it rather than failing.
				_logger.LogWarning(ex, "Credential {Credential} could not be decrypted; job {JobId} runs without it", credential.Name, job.Id);
			}
		}

		if (usable.Count > 0)
		{
			var usedIds = usable.Select(credential => credential.Id).ToList();
			var now = DateTime.UtcNow;
			await _dbContext.Credentials
				.Where(credential => usedIds.Contains(credential.Id))
				.ExecuteUpdateAsync(setters => setters
					.SetProperty(credential => credential.LastUsedAt, now)
					.SetProperty(credential => credential.LastUsedJobId, job.Id), cancellationToken);
		}

		return usable;
	}

	/// <summary>Copies what the editor may set onto the stored credential, validating it first.</summary>
	private async Task ApplyAsync(Credential entity, Credential input, CancellationToken cancellationToken)
	{
		var name = input.Name?.Trim() ?? string.Empty;
		var url = string.IsNullOrWhiteSpace(input.Url) ? null : input.Url.Trim();
		var notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
		var username = string.IsNullOrWhiteSpace(input.Username) ? null : input.Username.Trim();
		var totpSecret = string.IsNullOrWhiteSpace(input.TotpSecret) ? null : input.TotpSecret.Trim();
		var password = string.IsNullOrEmpty(input.Password) ? null : input.Password;
		var apiToken = string.IsNullOrWhiteSpace(input.ApiToken) ? null : input.ApiToken.Trim();

		ValidationHelper.ValidateObject(new Credential
		{
			Name = name,
			Url = url,
			Notes = notes,
			Username = username,
			Password = password,
			TotpSecret = totpSecret,
			ApiToken = apiToken
		});

		if (url != null && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
		{
			throw new ValidationException("The address must start with http:// or https://.");
		}

		if (totpSecret != null && !TotpCode.TryParse(totpSecret, out _))
		{
			throw new ValidationException("The 2FA key isn't an authenticator key. Paste the Base32 setup key or the otpauth:// link.");
		}

		await EnsureUniqueNameAsync(name, entity.Id, cancellationToken);

		entity.Name = name;
		entity.Url = url;
		entity.Notes = notes;
		entity.IsEnabled = input.IsEnabled;
		entity.UsernameCiphertext = username == null ? null : _protector.Protect(username);
		entity.PasswordCiphertext = KeepOrReplace(password, input.ClearPassword, entity.PasswordCiphertext);
		entity.TotpSecretCiphertext = KeepOrReplace(totpSecret, input.ClearTotpSecret, entity.TotpSecretCiphertext);
		entity.ApiTokenCiphertext = KeepOrReplace(apiToken, input.ClearApiToken, entity.ApiTokenCiphertext);

		var requestedProjectIds = (input.ProjectIds ?? []).Distinct().ToList();
		var projectIds = requestedProjectIds.Count == 0
			? []
			: await _dbContext.Projects
				.AsNoTracking()
				.Where(project => requestedProjectIds.Contains(project.Id))
				.Select(project => project.Id)
				.ToListAsync(cancellationToken);
		foreach (var link in entity.ProjectLinks.Where(link => !projectIds.Contains(link.ProjectId)).ToList())
		{
			entity.ProjectLinks.Remove(link);
		}

		foreach (var projectId in projectIds.Where(id => entity.ProjectLinks.All(link => link.ProjectId != id)))
		{
			entity.ProjectLinks.Add(new CredentialProject { CredentialId = entity.Id, ProjectId = projectId });
		}
	}

	/// <summary>A newly typed secret replaces the saved one; a blank one keeps it unless asked to clear it.</summary>
	private string? KeepOrReplace(string? value, bool clear, string? savedCiphertext)
	{
		if (value != null)
		{
			return _protector.Protect(value);
		}

		return clear ? null : savedCiphertext;
	}

	/// <summary>
	/// Names must differ as variables too: "Forge" and "forge!" would both be CRED_FORGE and one
	/// would hide the other in a job given both.
	/// </summary>
	private async Task EnsureUniqueNameAsync(string name, Guid id, CancellationToken cancellationToken)
	{
		var prefix = CredentialVariables.GetPrefix(name);
		var others = await _dbContext.Credentials
			.AsNoTracking()
			.Where(credential => credential.Id != id)
			.Select(credential => credential.Name)
			.ToListAsync(cancellationToken);
		var clash = others.FirstOrDefault(other => string.Equals(CredentialVariables.GetPrefix(other), prefix, StringComparison.Ordinal));
		if (clash != null)
		{
			throw new ValidationException(string.Equals(clash, name, StringComparison.OrdinalIgnoreCase)
				? $"A credential named '{clash}' already exists."
				: $"'{name}' and '{clash}' would share the variable prefix {prefix}. Pick a more distinct name.");
		}
	}

	private void PopulateForEditing(Credential credential)
	{
		credential.Username = TryUnprotect(credential.UsernameCiphertext);
		credential.Password = null;
		credential.TotpSecret = null;
		credential.ApiToken = null;
		credential.HasPassword = !string.IsNullOrEmpty(credential.PasswordCiphertext);
		credential.HasTotpSecret = !string.IsNullOrEmpty(credential.TotpSecretCiphertext);
		credential.HasApiToken = !string.IsNullOrEmpty(credential.ApiTokenCiphertext);
		credential.ProjectIds = credential.ProjectLinks.Select(link => link.ProjectId).ToList();
	}

	private string? Unprotect(string? ciphertext)
		=> string.IsNullOrEmpty(ciphertext) ? null : _protector.Unprotect(ciphertext);

	private string? TryUnprotect(string? ciphertext)
	{
		try
		{
			return Unprotect(ciphertext);
		}
		catch (System.Security.Cryptography.CryptographicException ex)
		{
			_logger.LogWarning(ex, "A saved credential username could not be decrypted");
			return null;
		}
	}
}

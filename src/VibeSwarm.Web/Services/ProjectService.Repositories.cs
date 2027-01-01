using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Web.Services;

/// <summary>The repositories a project works on besides its own folder.</summary>
public partial class ProjectService
{
	/// <summary>
	/// Checks the requested repositories and fills in what was left out: a name no other has, the branch
	/// the checkout is on, and the checkout itself, cloned from GitHub when its folder isn't there yet.
	/// <paramref name="current"/> is what is saved now; one that stays where it is isn't checked again,
	/// so a drive that is away doesn't keep the project's other settings from being saved.
	/// </summary>
	private async Task PrepareRepositoriesAsync(Project project, IReadOnlyCollection<ProjectRepository> current, CancellationToken cancellationToken)
	{
		project.AdditionalRepositories ??= [];
		var requested = project.AdditionalRepositories.ToList();
		if (requested.Count > ProjectRepository.MaxPerProject)
		{
			throw new InvalidOperationException($"A project can have {ProjectRepository.MaxPerProject + 1} repositories at most.");
		}

		if (requested.Count == 0)
		{
			return;
		}

		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ProjectRepository.GetFolderName(project.WorkingPath) };
		var folders = new List<string> { CheckoutSafety.RealPath(project.WorkingPath) };
		for (var i = 0; i < requested.Count; i++)
		{
			var repository = requested[i];
			ValidationHelper.ValidateObject(repository);
			repository.Path = NormalizeRepositoryPath(repository.Path);
			repository.GitHubRepository = string.IsNullOrWhiteSpace(repository.GitHubRepository)
				? null
				: NormalizeGitHubRepository(repository.GitHubRepository, allowOwnerOnly: false);

			// Every job resets and cleans its repositories, so one inside another would lose its files.
			var folder = CheckoutSafety.RealPath(repository.Path);
			if (folders.Any(other => CheckoutSafety.IsInside(folder, other) || CheckoutSafety.IsInside(other, folder)))
			{
				throw new InvalidOperationException($"{repository.Path} is the same as, or inside, another of the project's repositories. Each needs a folder of its own.");
			}

			folders.Add(folder);
			repository.Name = FindFreeName(repository, names);
			repository.Branch = Trimmed(repository.Branch);
			repository.BuildCommand = Trimmed(repository.BuildCommand);
			repository.TestCommand = Trimmed(repository.TestCommand);
			repository.SortOrder = i;

			if (current.Any(saved => saved.Id == repository.Id && saved.Path == repository.Path))
			{
				continue;
			}

			await EnsureCheckoutAsync(repository, cancellationToken);
			// Jobs can leave a checkout on a branch of their own, so the usual one is settled now.
			repository.Branch ??= Trimmed(await _versionControlService.GetCurrentBranchAsync(repository.Path, cancellationToken));
		}
	}

	private async Task EnsureCheckoutAsync(ProjectRepository repository, CancellationToken cancellationToken)
	{
		if (Directory.Exists(repository.Path) && Directory.EnumerateFileSystemEntries(repository.Path).Any())
		{
			if (!await _versionControlService.IsGitRepositoryAsync(repository.Path, cancellationToken))
			{
				throw new InvalidOperationException($"{repository.Path} is not a git repository.");
			}

			return;
		}

		if (repository.GitHubRepository == null)
		{
			throw new InvalidOperationException($"{repository.Path} does not exist or is empty. Add its GitHub repository to have it cloned there.");
		}

		await CloneAsync(repository.GitHubRepository, repository.Path, cancellationToken);
	}

	private void SynchronizeRepositories(Project existing, IEnumerable<ProjectRepository> requested)
	{
		var wanted = requested.ToList();
		foreach (var gone in existing.AdditionalRepositories.Where(saved => wanted.All(repository => repository.Id != saved.Id)).ToList())
		{
			_dbContext.ProjectRepositories.Remove(gone);
		}

		foreach (var repository in wanted)
		{
			var saved = existing.AdditionalRepositories.FirstOrDefault(candidate => candidate.Id == repository.Id);
			if (saved == null)
			{
				// Added through the set: EF takes one with a key put on the collection for a saved row.
				saved = new ProjectRepository { Id = Guid.NewGuid(), ProjectId = existing.Id, CreatedAt = DateTime.UtcNow };
				_dbContext.ProjectRepositories.Add(saved);
			}

			saved.Name = repository.Name;
			saved.Path = repository.Path;
			saved.GitHubRepository = repository.GitHubRepository;
			saved.Branch = repository.Branch;
			saved.BuildCommand = repository.BuildCommand;
			saved.TestCommand = repository.TestCommand;
			saved.SortOrder = repository.SortOrder;
		}
	}

	private static string NormalizeRepositoryPath(string path)
	{
		var trimmed = path.Trim();
		if (!Path.IsPathRooted(trimmed))
		{
			throw new InvalidOperationException($"Give the full path of the repository's folder, not \"{trimmed}\".");
		}

		return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
	}

	/// <summary>
	/// The repository's own name, else its folder's, with a number when another has it. It names the
	/// link jobs start beside, so it can't be a hidden folder or lead anywhere.
	/// </summary>
	private static string FindFreeName(ProjectRepository repository, HashSet<string> taken)
	{
		var wanted = string.IsNullOrWhiteSpace(repository.Name) ? ProjectRepository.GetFolderName(repository.Path) : repository.Name.Trim();
		var name = new string(wanted.Where(character => !char.IsControl(character) && character is not ('/' or '\\')).ToArray()).TrimStart('.');
		const int roomForNumber = 4;
		name = name.Length == 0 ? "repository" : name[..Math.Min(name.Length, ValidationLimits.ProjectRepositoryNameMaxLength - roomForNumber)];
		var free = name;
		for (var number = 2; !taken.Add(free); number++)
		{
			free = $"{name}-{number}";
		}

		return free;
	}

	private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

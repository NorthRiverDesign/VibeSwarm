using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Tests;

internal static class ProjectSafetyTestServices
{
	/// <summary>The checks a job on a protected project goes through, without a model to ask about findings.</summary>
	public static IServiceCollection AddProjectSafety(this IServiceCollection services) => services.AddScoped(provider => new ProjectSafetyService(
		provider.GetRequiredService<VibeSwarmDbContext>(), new GitCommandExecutor(), null!, null!, NullLogger<ProjectSafetyService>.Instance));
}

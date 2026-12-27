using VibeSwarm.Web.Services.Updates;

namespace VibeSwarm.Web.Services;

/// <summary>
/// The self-signed certificate behind Settings > Connection > Serve over HTTPS. An install made by
/// install.sh keeps it in its data folder, so updates (a new app folder each) don't replace it.
/// </summary>
public static class HttpsCertificate
{
	public const string FileName = "vibeswarm.pfx";
	public const string Password = "vibeswarm-dev-cert";

	public static string GetPath(IConfiguration configuration, string appBaseDirectory)
	{
		var installRoot = configuration[$"{UpdateOptions.SectionName}:{nameof(UpdateOptions.InstallRoot)}"];
		var dataDirectory = InstallLayout.TryResolve(installRoot, appBaseDirectory, out _)?.DataDirectory;
		return Path.Combine(dataDirectory ?? appBaseDirectory, FileName);
	}
}

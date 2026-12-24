using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Client.Models;

/// <summary>Says when a project next deploys itself, in a few words.</summary>
public static class AutoDeployText
{
	public static string Describe(AutoDeployStatus status)
	{
		if (!status.Enabled)
		{
			return "Auto-deploy is off";
		}

		if (status.WaitingForJobs)
		{
			return "Deploys once its jobs finish";
		}

		if (status.NextRunAtUtc is not DateTime nextRun)
		{
			return status.Trigger == AutoDeployTrigger.Schedule ? "Deploys on a schedule" : "Deploys after the next job";
		}

		var verb = status.Trigger == AutoDeployTrigger.Schedule ? "Deploys" : "Tries again";
		// The server looks every 30 seconds, so a time just reached is about to be acted on.
		return nextRun <= DateTime.UtcNow.AddMinutes(1) ? $"{verb} shortly" : $"{verb} {nextRun.FormatRelativeToNow()}";
	}
}

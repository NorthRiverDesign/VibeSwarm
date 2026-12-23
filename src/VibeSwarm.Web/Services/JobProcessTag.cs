using System.Text;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Marks the processes a job's CLI starts with the job's ID, in an environment variable they all
/// inherit. Parentage alone loses the ones that outlive the command that started them, such as
/// the build servers dotnet leaves running, which can do most of a job's work.
/// </summary>
internal static class JobProcessTag
{
	public const string VariableName = "VIBESWARM_JOB_ID";

	private static readonly byte[] Prefix = Encoding.ASCII.GetBytes(VariableName + "=");

	/// <summary>
	/// The variables with the job's tag added. Only for a CLI connection: the Copilot SDK replaces
	/// the inherited environment with whatever it is given.
	/// </summary>
	public static Dictionary<string, string> AddTo(IReadOnlyDictionary<string, string>? environmentVariables, Guid jobId)
	{
		var tagged = environmentVariables == null
			? new Dictionary<string, string>(StringComparer.Ordinal)
			: new Dictionary<string, string>(environmentVariables, StringComparer.Ordinal);
		tagged[VariableName] = jobId.ToString("D");
		return tagged;
	}

	/// <summary>Reads the tag from a process's environment block, NUL-separated as in /proc/&lt;pid&gt;/environ.</summary>
	public static Guid? Parse(ReadOnlySpan<byte> environment)
	{
		while (!environment.IsEmpty)
		{
			var end = environment.IndexOf((byte)0);
			var entry = end < 0 ? environment : environment[..end];
			if (entry.StartsWith(Prefix))
			{
				return Guid.TryParse(Encoding.ASCII.GetString(entry[Prefix.Length..]), out var jobId) ? jobId : null;
			}

			environment = end < 0 ? [] : environment[(end + 1)..];
		}

		return null;
	}
}

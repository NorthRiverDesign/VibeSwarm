namespace VibeSwarm.Shared.Models;

/// <summary>What the host and the running jobs' CLI processes use right now.</summary>
public class SystemMetrics
{
	/// <summary>False on a host whose usage can't be read (only Linux can).</summary>
	public bool IsSupported { get; set; }

	/// <summary>Busy share of all cores together, 0 to 100.</summary>
	public double? CpuPercent { get; set; }

	public long MemoryUsedBytes { get; set; }
	public long MemoryTotalBytes { get; set; }

	/// <summary>The running jobs with CLI processes to measure; jobs on an SDK connection have none.</summary>
	public List<JobResourceUsage> Jobs { get; set; } = [];

	public ResourceUsage? GetJobUsage(Guid jobId) => Jobs.FirstOrDefault(job => job.JobId == jobId);

	/// <summary>The total across a project's running jobs, or null when none is measured.</summary>
	public ResourceUsage? GetProjectUsage(Guid projectId) => Total(Jobs.Where(job => job.ProjectId == projectId));

	/// <summary>The total across every running job, or null when none is measured.</summary>
	public ResourceUsage? GetTotalUsage() => Total(Jobs);

	private static ResourceUsage? Total(IEnumerable<ResourceUsage> usages)
	{
		ResourceUsage? total = null;
		foreach (var usage in usages)
		{
			total ??= new ResourceUsage();
			total.CpuPercent = Add(total.CpuPercent, usage.CpuPercent);
			total.MemoryBytes += usage.MemoryBytes;
			total.ReceivedBytesPerSecond = Add(total.ReceivedBytesPerSecond, usage.ReceivedBytesPerSecond);
			total.SentBytesPerSecond = Add(total.SentBytesPerSecond, usage.SentBytesPerSecond);
		}

		return total;
	}

	private static double? Add(double? left, double? right) => left is null && right is null ? null : (left ?? 0) + (right ?? 0);
}

public class ResourceUsage
{
	/// <summary>Share of all the host's cores together, so it compares with the host's own figure.</summary>
	public double? CpuPercent { get; set; }

	public long MemoryBytes { get; set; }

	/// <summary>TCP traffic with other machines; null when the host can't tell it apart by process.</summary>
	public double? ReceivedBytesPerSecond { get; set; }

	public double? SentBytesPerSecond { get; set; }
}

public class JobResourceUsage : ResourceUsage
{
	public Guid JobId { get; set; }
	public Guid ProjectId { get; set; }
}

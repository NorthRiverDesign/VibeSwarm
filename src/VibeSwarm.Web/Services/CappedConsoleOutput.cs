using System.Text;

namespace VibeSwarm.Web.Services;

/// <summary>
/// A run's console transcript, kept up to a size cap for storing with the job. Lines that arrive once it
/// is full are dropped behind a single marker, so a chatty run can't grow the stored job without limit.
/// Not thread-safe: the caller holds its own lock.
/// </summary>
internal sealed class CappedConsoleOutput(int maxLength)
{
	internal const string TruncationMarker = "... [output truncated] ...";

	private readonly StringBuilder _buffer = new();
	private bool _truncated;

	public void AppendLine(string line)
	{
		if (_truncated)
		{
			return;
		}

		if (_buffer.Length < maxLength)
		{
			_buffer.AppendLine(line);
			return;
		}

		_buffer.Append('\n').AppendLine(TruncationMarker);
		_truncated = true;
	}

	public override string ToString() => _buffer.ToString();
}

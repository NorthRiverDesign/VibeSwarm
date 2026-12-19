using System.Globalization;
using System.Security.Cryptography;

namespace VibeSwarm.Shared.Services;

/// <summary>An authenticator (TOTP) key: the shared secret and how codes are made from it.</summary>
public sealed record TotpKey(byte[] Secret, int Digits = 6, int PeriodSeconds = 30, string Algorithm = "SHA1");

/// <summary>
/// RFC 6238 time-based one-time codes, the ones authenticator apps show. Reads the setup key an
/// app shows (Base32, spaces and dashes allowed) or the otpauth://totp/ link its QR code holds.
/// </summary>
public static class TotpCode
{
	private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

	/// <summary>
	/// A code with less than this long left is not handed out; the next one is, so whoever
	/// asked has time to type it.
	/// </summary>
	public static readonly TimeSpan MinimumValidity = TimeSpan.FromSeconds(10);

	public static bool TryParse(string? input, out TotpKey key)
	{
		key = null!;
		var text = input?.Trim();
		if (string.IsNullOrEmpty(text))
		{
			return false;
		}

		if (!text.StartsWith("otpauth:", StringComparison.OrdinalIgnoreCase))
		{
			if (!TryDecodeBase32(text, out var secret))
			{
				return false;
			}

			key = new TotpKey(secret);
			return true;
		}

		if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || !string.Equals(uri.Host, "totp", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		var query = ParseQuery(uri.Query);
		if (!query.TryGetValue("secret", out var secretText) || !TryDecodeBase32(secretText, out var uriSecret))
		{
			return false;
		}

		var digits = 6;
		if (query.TryGetValue("digits", out var digitsText)
			&& (!int.TryParse(digitsText, NumberStyles.None, CultureInfo.InvariantCulture, out digits) || digits is < 6 or > 8))
		{
			return false;
		}

		var period = 30;
		if (query.TryGetValue("period", out var periodText)
			&& (!int.TryParse(periodText, NumberStyles.None, CultureInfo.InvariantCulture, out period) || period is < 1 or > 300))
		{
			return false;
		}

		var algorithm = "SHA1";
		if (query.TryGetValue("algorithm", out var algorithmText))
		{
			algorithm = algorithmText.ToUpperInvariant();
			if (algorithm is not ("SHA1" or "SHA256" or "SHA512"))
			{
				return false;
			}
		}

		key = new TotpKey(uriSecret, digits, period, algorithm);
		return true;
	}

	/// <summary>The code for the time step <paramref name="now"/> falls in.</summary>
	public static string Generate(TotpKey key, DateTimeOffset now)
	{
		var counter = now.ToUnixTimeSeconds() / key.PeriodSeconds;
		var message = new byte[8];
		for (var index = 7; index >= 0; index--)
		{
			message[index] = (byte)(counter & 0xFF);
			counter >>= 8;
		}

		var hash = key.Algorithm switch
		{
			"SHA256" => HMACSHA256.HashData(key.Secret, message),
			"SHA512" => HMACSHA512.HashData(key.Secret, message),
			_ => HMACSHA1.HashData(key.Secret, message),
		};

		var offset = hash[^1] & 0x0F;
		var binary = ((hash[offset] & 0x7F) << 24)
			| (hash[offset + 1] << 16)
			| (hash[offset + 2] << 8)
			| hash[offset + 3];
		var modulus = (int)Math.Pow(10, key.Digits);
		return (binary % modulus).ToString(CultureInfo.InvariantCulture).PadLeft(key.Digits, '0');
	}

	/// <summary>How long the code for <paramref name="now"/> stays current.</summary>
	public static TimeSpan GetRemaining(TotpKey key, DateTimeOffset now)
	{
		var periodMilliseconds = key.PeriodSeconds * 1000L;
		var elapsed = now.ToUnixTimeMilliseconds() % periodMilliseconds;
		return TimeSpan.FromMilliseconds(periodMilliseconds - elapsed);
	}

	/// <summary>
	/// How long to wait before handing out a code, so it is not about to expire: zero while the
	/// current one has <see cref="MinimumValidity"/> (or half a short period) left, otherwise
	/// until the next one starts.
	/// </summary>
	public static TimeSpan GetWaitForFreshCode(TotpKey key, DateTimeOffset now)
	{
		var remaining = GetRemaining(key, now);
		var minimum = TimeSpan.FromSeconds(Math.Min(MinimumValidity.TotalSeconds, key.PeriodSeconds / 2.0));
		return remaining < minimum ? remaining : TimeSpan.Zero;
	}

	private static bool TryDecodeBase32(string text, out byte[] bytes)
	{
		bytes = [];
		var bits = 0;
		var buffer = 0;
		var output = new List<byte>(text.Length * 5 / 8);
		foreach (var c in text)
		{
			if (c is ' ' or '-' or '=')
			{
				continue;
			}

			var value = Base32Alphabet.IndexOf(char.ToUpperInvariant(c));
			if (value < 0)
			{
				return false;
			}

			buffer = (buffer << 5) | value;
			bits += 5;
			if (bits >= 8)
			{
				bits -= 8;
				output.Add((byte)((buffer >> bits) & 0xFF));
			}
		}

		// Shorter than 80 bits is no real authenticator key, and far more likely a typo.
		if (output.Count < 10)
		{
			return false;
		}

		bytes = output.ToArray();
		return true;
	}

	private static Dictionary<string, string> ParseQuery(string query)
	{
		var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var separator = pair.IndexOf('=');
			var name = Uri.UnescapeDataString(separator < 0 ? pair : pair[..separator]);
			var value = separator < 0 ? string.Empty : Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
			values.TryAdd(name, value);
		}

		return values;
	}
}

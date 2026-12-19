using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace KeeMan.Core
{
	internal static class VersionUtil
	{
		private static readonly Regex g_rxPlaceholder = new Regex(@"\{(major|minor|patch|revision)\}",
			RegexOptions.IgnoreCase);

		/// <summary>
		/// Replaces {major}, {minor}, {patch} and {revision} by the raw
		/// textual components of <paramref name="version"/>. The components
		/// are not parsed as numbers, so "2.09" yields minor = "09".
		/// </summary>
		public static string FillTemplate(string url, string version)
		{
			if (!HasTemplate(url)) return url;
			if (string.IsNullOrEmpty(version)) return null; // cannot build a URL

			string[] parts = version.Trim().TrimStart('v', 'V').Split('.');
			return g_rxPlaceholder.Replace(url, delegate(Match m)
			{
				int idx;
				switch (m.Groups[1].Value.ToLowerInvariant())
				{
					case "major": idx = 0; break;
					case "minor": idx = 1; break;
					case "patch": idx = 2; break;
					default: idx = 3; break;
				}
				return ((idx < parts.Length) ? parts[idx] : "0");
			});
		}

		public static bool HasTemplate(string url)
		{
			return (!string.IsNullOrEmpty(url) && g_rxPlaceholder.IsMatch(url));
		}

		/// <summary>
		/// Numeric components of the version number, e.g. "v1.2.5-beta2" -> [1, 2, 5].
		/// Reading stops at the first character after the number that is not a
		/// '.', so a suffix like "-beta2" or "rc1" adds no components.
		/// </summary>
		public static List<long> Parts(string v)
		{
			return Parse(v).Parts;
		}

		/// <summary>A version split into its number and an optional pre-release suffix.</summary>
		private sealed class Parsed
		{
			public readonly List<long> Parts = new List<long>();
			/// <summary>Raw textual components of the number (for leading zeros).</summary>
			public readonly List<string> Raw = new List<string>();
			/// <summary>Rank of a pre-release suffix (alpha &lt; beta &lt; rc), 0 for a release.</summary>
			public int PreRank = 0;
			/// <summary>Number after the pre-release label, e.g. 2 for "beta2".</summary>
			public long PreNumber = 0;

			public bool IsPreRelease { get { return (this.PreRank != 0); } }
		}

		private static readonly Regex g_rxVersion = new Regex(@"(\d+)((?:\.\d+)*)(.*)$", RegexOptions.Singleline);
		private static readonly Regex g_rxPre = new Regex(@"^[\s\-_.+]*(alpha|beta|preview|pre|rc|a|b|dev)(?![a-z])[\s\-_.]*(\d*)",
			RegexOptions.IgnoreCase);

		private static Parsed Parse(string v)
		{
			Parsed p = new Parsed();
			if (string.IsNullOrEmpty(v)) return p;
			Match m = g_rxVersion.Match(v);
			if (!m.Success) return p;

			List<string> lRaw = new List<string>(m.Groups[2].Value.Split(new char[] { '.' }, StringSplitOptions.RemoveEmptyEntries));
			lRaw.Insert(0, m.Groups[1].Value);
			foreach (string c in lRaw)
			{
				long n;
				if ((p.Parts.Count >= 6) || !long.TryParse(c, out n)) break;
				p.Parts.Add(n);
				p.Raw.Add(c);
			}

			Match mPre = g_rxPre.Match(m.Groups[3].Value);
			if (mPre.Success)
			{
				switch (mPre.Groups[1].Value.ToLowerInvariant())
				{
					case "dev": p.PreRank = -4; break;
					case "alpha": case "a": p.PreRank = -3; break;
					case "beta": case "b": case "pre": case "preview": p.PreRank = -2; break;
					default: p.PreRank = -1; break; // rc
				}
				long n;
				if (long.TryParse(mPre.Groups[2].Value, out n)) p.PreNumber = n;
			}
			return p;
		}

		/// <summary>
		/// Alternative readings of a version number. Assembly versions
		/// cannot have leading zeros, so a catalog version "2.09" may be
		/// shipped as 2.9 or as 2.0.9.
		/// </summary>
		private static List<List<long>> Readings(Parsed p)
		{
			List<List<long>> r = new List<List<long>>();
			r.Add(p.Parts);
			bool bAlt = false;
			List<long> alt = new List<long>();
			for (int i = 0; i < p.Raw.Count; ++i)
			{
				string c = p.Raw[i];
				if ((c.Length >= 2) && (c[0] == '0')) { alt.Add(0); bAlt = true; }
				alt.Add(p.Parts[i]);
			}
			if (bAlt) r.Add(alt);
			return r;
		}

		/// <summary>
		/// Compares two versions, ignoring trailing zero components. With the
		/// same number a pre-release ("1.2-beta") is older than the release.
		/// </summary>
		public static int Compare(string a, string b)
		{
			return Compare(Parse(a), Parse(b));
		}

		private static int Compare(Parsed a, Parsed b)
		{
			int c = Compare(a.Parts, b.Parts);
			if (c == 0) c = a.PreRank.CompareTo(b.PreRank);
			return ((c != 0) ? c : a.PreNumber.CompareTo(b.PreNumber));
		}

		private static int Compare(List<long> a, List<long> b)
		{
			int n = Math.Max(a.Count, b.Count);
			for (int i = 0; i < n; ++i)
			{
				long x = ((i < a.Count) ? a[i] : 0);
				long y = ((i < b.Count) ? b[i] : 0);
				if (x < y) return -1;
				if (x > y) return 1;
			}
			return 0;
		}

		/// <summary>
		/// True if both name the same version, also in another notation:
		/// "1.2" = "1.2.0", and a leading zero ("2.09") matches either reading
		/// (2.9 or 2.0.9). "2.9" and "2.0.9" themselves stay different. A version without
		/// suffix matches a pre-release of the same number, because assembly
		/// versions (what KeePass reports) cannot carry a suffix. Unknown
		/// versions are never equivalent.
		/// </summary>
		public static bool Equivalent(string a, string b)
		{
			Parsed pa = Parse(a), pb = Parse(b);
			if ((pa.Parts.Count == 0) || (pb.Parts.Count == 0)) return false;
			if (pa.IsPreRelease && pb.IsPreRelease &&
				((pa.PreRank != pb.PreRank) || (pa.PreNumber != pb.PreNumber))) return false;
			foreach (List<long> ra in Readings(pa))
			{
				foreach (List<long> rb in Readings(pb))
				{
					if (Compare(ra, rb) == 0) return true;
				}
			}
			return false;
		}

		/// <summary>
		/// True if <paramref name="available"/> is newer than
		/// <paramref name="installed"/>. Unknown versions never count as
		/// an update, nor does the same version in another notation.
		/// </summary>
		public static bool IsUpdate(string installed, string available)
		{
			Parsed pi = Parse(installed), pa = Parse(available);
			if ((pi.Parts.Count == 0) || (pa.Parts.Count == 0)) return false;
			if (Equivalent(installed, available)) return false;
			return (Compare(pi, pa) < 0);
		}

		/// <summary>Picks the higher of two versions (either may be null).</summary>
		public static string Max(string a, string b)
		{
			if (string.IsNullOrEmpty(a)) return b;
			if (string.IsNullOrEmpty(b)) return a;
			return ((Compare(a, b) >= 0) ? a : b);
		}
	}
}

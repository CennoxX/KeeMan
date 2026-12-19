using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

using KeeMan.Integration;

namespace KeeMan.Infrastructure
{
	/// <summary>
	/// Verifies downloads against SHA-256 hashes:
	///  - keepass.info/integrity_etc.html (plugins hosted on keepass.info),
	///  - GitHub release asset digests (GitHub API),
	///  - the plugin catalog's "sha256" field (optional).
	/// </summary>
	internal static class Integrity
	{
		public const string KeePassInfoUrl = "https://keepass.info/integrity_etc.html";

		private static readonly object g_oSync = new object();
		private static Dictionary<string, string> g_dKpi = null;

		public static string Sha256Hex(byte[] pb)
		{
			return ToHex(Sha256Bytes(pb));
		}

		public static byte[] Sha256Bytes(byte[] pb)
		{
			using (SHA256 h = SHA256.Create())
			{
				return h.ComputeHash(pb);
			}
		}

		private static string ToHex(byte[] pb)
		{
			return BitConverter.ToString(pb).Replace("-", string.Empty);
		}

		private static string NormHex(string s)
		{
			if (s == null) return null;
			return new string(s.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());
		}

		private static readonly Regex g_rxKpi = new Regex(
			@"<b>([^<]+?)</b>\s*:|SHA-256:\s*</td>\s*<td>\s*<code>([0-9A-Fa-f ]+)</code>",
			RegexOptions.IgnoreCase);

		/// <summary>Parses integrity_etc.html into file name (lower case) -> SHA-256.</summary>
		public static Dictionary<string, string> ParseKeePassInfo(string html)
		{
			Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (string.IsNullOrEmpty(html)) return d;
			string strFile = null;
			foreach (Match m in g_rxKpi.Matches(html))
			{
				if (m.Groups[1].Success)
					strFile = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
				else if (m.Groups[2].Success && (strFile != null))
				{
					if (!d.ContainsKey(strFile)) d[strFile] = NormHex(m.Groups[2].Value);
					strFile = null;
				}
			}
			return d;
		}

		/// <summary>The hashes on keepass.info (or its cached copy); strError is
		/// set if neither could be read (then the list is empty).</summary>
		private static Dictionary<string, string> GetKeePassInfoHashes(out string strError)
		{
			strError = null;
			lock (g_oSync)
			{
				if (g_dKpi != null) return g_dKpi;
			}

			string cache = Path.Combine(Settings.DataDirectory, "integrity_etc.html");
			string html;
			try
			{
				html = Net.DownloadString(KeePassInfoUrl);
				Settings.TryWriteCache(cache, html);
			}
			catch (Exception ex)
			{
				html = Settings.TryReadCache(cache);
				if (html == null) strError = ex.Message;
			}

			Dictionary<string, string> d = ParseKeePassInfo(html);
			lock (g_oSync)
			{
				if (html != null) g_dKpi = d;
			}
			return d;
		}

		private static readonly Regex g_rxGitHub = new Regex(
			@"^https://github\.com/([^/]+)/([^/]+)/releases/(?:latest/download|download/([^/]+))/([^/?#]+)",
			RegexOptions.IgnoreCase);

		/// <summary>Looks up the SHA-256 digest GitHub stores for a release asset.</summary>
		private static string GetGitHubDigest(string url)
		{
			Match m = g_rxGitHub.Match(url ?? string.Empty);
			if (!m.Success) return null;

			string owner = m.Groups[1].Value, repo = m.Groups[2].Value;
			string tag = (m.Groups[3].Success ? m.Groups[3].Value : null);
			string asset = Uri.UnescapeDataString(m.Groups[4].Value);

			string api = "https://api.github.com/repos/" + owner + "/" + repo + "/releases/" +
				((tag != null) ? ("tags/" + tag) : "latest");
			string json = Net.DecodeText(Net.DownloadSecure(api, "application/vnd.github+json").Data);

			Dictionary<string, object> rel = Json.Parse(json) as Dictionary<string, object>;
			if (rel == null) return null;
			object oAssets;
			if (!rel.TryGetValue("assets", out oAssets)) return null;
			List<object> assets = oAssets as List<object>;
			if (assets == null) return null;
			foreach (object o in assets)
			{
				Dictionary<string, object> a = o as Dictionary<string, object>;
				if (a == null) continue;
				if (!string.Equals(Json.GetString(a, "name"), asset, StringComparison.OrdinalIgnoreCase))
					continue;
				string dg = Json.GetString(a, "digest"); // "sha256:<hex>"
				if (string.IsNullOrEmpty(dg) || !dg.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
				return NormHex(dg.Substring(7));
			}
			return null;
		}

		/// <summary>
		/// Determines the integrity state of a download by comparing it with
		/// every available hash source (keepass.info, GitHub and, if given,
		/// the catalog). Any mismatch wins over matches. Never throws; lookup
		/// failures yield <see cref="HashState.NotAvailable"/>.
		/// </summary>
		/// <param name="bCatalogOutdated">True if the plugin's version file
		/// announces a newer version than the catalog: then the catalog hash
		/// (which belongs to the catalog's version) is only used if it
		/// matches. Otherwise it is binding: no other source can override it.</param>
		public static HashResult Check(string requestUrl, DownloadResult dl, string catalogSha256,
			bool bCatalogOutdated)
		{
			HashResult r = new HashResult();
			r.Actual = Sha256Hex(dl.Data);

			// (source, expected hash)
			List<KeyValuePair<string, string>> l = new List<KeyValuePair<string, string>>();

			// Sources that could not be asked: a hash may exist there, so
			// "no hash" is not known (only matters if nothing else checks)
			List<string> lFailed = new List<string>();

			string fn = dl.FileName;
			if (string.IsNullOrEmpty(fn) && (dl.FinalUri != null))
				fn = Net.GetFileName(null, dl.FinalUri);
			if (!string.IsNullOrEmpty(fn))
			{
				try
				{
					string h, strErr;
					if (GetKeePassInfoHashes(out strErr).TryGetValue(fn, out h))
						l.Add(new KeyValuePair<string, string>("keepass.info", h));
					else if (strErr != null) lFailed.Add("keepass.info: " + strErr);
				}
				catch (Exception ex) { lFailed.Add("keepass.info: " + ex.Message); }
			}

			// GitHub: only asked for GitHub release addresses; an answer
			// without digest is an answer, a failed request is not
			string hGh = null, strGhErr = null;
			foreach (string u in new string[] { requestUrl, ((dl.FinalUri != null) ? dl.FinalUri.AbsoluteUri : null) })
			{
				if ((hGh != null) || !g_rxGitHub.IsMatch(u ?? string.Empty)) continue;
				try { hGh = GetGitHubDigest(u); strGhErr = null; }
				catch (Exception ex) { strGhErr = ex.Message; }
			}
			if (!string.IsNullOrEmpty(hGh)) l.Add(new KeyValuePair<string, string>("GitHub", hGh));
			else if (strGhErr != null) lFailed.Add("GitHub: " + strGhErr);

			List<string> lOk = new List<string>();

			// The catalog hash is binding: a matching GitHub digest only shows
			// that the file arrived as stored, not who stored it (e.g. a
			// replaced release asset). Only if the version file announces a
			// newer version than the catalog's does a different catalog hash
			// not count (it belongs to the older version).
			string strCatalogSource = Str.HashSourceIndex;
			string hc = NormHex(catalogSha256);
			bool bCatalogSkipped = false;
			if (!string.IsNullOrEmpty(hc) && (hc.Length == 64))
			{
				if (!bCatalogOutdated || string.Equals(hc, r.Actual, StringComparison.OrdinalIgnoreCase))
					l.Add(new KeyValuePair<string, string>(strCatalogSource, hc));
				else bCatalogSkipped = true;
			}

			foreach (KeyValuePair<string, string> kvp in l)
			{
				if (string.Equals(kvp.Value, r.Actual, StringComparison.OrdinalIgnoreCase))
				{
					lOk.Add(kvp.Key);
					continue;
				}
				r.State = HashState.Mismatch;
				r.Expected = kvp.Value;
				r.Source = kvp.Key;
				r.FromCatalog = (kvp.Key == strCatalogSource);
				return r;
			}

			if (lOk.Count == 0)
			{
				r.State = HashState.NotAvailable;
				if (bCatalogSkipped) r.UncheckedCatalogSource = strCatalogSource;
				if (lFailed.Count > 0) r.LookupFailed = string.Join("; ", lFailed.ToArray());
				return r;
			}
			r.State = HashState.Verified;
			r.Expected = r.Actual;
			r.Source = string.Join(", ", lOk.ToArray());
			return r;
		}
	}
}

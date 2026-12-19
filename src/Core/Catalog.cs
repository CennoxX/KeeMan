using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using KeeMan.Infrastructure;
using KeeMan.Integration;

namespace KeeMan.Core
{
	internal static class Catalog
	{
		public const string DefaultUrl =
			"https://raw.githubusercontent.com/CennoxX/KeePass-Plugin-Index/refs/heads/main/plugins.json";

		private static readonly object g_oSync = new object();
		private static List<CatalogPlugin> g_lPlugins = null;
		private static bool g_bFromCache = false;

		/// <summary>Last catalog that passed <see cref="Attestation.VerifyCatalog"/>.</summary>
		public static string CacheFile
		{
			get { return Path.Combine(Settings.DataDirectory, "plugins.json"); }
		}

		/// <summary>Plugins loaded so far (may be null).</summary>
		public static List<CatalogPlugin> Current
		{
			get { lock (g_oSync) { return g_lPlugins; } }
		}

		public static bool IsFromCache
		{
			get { lock (g_oSync) { return g_bFromCache; } }
		}

		/// <summary>Plugins loaded so far, else the cached catalog (no download); null if neither.</summary>
		public static List<CatalogPlugin> CurrentOrCached()
		{
			List<CatalogPlugin> l = Current;
			if (l != null) return l;
			try { return Load(false); }
			catch (Exception) { return null; }
		}

		/// <summary>
		/// Loads the catalog (online, cached for offline use). Throws if it is
		/// not available; null if offline was requested and there is no cache.
		/// A downloaded catalog is only used if its attestation shows that the
		/// index' workflow built it; otherwise this throws, also with a cache.
		/// If GitHub cannot be asked, the cache is used as when offline.
		/// </summary>
		public static List<CatalogPlugin> Load(bool bOnline)
		{
			Exception exError = null;
			if (bOnline)
			{
				try
				{
					byte[] pb = Net.DownloadSecure(DefaultUrl, null).Data;
					string json = Net.DecodeText(pb);
					List<CatalogPlugin> l = Parse(json);
					Attestation.VerifyCatalog(pb);
					Settings.TryWriteCache(CacheFile, json);
					Set(l, false);
					return l;
				}
				catch (AttestationException ex)
				{
					throw new AttestationException(string.Format(Str.CatalogNotAttestedFmt, ex.Message));
				}
				catch (Exception ex) { exError = ex; }
			}

			try
			{
				if (File.Exists(CacheFile))
				{
					List<CatalogPlugin> l = Parse(File.ReadAllText(CacheFile, Encoding.UTF8));
					Set(l, true);
					return l;
				}
			}
			catch (Exception ex)
			{
				if (exError == null) exError = ex;
			}
			if (exError != null) throw exError;
			return null; // offline requested and no cache
		}

		/// <summary>
		/// The plugin's entry on keepass.info/plugins.html. The index takes its
		/// ids from the page's anchors; forks ("id_fork", "id_fork_name") point
		/// to the original's entry.
		/// </summary>
		internal static string PluginPageUrl(string strId)
		{
			string s = strId ?? string.Empty;
			int i = s.IndexOf("_fork", StringComparison.Ordinal);
			if (i > 0) s = s.Substring(0, i);
			return "https://keepass.info/plugins.html#" + Uri.EscapeDataString(s);
		}

		/// <summary>Entries with line breaks (e.g. several authors in one
		/// string, "A,\nB") become separate entries without trailing commas.</summary>
		internal static List<string> SplitLines(List<string> l)
		{
			List<string> r = new List<string>();
			if (l == null) return r;
			foreach (string s in l)
			{
				if (s == null) continue;
				foreach (string t in s.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
				{
					string u = t.Trim().TrimEnd(',', ';').Trim();
					if (u.Length > 0) r.Add(u);
				}
			}
			return r;
		}

		private static void Set(List<CatalogPlugin> l, bool bFromCache)
		{
			lock (g_oSync)
			{
				g_lPlugins = l;
				g_bFromCache = bFromCache;
			}
		}

		/// <summary>Parses the catalog: an array of entries (plugins.json of the plugin index).</summary>
		public static List<CatalogPlugin> Parse(string json)
		{
			List<object> arr = (Json.Parse(json) as List<object>);
			if (arr == null) throw new FormatException("Catalog: array of plugins expected.");

			List<CatalogPlugin> l = new List<CatalogPlugin>();
			foreach (object o in arr)
			{
				Dictionary<string, object> d = o as Dictionary<string, object>;
				if (d == null) continue;
				l.Add(CatalogPlugin.FromJson(d));
			}
			return l;
		}

		public static CatalogPlugin FindById(List<CatalogPlugin> l, string id)
		{
			if ((l == null) || string.IsNullOrEmpty(id)) return null;
			foreach (CatalogPlugin p in l)
			{
				if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
			}
			return null;
		}

		// ---- Live version files (KeePass update-info format) ----

		/// <summary>
		/// Reads a KeePass version information file:
		/// <code>
		/// :
		/// PluginName:1.2.3
		/// :
		/// </code>
		/// Returns the version for <paramref name="names"/> (first match),
		/// or the only entry if the file contains just one.
		/// </summary>
		public static string ParseVersionFile(string text, IEnumerable<string> names)
		{
			VersionFile vf = VersionFile.Parse(text);
			if (vf == null) return null;
			Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			string first = null;
			foreach (KeyValuePair<string, string> e in vf.Entries)
			{
				if (VersionUtil.Parts(e.Value).Count == 0) continue;
				if (!d.ContainsKey(e.Key)) d[e.Key] = e.Value;
				if (first == null) first = e.Value;
			}

			if (names != null)
			{
				foreach (string n in names)
				{
					if (string.IsNullOrEmpty(n)) continue;
					string v;
					if (d.TryGetValue(n, out v)) return v;
					foreach (KeyValuePair<string, string> kvp in d)
					{
						if (Matcher.Normalize(kvp.Key) == Matcher.Normalize(n)) return kvp.Value;
					}
				}
			}
			return ((d.Count == 1) ? first : null);
		}

		// Live versions of plugins that are not in the catalog. InstalledPlugin
		// objects are re-created on every scan, so the result is kept here.
		private static readonly Dictionary<string, string> g_dLive =
			new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		private static string LiveKey(InstalledPlugin ip)
		{
			return (ip.UpdateUrl ?? string.Empty) + "|" + (ip.Name ?? string.Empty);
		}

		/// <summary>Live version found earlier in this session for a plugin not in the catalog.</summary>
		internal static string GetCachedLiveVersion(InstalledPlugin ip)
		{
			string v;
			lock (g_dLive) { return (g_dLive.TryGetValue(LiveKey(ip), out v) ? v : null); }
		}

		/// <summary>Version file as text; KeePass also accepts gzip-compressed files.</summary>
		private static string DownloadVersionFile(string url)
		{
			return VersionFileText(url, Net.Download(url, null).Data);
		}

		/// <summary>
		/// Decodes a downloaded version file (gzip allowed). If its plugin has
		/// registered a signing key with KeePass, the file is only accepted with
		/// a valid signature, exactly like KeePass' update check; otherwise null.
		/// </summary>
		private static string VersionFileText(string url, byte[] pb)
		{
			string text = Net.DecodeText(Net.UnpackGzip(pb, "Version file is too large unpacked."));
			string key = GetFileSigKey(url);
			if ((key != null) && !VerifyVersionFile(text, key)) return null;
			return text;
		}

		/// <summary>
		/// Public key a plugin registered for its version file via
		/// UpdateCheckEx.SetFileSigKey. KeePass keeps these in a private
		/// table (key: lowercased URL), so it is read via reflection.
		/// </summary>
		internal static string GetFileSigKey(string url)
		{
			if (string.IsNullOrEmpty(url)) return null;
			try
			{
				Dictionary<string, string> d = KpReflection.GetFileSigKeys();
				if (d == null) return null;
				string key;
				lock (d) { return (d.TryGetValue(url.ToLowerInvariant(), out key) ? key : null); }
			}
			catch (Exception) { return null; }
		}

		/// <summary>
		/// Checks a version file's signature like KeePass does: the header is
		/// "&lt;sep&gt;&lt;Base64 signature&gt;"; signed are the trimmed non-empty
		/// lines up to the footer, each followed by "\n" (UTF-8, RSA, SHA-512).
		/// </summary>
		internal static bool VerifyVersionFile(string text, string keyXml)
		{
			if (string.IsNullOrEmpty(keyXml)) return false;
			VersionFile vf = VersionFile.Parse(text);
			if ((vf == null) || !vf.HasFooter || string.IsNullOrEmpty(vf.Signature)) return false;
			try
			{
				using (System.Security.Cryptography.RSACryptoServiceProvider rsa =
					new System.Security.Cryptography.RSACryptoServiceProvider())
				using (System.Security.Cryptography.SHA512Managed sha =
					new System.Security.Cryptography.SHA512Managed())
				{
					rsa.PersistKeyInCsp = false;
					rsa.FromXmlString(keyXml);
					return rsa.VerifyData(Encoding.UTF8.GetBytes(vf.SignedData), sha,
						Convert.FromBase64String(vf.Signature));
				}
			}
			catch (Exception) { return false; }
		}

		/// <summary>The plugin's own update URL, else the catalog entry's (either may be null).</summary>
		private static string UpdateUrlOf(CatalogPlugin cp, InstalledPlugin ip)
		{
			if ((ip != null) && !string.IsNullOrEmpty(ip.UpdateUrl)) return ip.UpdateUrl;
			return ((cp != null) ? cp.UpdateUrl : null);
		}

		/// <summary>
		/// Version announced by the plugin's version file, read now and only
		/// over https (no unencrypted redirect): it decides whether the catalog
		/// hash is binding, so it must not come from a network attacker.
		/// Null if there is none or it cannot be read securely.
		/// </summary>
		internal static string GetSecureLiveVersion(CatalogPlugin cp, InstalledPlugin ip)
		{
			string url = UpdateUrlOf(cp, ip);
			if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
			try
			{
				DownloadResult dl = Net.Download(url, null, 15000);
				if (dl.IsInsecure) return null;
				string text = VersionFileText(url, dl.Data);
				if (text == null) return null;
				List<string> names = new List<string>();
				if (ip != null) names.Add(ip.Name);
				if (cp != null) { names.Add(cp.PluginName); names.Add(cp.Title); names.Add(cp.Id); }
				names.RemoveAll(delegate(string n) { return string.IsNullOrEmpty(n); });
				return ParseVersionFile(text, names);
			}
			catch (Exception) { return null; }
		}

		/// <summary>
		/// Refreshes <see cref="CatalogPlugin.LiveVersion"/> for the given
		/// installed plugins from their update URLs (FetchLiveVersions, then
		/// ApplyLiveVersions on the same thread).
		/// </summary>
		public static void RefreshLiveVersions(List<InstalledPlugin> lInstalled)
		{
			ApplyLiveVersions(FetchLiveVersions(lInstalled));
		}

		/// <summary>
		/// Reads the version files of the given installed plugins (network, for
		/// a worker thread) and returns the versions found; changes nothing, so
		/// objects shown by the UI are not touched from the worker.
		/// </summary>
		public static List<KeyValuePair<InstalledPlugin, string>> FetchLiveVersions(List<InstalledPlugin> lInstalled)
		{
			List<KeyValuePair<InstalledPlugin, string>> lResult = new List<KeyValuePair<InstalledPlugin, string>>();
			if (lInstalled == null) return lResult;
			Dictionary<string, string> dCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (InstalledPlugin ip in lInstalled)
			{
				// Plugins that are not in the catalog are checked via their own
				// update URL, like KeePass' update check does.
				CatalogPlugin cp = ip.Catalog;
				string url = UpdateUrlOf(cp, ip);
				if (string.IsNullOrEmpty(url)) continue;
				if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
				try
				{
					string text;
					if (!dCache.TryGetValue(url, out text))
					{
						text = DownloadVersionFile(url);
						dCache[url] = text;
					}
					string[] names = ((cp != null) ? new string[] { ip.Name, cp.Title, cp.Id } :
						new string[] { ip.Name });
					string v = ParseVersionFile(text, names);
					if (!string.IsNullOrEmpty(v)) lResult.Add(new KeyValuePair<InstalledPlugin, string>(ip, v));
				}
				catch (Exception) { dCache[url] = null; }
			}
			return lResult;
		}

		/// <summary>Sets the versions found by FetchLiveVersions (on the UI
		/// thread, which reads them) and keeps them for the session: plugin
		/// objects are re-created on every scan.</summary>
		public static void ApplyLiveVersions(List<KeyValuePair<InstalledPlugin, string>> l)
		{
			if (l == null) return;
			foreach (KeyValuePair<InstalledPlugin, string> kvp in l)
			{
				InstalledPlugin ip = kvp.Key;
				ip.LiveVersion = kvp.Value;
				if (ip.Catalog != null) ip.Catalog.LiveVersion = kvp.Value;
				lock (g_dLive) { g_dLive[LiveKey(ip)] = kvp.Value; }
			}
		}
	}
}

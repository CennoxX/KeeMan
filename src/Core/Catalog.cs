using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

		/// <summary>Last catalog that passed <see cref="Attestation.VerifyCatalog(byte[])"/>.</summary>
		public static string CacheFile
		{
			get { return Path.Combine(Settings.DataDirectory, "plugins.json"); }
		}

		/// <summary>GitHub's attestations of <see cref="CacheFile"/>.</summary>
		private static string CacheAttestationFile
		{
			get { return CacheFile + ".attestation"; }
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
		/// The cache is checked against its stored attestation on every load
		/// and ignored if that fails, as other programs can change it.
		/// </summary>
		public static List<CatalogPlugin> Load(bool bOnline)
		{
			Exception exError = null, exCache = null;
			List<CatalogPlugin> lCached = null;
			try { lCached = ReadCache(); }
			catch (Exception ex) { exCache = ex; }

			if (bOnline)
			{
				try
				{
					// If the server confirms that the verified cache is
					// unchanged (ETag, 304), it needs no download and no
					// attestation lookup.
					KeeMan.Install.Restarter.DebugLog("net.log", "catalog: start");
					DownloadResult dl = Net.DownloadSecureIfChanged(DefaultUrl, null,
						((lCached != null) ? Settings.TryReadCacheETag(CacheFile) : null));
					if (dl.NotModified)
					{
						Set(lCached, false);
						return lCached;
					}
					byte[] pb = dl.Data;
					List<CatalogPlugin> l = Parse(Net.DecodeText(pb));
					string strAttestation = Attestation.VerifyCatalog(pb);
					Settings.TryWriteCache(CacheAttestationFile, strAttestation);
					Settings.TryWriteCache(CacheFile, pb, dl.ETag);
					Set(l, false);
					return l;
				}
				catch (AttestationException ex)
				{
					throw new AttestationException(string.Format(Str.CatalogNotAttestedFmt, ex.Message));
				}
				catch (Exception ex) { exError = ex; }
			}

			if (lCached != null)
			{
				Set(lCached, true);
				return lCached;
			}
			if (exError == null) exError = exCache;
			if (exError != null) throw exError;
			return null; // offline requested and no cache
		}

		/// <summary>The cached catalog; null if there is none. Throws if it does
		/// not match its attestation. Exactly the checked bytes are parsed.</summary>
		private static List<CatalogPlugin> ReadCache()
		{
			if (!File.Exists(CacheFile)) return null;
			byte[] pb = File.ReadAllBytes(CacheFile);
			string strAttestation = Settings.TryReadCache(CacheAttestationFile);
			if (strAttestation == null) throw new AttestationException("No attestation for the cached index.");
			Attestation.VerifyCatalog(pb, strAttestation);
			return Parse(Net.DecodeText(pb));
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
			if (l == null) return new List<string>();
			return l.Where(s => s != null)
				.SelectMany(s => s.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
				.Select(t => t.Trim().TrimEnd(',', ';').Trim())
				.Where(u => u.Length > 0).ToList();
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

			return arr.OfType<Dictionary<string, object>>().Select(d => CatalogPlugin.FromJson(d)).ToList();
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

		// ---- plugin icons (PNG), cached in DataDirectory\icons as <sha256>.png ----

		private static string IconDirectory
		{
			get { return Path.Combine(Settings.DataDirectory, "icons"); }
		}

		private static string IconPath(CatalogPlugin cp)
		{
			return Path.Combine(IconDirectory, cp.IconSha256 + ".png");
		}

		private static bool IsIconData(byte[] pb, string strSha256)
		{
			return ((pb != null) && (pb.Length >= 8) && (pb.Length <= 64 * 1024) &&
				(pb[0] == 0x89) && (pb[1] == 0x50) && (pb[2] == 0x4E) && (pb[3] == 0x47) && // "\x89PNG"
				string.Equals(Integrity.Sha256Hex(pb), strSha256, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>Cached icon of a catalog plugin, or null if it has none or it is not cached (yet).</summary>
		public static System.Drawing.Image GetIcon(CatalogPlugin cp)
		{
			if ((cp == null) || (cp.IconSha256 == null)) return null;
			try
			{
				string p = IconPath(cp);
				if (!File.Exists(p)) return null;
				byte[] pb = File.ReadAllBytes(p);
				if (!IsIconData(pb, cp.IconSha256)) return null;
				using (MemoryStream ms = new MemoryStream(pb))
				using (System.Drawing.Image img = System.Drawing.Image.FromStream(ms))
				{
					return new System.Drawing.Bitmap(img); // independent of the stream
				}
			}
			catch (Exception) { return null; }
		}

		/// <summary>
		/// Downloads the icons that are not cached yet (only PNG files whose
		/// SHA-256 matches the attested catalog) and removes cached icons the
		/// catalog no longer names; returns how many were added.
		/// </summary>
		public static int DownloadMissingIcons(List<CatalogPlugin> l)
		{
			if (l == null) return 0;
			List<CatalogPlugin> lWithIcon = l.Where(cp => cp.IconSha256 != null).ToList();
			List<CatalogPlugin> lMissing = lWithIcon.Where(cp => !File.Exists(IconPath(cp)))
				.GroupBy(cp => cp.IconSha256).Select(g => g.First()).ToList();
			int n = 0;
			System.Threading.Tasks.Parallel.ForEach(lMissing,
				new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, delegate(CatalogPlugin cp)
			{
				try
				{
					DownloadResult dl = Net.Download(cp.IconUrl, "image/png", 10000);
					if (!IsIconData(dl.Data, cp.IconSha256)) return;
					Directory.CreateDirectory(IconDirectory);
					File.WriteAllBytes(IconPath(cp), dl.Data);
					System.Threading.Interlocked.Increment(ref n);
				}
				catch (Exception) { } // offline: the next time
			});

			// Old icons (changed or removed in the catalog); only with a full catalog
			if (lWithIcon.Count > 0)
			{
				HashSet<string> hKeep = new HashSet<string>(lWithIcon.Select(cp => cp.IconSha256 + ".png"),
					StringComparer.OrdinalIgnoreCase);
				try
				{
					if (Directory.Exists(IconDirectory))
					{
						foreach (string f in Directory.GetFiles(IconDirectory, "*.png"))
						{
							if (hKeep.Contains(Path.GetFileName(f))) continue;
							try { File.Delete(f); }
							catch (Exception) { }
						}
					}
				}
				catch (Exception) { }
			}
			return n;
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
			foreach (KeyValuePair<string, string> e in vf.Entries.Where(x => VersionUtil.Parts(x.Value).Count > 0))
			{
				if (!d.ContainsKey(e.Key)) d[e.Key] = e.Value;
				if (first == null) first = e.Value;
			}

			if (names != null)
			{
				foreach (string n in names.Where(x => !string.IsNullOrEmpty(x)))
				{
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

		/// <summary>Version file as text; KeePass also accepts gzip-compressed files.
		/// Version files are tiny: an unreachable server should not hold up the check.</summary>
		private static string DownloadVersionFile(string url)
		{
			return VersionFileText(url, Net.Download(url, null, 10000).Data);
		}

		// Version file URLs that could not be read in this session (e.g. a
		// server that no longer exists): not asked again until KeePass restarts.
		private static readonly HashSet<string> g_hFailedUrls =
			new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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

			// Plugins that are not in the catalog are checked via their own
			// update URL, like KeePass' update check does.
			List<string> lUrls;
			lock (g_hFailedUrls)
			{
				lUrls = lInstalled.Select(ip => UpdateUrlOf(ip.Catalog, ip))
					.Where(u => !string.IsNullOrEmpty(u) && u.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
						!g_hFailedUrls.Contains(u))
					.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			}

			KeeMan.Install.Restarter.DebugLog("net.log", "version files: start (" + lUrls.Count + " URLs)");
			Dictionary<string, string> dText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			System.Threading.Tasks.Parallel.ForEach(lUrls, delegate(string url)
			{
				string text = null;
				try { text = DownloadVersionFile(url); }
				catch (Exception) { lock (g_hFailedUrls) { g_hFailedUrls.Add(url); } }
				lock (dText) { dText[url] = text; }
			});
			KeeMan.Install.Restarter.DebugLog("net.log", "version files: end");

			foreach (InstalledPlugin ip in lInstalled)
			{
				CatalogPlugin cp = ip.Catalog;
				string text;
				if (!dText.TryGetValue(UpdateUrlOf(cp, ip) ?? string.Empty, out text) || (text == null)) continue;
				string[] names = ((cp != null) ? new string[] { ip.Name, cp.Title, cp.Id } :
					new string[] { ip.Name });
				string v;
				try { v = ParseVersionFile(text, names); }
				catch (Exception) { continue; }
				if (!string.IsNullOrEmpty(v)) lResult.Add(new KeyValuePair<InstalledPlugin, string>(ip, v));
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

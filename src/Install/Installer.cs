using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Integration;

namespace KeeMan.Install
{
	internal static class Installer
	{
		private static readonly List<PendingChange> g_lPending = new List<PendingChange>();

		public static List<PendingChange> Pending
		{
			get { lock (g_lPending) { return new List<PendingChange>(g_lPending); } }
		}

		public static int PendingCount
		{
			get { lock (g_lPending) { return g_lPending.Count; } }
		}

		public static PendingChange FindPending(CatalogPlugin cp, InstalledPlugin ip)
		{
			lock (g_lPending)
			{
				return g_lPending.Find(delegate(PendingChange pc) { return pc.Concerns(cp, ip); });
			}
		}

		public static void Add(PendingChange pc)
		{
			lock (g_lPending)
			{
				g_lPending.RemoveAll(delegate(PendingChange x) { return x.Concerns(pc.Catalog, pc.Installed); });
				g_lPending.Add(pc);
			}
		}

		public static void Remove(PendingChange pc)
		{
			lock (g_lPending) { g_lPending.Remove(pc); }
		}

		public static void Clear()
		{
			lock (g_lPending) { g_lPending.Clear(); }
		}

		internal static string StagingRoot
		{
			get { return Path.Combine(Settings.WorkDirectory, OpsFile.StagingDirName); }
		}

		/// <summary>
		/// Downloads, verifies and stages a plugin for installation or
		/// update. Runs on a worker thread; throws on failure.
		/// </summary>
		/// <param name="fConfirmMismatch">Asked on a hash mismatch (any source);
		/// returns true to continue anyway. Null: a mismatch always cancels.</param>
		/// <param name="fConfirmInsecure">Asked (with the question text) whenever
		/// the file was transferred without encryption, even if a hash matches,
		/// when the catalog's hash is only for an older version and no other
		/// source confirms the file, and when the plugin's entry on keepass.info
		/// does not name the download's origin; returns true to continue anyway.
		/// Null: such a download cancels.</param>
		public static PendingChange Stage(CatalogPlugin cp, InstalledPlugin ip, Func<HashResult, bool> fConfirmMismatch,
			Func<string, bool> fConfirmInsecure = null)
		{
			if (cp == null) throw new ArgumentNullException("cp");
			if (Languages.IsLanguage(cp)) return Languages.Stage(cp, ip, fConfirmInsecure);

			string url, strVersion;
			PayloadType t;
			string strFirst = cp.ResolvedDownloadUrl;
			bool bListed = (string.IsNullOrEmpty(strFirst) || CheckOrigin(cp, strFirst, fConfirmInsecure));
			DownloadResult dl = DownloadPlugin(cp, out url, out strVersion, out t);
			// Fallback to another address; not asked twice about the same plugin
			if (bListed && (url != strFirst)) CheckOrigin(cp, url, fConfirmInsecure);
			HashResult hr = Verify(cp, ip, url, dl, fConfirmMismatch, fConfirmInsecure);

			StagingArea sa = StagingArea.Create(SafeName(cp.Id ?? cp.Title) + "-" +
				DateTime.Now.ToString("yyyyMMddHHmmss"));
			List<KeyValuePair<string, string>> lFiles = StageFiles(cp, dl, t, sa);
			if (lFiles.Count == 0) throw new IOException(Str.NoPluginInArchive);

			PendingChange pc = new PendingChange((ip != null) ? ChangeKind.Update : ChangeKind.Install, cp, ip);
			pc.Version = strVersion;
			pc.Hash = hr;
			pc.SourceUrl = url;

			string target = ChooseTarget(cp, ip, lFiles.Count);
			bool bReplaced = false;
			foreach (KeyValuePair<string, string> kvp in lFiles)
			{
				string dst = Path.Combine(target, kvp.Key);
				pc.AddCopy(Path.Combine(sa.Directory, kvp.Key), dst, kvp.Value);
				if ((ip != null) && !string.IsNullOrEmpty(ip.FilePath) && string.Equals(Path.GetFullPath(dst),
					Path.GetFullPath(ip.FilePath), StringComparison.OrdinalIgnoreCase)) bReplaced = true;
			}

			// Updating: remove the old file if the new one has a different
			// name (e.g. "KPSyncForDrive-4.1.0.plgx"), otherwise KeePass
			// would load both.
			if ((ip != null) && !string.IsNullOrEmpty(ip.FilePath) && !bReplaced) pc.DeleteFiles.Add(ip.FilePath);
			return pc;
		}

		/// <summary>
		/// Checks that the plugin's entry on keepass.info names the origin of the
		/// address. If not (or if keepass.info cannot be read), asks the user:
		/// returns false to continue anyway, else throws OperationCanceledException.
		/// </summary>
		private static bool CheckOrigin(CatalogPlugin cp, string url, Func<string, bool> fConfirm)
		{
			string strError = null;
			try { if (Origin.IsListed(Origin.GetPage(), cp.Id, url)) return true; }
			catch (Exception ex) { strError = ex.Message; }
			if ((fConfirm == null) || !fConfirm(OriginQuestion(cp, url, strError)))
				throw new OperationCanceledException(Str.OriginCancelled);
			return false;
		}

		/// <summary>
		/// Downloads the plugin's file, with the fallbacks for a catalog that lags
		/// behind (latest GitHub release asset) and for SourceForge pages; url and
		/// strVersion are what was actually downloaded.
		/// </summary>
		private static DownloadResult DownloadPlugin(CatalogPlugin cp, out string url, out string strVersion,
			out PayloadType t)
		{
			url = cp.ResolvedDownloadUrl;
			if (string.IsNullOrEmpty(url)) throw new InvalidOperationException(Str.NoDownload);

			DownloadResult dl;
			strVersion = cp.Version;
			try { dl = DownloadPreferHttps(ref url); }
			catch (System.Net.WebException exWeb)
			{
				// The catalog may lag behind a new GitHub release whose file
				// name contains the version: look up the latest asset.
				System.Net.HttpWebResponse hr404 = (exWeb.Response as System.Net.HttpWebResponse);
				if ((hr404 == null) || (hr404.StatusCode != System.Net.HttpStatusCode.NotFound)) throw;
				string strTag;
				string u2 = ResolveGitHubLatestAsset(cp.Download, out strTag);
				if (u2 == null) throw;
				url = u2;
				if (!string.IsNullOrEmpty(strTag)) strVersion = strTag.TrimStart('v', 'V');
				dl = Net.Download(url, null);
			}
			if ((dl.Data == null) || (dl.Data.Length == 0)) throw new IOException(Str.EmptyDownload);

			t = Detect(dl);
			if (t == PayloadType.Html)
			{
				// SourceForge's "latest" may be a readme/folder: pick the newest
				// plugin file from the project's RSS file list instead.
				string u2 = ResolveSourceForgeFile(url);
				if (u2 != null)
				{
					url = u2;
					dl = Net.Download(url, null);
					t = Detect(dl);
				}
			}
			if (t == PayloadType.Html) throw new IOException(Str.HtmlInsteadOfFile + "\r\n" + dl.FinalUri);
			if (t == PayloadType.Unknown) throw new IOException(Str.UnknownFileType + " (" + dl.FileName + ")");
			return dl;
		}

		/// <summary>
		/// Checks the download's hash and transfer; asks the user where needed
		/// and throws OperationCanceledException if the download is not used.
		/// </summary>
		private static HashResult Verify(CatalogPlugin cp, InstalledPlugin ip, string url, DownloadResult dl,
			Func<HashResult, bool> fConfirmMismatch, Func<string, bool> fConfirmInsecure)
		{
			// The catalog hash applies to every download of this plugin (also the
			// GitHub/SourceForge fallbacks), unless the version file announces a
			// newer version than the catalog's.
			bool bOutdated = false;
			if (!string.IsNullOrEmpty(cp.Sha256))
				bOutdated = IsCatalogOutdated(cp.Version, Catalog.GetSecureLiveVersion(cp, ip));
			HashResult hr = Integrity.Check(url, dl, cp.Sha256, bOutdated);
			// A different hash is never ignored silently: the user decides
			if ((hr.State == HashState.Mismatch) && ((fConfirmMismatch == null) || !fConfirmMismatch(hr)))
				throw new OperationCanceledException(Str.HashMismatchCancelled);
			// The catalog has a hash, but only for its older version, and no other
			// source confirms the newer file: a check was expected, so ask too
			if ((hr.State == HashState.NotAvailable) && (hr.UncheckedCatalogSource != null) &&
				((fConfirmInsecure == null) || !fConfirmInsecure(UncheckedQuestion(cp, hr))))
				throw new OperationCanceledException(Str.UncheckedCancelled);
			// A source that may have a hash could not be asked (e.g. GitHub's
			// limit of 60 requests per hour): unchecked, not "no hash"
			if ((hr.State == HashState.NotAvailable) && (hr.UncheckedCatalogSource == null) &&
				(hr.LookupFailed != null) &&
				((fConfirmInsecure == null) || !fConfirmInsecure(LookupFailedQuestion(cp, hr))))
				throw new OperationCanceledException(Str.UncheckedCancelled);

			// Unencrypted transfer: always a clear warning, even with a matching hash
			if (dl.IsInsecure && ((fConfirmInsecure == null) || !fConfirmInsecure(InsecureQuestion(cp, dl, hr))))
				throw new OperationCanceledException(Str.InsecureCancelled);
			return hr;
		}

		/// <summary>The files that make up the plugin, written to the staging
		/// area: (relative path, SHA-256).</summary>
		private static List<KeyValuePair<string, string>> StageFiles(CatalogPlugin cp, DownloadResult dl,
			PayloadType t, StagingArea sa)
		{
			if (t == PayloadType.Zip) return ExtractPluginFiles(dl.Data, sa);

			List<KeyValuePair<string, string>> l = new List<KeyValuePair<string, string>>();
			string fn = dl.FileName;
			string want = ((t == PayloadType.Plgx) ? ".plgx" : ".dll");
			if (string.IsNullOrEmpty(fn)) fn = SafeName(cp.Title) + want;
			if (!fn.EndsWith(want, StringComparison.OrdinalIgnoreCase))
				fn = Path.GetFileNameWithoutExtension(fn) + want;
			string strHash;
			if (sa.Write(fn, dl.Data, out strHash) == null) throw new IOException(Str.UnknownFileType + " (" + fn + ")");
			l.Add(new KeyValuePair<string, string>(fn, strHash));
			return l;
		}

		/// <summary>
		/// Target folder: keep an existing plugin where it is; single files go
		/// to Plugins\, multi-file plugins to Plugins\&lt;Name&gt;\.
		/// </summary>
		private static string ChooseTarget(CatalogPlugin cp, InstalledPlugin ip, int nFiles)
		{
			if ((ip != null) && ip.InSubFolder) return ip.Directory;
			if ((ip != null) && (nFiles == 1)) return ip.Directory;
			if (nFiles == 1) return Installed.PluginsDirectory;
			return Path.Combine(Installed.PluginsDirectory, SafeName(cp.Title));
		}

		private static readonly System.Text.RegularExpressions.Regex g_rxGhLatest =
			new System.Text.RegularExpressions.Regex(
			@"^https://github\.com/([^/]+)/([^/]+)/releases/latest/download/([^/?#]+)$",
			System.Text.RegularExpressions.RegexOptions.IgnoreCase);

		/// <summary>
		/// For "github.com/o/r/releases/latest/download/Name-{major}.{minor}.zip"
		/// returns the download URL of the latest release asset matching the
		/// name pattern, or null.
		/// </summary>
		internal static string ResolveGitHubLatestAsset(string strTemplate, out string strTag)
		{
			strTag = null;
			System.Text.RegularExpressions.Match m = g_rxGhLatest.Match(strTemplate ?? string.Empty);
			if (!m.Success || !VersionUtil.HasTemplate(m.Groups[3].Value)) return null;

			string pat = System.Text.RegularExpressions.Regex.Escape(Uri.UnescapeDataString(m.Groups[3].Value));
			pat = System.Text.RegularExpressions.Regex.Replace(pat, @"\\\{(major|minor|patch|revision)\}", @"\d+",
				System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			System.Text.RegularExpressions.Regex rx = new System.Text.RegularExpressions.Regex("^" + pat + "$",
				System.Text.RegularExpressions.RegexOptions.IgnoreCase);

			string api = "https://api.github.com/repos/" + m.Groups[1].Value + "/" + m.Groups[2].Value +
				"/releases/latest";
			Dictionary<string, object> rel = Json.Parse(Net.DecodeText(Net.DownloadSecure(api,
				"application/vnd.github+json").Data)) as Dictionary<string, object>;
			if (rel == null) return null;
			strTag = Json.GetString(rel, "tag_name");
			object oAssets;
			if (!rel.TryGetValue("assets", out oAssets)) return null;
			List<object> assets = (oAssets as List<object>);
			if (assets == null) return null;
			foreach (Dictionary<string, object> a in assets.OfType<Dictionary<string, object>>())
			{
				string name = Json.GetString(a, "name");
				if (!string.IsNullOrEmpty(name) && rx.IsMatch(name))
					return Json.GetString(a, "browser_download_url");
			}
			return null;
		}

		private static readonly System.Text.RegularExpressions.Regex g_rxSf =
			new System.Text.RegularExpressions.Regex(@"sourceforge\.net/projects/([^/?#]+)",
			System.Text.RegularExpressions.RegexOptions.IgnoreCase);
		private static readonly System.Text.RegularExpressions.Regex g_rxSfLink =
			new System.Text.RegularExpressions.Regex(@"<link>([^<]+?\.(plgx|dll|zip)/download)</link>",
			System.Text.RegularExpressions.RegexOptions.IgnoreCase);

		/// <summary>Newest .plgx/.dll/.zip (non-source) file of a SourceForge project, or null.</summary>
		internal static string ResolveSourceForgeFile(string url)
		{
			try
			{
				System.Text.RegularExpressions.Match m = g_rxSf.Match(url ?? string.Empty);
				if (!m.Success) return null;
				string rss = Net.DownloadString("https://sourceforge.net/projects/" + m.Groups[1].Value +
					"/rss?path=/");
				foreach (System.Text.RegularExpressions.Match l in g_rxSfLink.Matches(rss))
				{
					string u = System.Net.WebUtility.HtmlDecode(l.Groups[1].Value);
					string lower = u.ToLowerInvariant();
					int iFiles = lower.IndexOf("/files/", StringComparison.Ordinal);
					if (iFiles >= 0) lower = lower.Substring(iFiles); // ignore "sourceforge.net"
					if (lower.Contains("source") || lower.Contains("/src") || lower.Contains("-src")) continue;
					return u;
				}
			}
			catch (Exception) { }
			return null;
		}

		/// <summary>Creates an uninstall change. Throws if not possible.</summary>
		public static PendingChange CreateUninstall(InstalledPlugin ip)
		{
			if (ip == null) throw new ArgumentNullException("ip");
			if (Languages.IsLanguage(ip)) return Languages.CreateUninstall(ip);
			if (ip.IsInstallerManaged) throw new InvalidOperationException(Str.InstallerManaged);
			if (string.IsNullOrEmpty(ip.FilePath) ||
				!InstalledPlugin.IsBelow(ip.FilePath, Installed.PluginsDirectory))
				throw new InvalidOperationException(Str.OutsidePluginsFolder);

			PendingChange pc = new PendingChange(ChangeKind.Uninstall, ip.Catalog, ip);
			if (ip.InSubFolder && (CountPluginsIn(ip.Directory) <= 1)) pc.DeleteDirs.Add(ip.Directory);
			else pc.DeleteFiles.Add(ip.FilePath);
			return pc;
		}

		/// <summary>Number of plugin files (.plgx/.dll that are KeePass plugins) in a folder tree.</summary>
		private static int CountPluginsIn(string dir)
		{
			int n = 0;
			try
			{
				if (KeePass.Program.MainForm == null) return 1;
				foreach (LoadedPlugin pi in KpReflection.GetLoadedPlugins())
				{
					string p = pi.DisplayFilePath;
					if (string.IsNullOrEmpty(p) || !File.Exists(p)) p = pi.FilePath;
					if (!string.IsNullOrEmpty(p) && InstalledPlugin.IsBelow(p, dir)) ++n;
				}
			}
			catch (Exception) { return 99; }
			return n;
		}

		internal enum PayloadType
		{
			Unknown,
			Zip,
			Plgx,
			Dll,
			Html
		}

		internal static PayloadType Detect(DownloadResult dl)
		{
			byte[] pb = dl.Data;
			if (pb.Length >= 4 && pb[0] == 0x50 && pb[1] == 0x4B && pb[2] == 0x03 && pb[3] == 0x04)
				return PayloadType.Zip;
			if (pb.Length >= 2 && pb[0] == 0x4D && pb[1] == 0x5A) return PayloadType.Dll;
			// PLGX signature: 0x65D90719 (little endian)
			if (pb.Length >= 8 && pb[0] == 0x19 && pb[1] == 0x07 && pb[2] == 0xD9 && pb[3] == 0x65)
				return PayloadType.Plgx;

			string fn = (dl.FileName ?? string.Empty).ToLowerInvariant();
			if (fn.EndsWith(".plgx")) return PayloadType.Plgx;

			string head = Encoding.ASCII.GetString(pb, 0, Math.Min(pb.Length, 512)).TrimStart().ToLowerInvariant();
			if (head.StartsWith("<!doctype html") || head.StartsWith("<html") ||
				((dl.ContentType ?? string.Empty).IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0))
				return PayloadType.Html;
			return PayloadType.Unknown;
		}

		private static bool IsSourceOrJunk(string path)
		{
			string p = "/" + path.Replace('\\', '/').ToLowerInvariant();
			if (p.Contains("/src/") || p.Contains("/source/") || p.Contains("-source") ||
				p.Contains("/sources/") || p.Contains("/__macosx/") || p.Contains("/obj/")) return true;
			string ext = Path.GetExtension(p);
			switch (ext)
			{
				case ".cs": case ".csproj": case ".sln": case ".pdb": case ".resx":
				case ".vb": case ".vbproj": case ".user": case ".suo":
					return true;
			}
			return false;
		}

		private static bool IsUnsafeEntry(string name)
		{
			if (string.IsNullOrEmpty(name)) return true;
			string n = name.Replace('\\', '/');
			return (n.StartsWith("/") || n.Contains(":") || (Array.IndexOf(n.Split('/'), "..") >= 0));
		}

		/// <summary>
		/// Extracts the files that make up the plugin from a release zip into the
		/// staging area and returns (path relative to it, SHA-256) of each.
		/// </summary>
		internal static List<KeyValuePair<string, string>> ExtractPluginFiles(byte[] pbZip, StagingArea sa)
		{
			List<KeyValuePair<string, string>> lResult = new List<KeyValuePair<string, string>>();
			using (ZipArchive za = new ZipArchive(new MemoryStream(pbZip), ZipArchiveMode.Read))
			{
				// Files only (an empty name is a folder)
				List<ZipArchiveEntry> files = za.Entries.Where(x => !string.IsNullOrEmpty(x.Name) &&
					!IsUnsafeEntry(x.FullName) && !IsSourceOrJunk(x.FullName)).ToList();

				// Prefer PLGX files (compiled by KeePass for the local .NET)
				List<ZipArchiveEntry> plgx = files.FindAll(delegate(ZipArchiveEntry e)
				{
					return e.Name.EndsWith(".plgx", StringComparison.OrdinalIgnoreCase);
				});

				string root;
				List<ZipArchiveEntry> take;
				if (plgx.Count > 0)
				{
					root = Shallowest(plgx);
					take = plgx;
					// Translations shipped next to the PLGX
					foreach (ZipArchiveEntry e in files.Where(x => x.Name.EndsWith(".language.xml",
						StringComparison.OrdinalIgnoreCase) && !take.Contains(x)))
						take.Add(e);
				}
				else
				{
					List<ZipArchiveEntry> dlls = files.FindAll(delegate(ZipArchiveEntry e)
					{
						return e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
					});
					if (dlls.Count == 0) return lResult;
					root = Shallowest(dlls);
					// Everything below the folder of the main DLL (dependencies,
					// helper executables, configs, translations).
					take = files.FindAll(delegate(ZipArchiveEntry e)
					{
						return Dir(e.FullName).StartsWith(root, StringComparison.OrdinalIgnoreCase);
					});
				}

				long lBudget = Net.MaxUnpackedBytes;
				foreach (ZipArchiveEntry e in take)
				{
					string full = e.FullName.Replace('\\', '/');
					string rel = ((root.Length > 0 && full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) ?
						full.Substring(root.Length) : e.Name);
					rel = rel.TrimStart('/').Replace('/', '\\');
					if (IsUnsafeEntry(rel)) continue;

					string strHash;
					if (sa.Write(rel, Net.ReadZipEntry(e, ref lBudget), out strHash) == null) continue;
					// Two entries with the same path: the last one is the file
					lResult.RemoveAll(delegate(KeyValuePair<string, string> kvp)
					{
						return string.Equals(kvp.Key, rel, StringComparison.OrdinalIgnoreCase);
					});
					lResult.Add(new KeyValuePair<string, string>(rel, strHash));
				}
			}
			return lResult;
		}

		private static string Dir(string fullName)
		{
			string f = fullName.Replace('\\', '/');
			int i = f.LastIndexOf('/');
			return ((i >= 0) ? f.Substring(0, i + 1) : string.Empty);
		}

		private static string Shallowest(List<ZipArchiveEntry> l)
		{
			// The first of the least deep folders (OrderBy is stable)
			return (l.Select(e => Dir(e.FullName)).OrderBy(d => d.Split('/').Length).FirstOrDefault() ?? string.Empty);
		}

		public static string SafeName(string s)
		{
			if (string.IsNullOrEmpty(s)) return "Plugin";
			string r = new string(s.Where(c => char.IsLetterOrDigit(c) || (c == '-') || (c == '_') || (c == '.'))
				.ToArray()).Trim('.');
			return ((r.Length > 0) ? r : "Plugin");
		}

		/// <summary>
		/// Downloads an http:// address via https:// if the server offers the
		/// same file there; otherwise as given (then marked as unencrypted).
		/// </summary>
		private static DownloadResult DownloadPreferHttps(ref string url)
		{
			if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
			{
				string strHttps = "https://" + url.Substring(7);
				try
				{
					DownloadResult d = Net.Download(strHttps, null, 15000);
					PayloadType t = Detect(d);
					if ((d.Data != null) && (d.Data.Length > 0) && (t != PayloadType.Html) && (t != PayloadType.Unknown))
					{
						url = strHttps;
						return d;
					}
				}
				catch (Exception) { }
			}
			return Net.Download(url, null);
		}

		/// <summary>True if the version file announces a newer version than
		/// the catalog.</summary>
		internal static bool IsCatalogOutdated(string strCatalogVersion, string strLiveVersion)
		{
			if (string.IsNullOrEmpty(strCatalogVersion) || string.IsNullOrEmpty(strLiveVersion)) return false;
			try { return (VersionUtil.Compare(strLiveVersion, strCatalogVersion) > 0); }
			catch (Exception) { return false; }
		}

		internal static string InsecureQuestion(CatalogPlugin cp, DownloadResult dl, HashResult hr)
		{
			List<string> l = new List<string>();
			foreach (Uri u in dl.InsecureUris) l.Add("    " + u);
			string strHash = ((hr != null) && (hr.State == HashState.Verified)) ?
				string.Format(Str.InsecureHashOkFmt, hr.Source) : Str.InsecureNoHash;
			return string.Format(Str.InsecureIntroFmt, (cp != null) ? cp.Title : "?") + "\r\n" +
				string.Join("\r\n", l.ToArray()) + "\r\n\r\n" + Str.InsecureRisk + "\r\n\r\n" +
				strHash + "\r\n\r\n" + Str.MismatchAsk;
		}

		/// <summary>Question shown on a hash mismatch, with likely causes depending on the source.</summary>
		internal static string MismatchQuestion(CatalogPlugin cp, HashResult hr)
		{
			return string.Format(Str.MismatchIntroFmt, (cp != null) ? cp.Title : "?", hr.Source) +
				"\r\n\r\n" + Str.Expected + ": " + hr.Expected + "\r\n" + Str.Actual + ": " + hr.Actual +
				"\r\n\r\n" + (hr.FromCatalog ? Str.MismatchCatalogCauses : Str.MismatchPublisherCauses) +
				"\r\n\r\n" + Str.MismatchAsk;
		}

		internal static string UncheckedQuestion(CatalogPlugin cp, HashResult hr)
		{
			return string.Format(Str.UncheckedIntroFmt, (cp != null) ? cp.Title : "?",
				hr.UncheckedCatalogSource, (cp != null) ? cp.Version : "?") +
				"\r\n\r\n" + Str.UncheckedCauses + "\r\n\r\n" + Str.MismatchAsk;
		}

		/// <param name="strError">Why keepass.info could not be read; null if it
		/// was read and does not name the address.</param>
		internal static string OriginQuestion(CatalogPlugin cp, string url, string strError)
		{
			Uri u;
			string strUrl = (Uri.TryCreate(url, UriKind.Absolute, out u) ? u.AbsoluteUri : OpsFile.OneLine(url));
			return ((strError != null) ? string.Format(Str.OriginLookupFailedFmt, cp.Title, strError) :
				string.Format(Str.OriginUnlistedFmt, cp.Title)) + "\r\n    " + strUrl + "\r\n\r\n" +
				((strError != null) ? Str.OriginLookupFailedHint : Str.OriginUnlistedCauses) +
				"\r\n    " + Catalog.PluginPageUrl(cp.Id) + "\r\n\r\n" + Str.MismatchAsk;
		}

		internal static string LookupFailedQuestion(CatalogPlugin cp, HashResult hr)
		{
			return string.Format(Str.LookupFailedIntroFmt, (cp != null) ? cp.Title : "?", hr.LookupFailed) +
				"\r\n\r\n" + Str.LookupFailedCauses + "\r\n\r\n" + Str.MismatchAsk;
		}

		private static readonly System.Text.RegularExpressions.Regex g_rxGitHubRepo =
			new System.Text.RegularExpressions.Regex(
			@"^https?://(?:github\.com|raw\.githubusercontent\.com)/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)(?:[/?#]|$)",
			System.Text.RegularExpressions.RegexOptions.IgnoreCase);

		/// <summary>"owner/repo" of a GitHub-hosted change, or null.</summary>
		internal static string GitHubRepo(PendingChange pc)
		{
			List<string> l = new List<string>();
			l.Add(pc.SourceUrl);
			if (pc.Catalog != null)
			{
				l.Add(pc.Catalog.Download);
				l.Add(pc.Catalog.Website);
				l.Add(pc.Catalog.SourceCode);
			}
			foreach (string u in l)
			{
				System.Text.RegularExpressions.Match m = g_rxGitHubRepo.Match(u ?? string.Empty);
				if (m.Success) return m.Groups[1].Value + "/" + m.Groups[2].Value.Replace(".git", string.Empty);
			}
			return null;
		}

		public static string ReleaseNotesFile
		{
			get { return Path.Combine(Settings.WorkDirectory, "releasenotes.txt"); }
		}

		/// <summary>
		/// Remembers the GitHub repositories of the plugins being updated, so the
		/// notification after the restart can open their release notes.
		/// </summary>
		public static void WriteReleaseNotesFile(List<PendingChange> l)
		{
			List<string> lRepos = l.Where(pc => pc.Kind == ChangeKind.Update).Select(pc => GitHubRepo(pc))
				.Where(r => r != null).Distinct().ToList();
			try
			{
				if (lRepos.Count > 0) File.WriteAllLines(ReleaseNotesFile, lRepos.ToArray(), new UTF8Encoding(false));
				else if (File.Exists(ReleaseNotesFile)) File.Delete(ReleaseNotesFile);
			}
			catch (Exception) { }

			// Only translations: the notification after the restart refers to the language window
			bool bOnlyLang = ((l.Count > 0) && l.TrueForAll(delegate(PendingChange pc)
			{
				return ((pc.Catalog != null) ? Languages.IsLanguage(pc.Catalog) :
					((pc.Installed != null) && Languages.IsLanguage(pc.Installed)));
			}));
			try
			{
				if (bOnlyLang) File.WriteAllText(LanguagesOnlyFile, "1");
				else if (File.Exists(LanguagesOnlyFile)) File.Delete(LanguagesOnlyFile);
			}
			catch (Exception) { }
		}

		private static string LanguagesOnlyFile
		{
			get { return Path.Combine(Settings.WorkDirectory, "languages-only.txt"); }
		}

		/// <summary>Reads (once) whether the last applied changes were translations only.</summary>
		public static bool TakeLanguagesOnly()
		{
			try
			{
				if (!File.Exists(LanguagesOnlyFile)) return false;
				File.Delete(LanguagesOnlyFile);
				return true;
			}
			catch (Exception) { return false; }
		}

		/// <summary>Reads (once) the repositories written by WriteReleaseNotesFile.</summary>
		public static List<string> TakeReleaseNotesRepos()
		{
			List<string> l = new List<string>();
			try
			{
				if (!File.Exists(ReleaseNotesFile)) return l;
				l.AddRange(File.ReadAllLines(ReleaseNotesFile, Encoding.UTF8).Select(s => s.Trim()).Where(t => t.Length > 0));
				File.Delete(ReleaseNotesFile);
			}
			catch (Exception) { }
			return l;
		}

		/// <summary>Writes the operations file (see OpsFile) and returns its
		/// path; strHash is the SHA-256 of the file as written, which the apply
		/// step checks before doing anything.</summary>
		public static string WriteOpsFile(List<PendingChange> l, out string strHash)
		{
			return OpsFile.Write(l, "ops.txt", out strHash);
		}

		/// <summary>Where the apply step moves replaced/removed plugin files.</summary>
		public static string TrashDirectory
		{
			get { return Path.Combine(Settings.WorkDirectory, "old"); }
		}

		/// <summary>
		/// Removes leftovers of earlier apply runs: old files in the trash
		/// folder in %TEMP%, and "*.keeman-old" files and folders in the
		/// Plugins folder that were moved aside while still in use (e.g. a
		/// running browser helper). Files still in use stay for a later run.
		/// </summary>
		public static void RemoveLeftovers()
		{
			// Old files in %TEMP% (folders of an elevated run are admin-only;
			// those are removed by the next apply run)
			try
			{
				if (Directory.Exists(TrashDirectory))
				{
					foreach (string d in Directory.GetDirectories(TrashDirectory))
					{
						try { Directory.Delete(d, true); }
						catch (Exception) { }
					}
				}
			}
			catch (Exception) { }

			try
			{
				string root = Installed.PluginsDirectory;
				if (!Directory.Exists(root)) return;
				foreach (string d in Directory.GetDirectories(root, "*" + OpsFile.OldSuffix + "*", SearchOption.AllDirectories))
				{
					try { Directory.Delete(d, true); }
					catch (Exception) { }
				}
				foreach (string f in Directory.GetFiles(root, "*" + OpsFile.OldSuffix + "*", SearchOption.AllDirectories))
				{
					try { File.Delete(f); }
					catch (Exception) { }
				}
			}
			catch (Exception) { }
		}

		/// <summary>
		/// Does this change need administrator rights? Only if its target folder
		/// is not writable (or a per-machine KeePass setup runs). A change in a
		/// folder the user can write to is never applied elevated: any program
		/// of the user could put a link there that redirects an elevated step.
		/// </summary>
		public static bool NeedsElevation(PendingChange pc)
		{
			if (pc == null) return false;
			if (KeePassUpdater.IsKeePassUpdate(pc))
				return (((pc.Setup != null) && pc.Setup.Elevate) || !IsFolderWritable(Installed.KeePassDirectory));
			if (Languages.IsLanguage(pc.Catalog) || Languages.IsLanguage(pc.Installed))
				return !IsFolderWritable(Languages.Directory);
			return !IsFolderWritable(Installed.PluginsDirectory);
		}

		/// <summary>A folder that does not exist yet counts as writable if it can be created.</summary>
		private static bool IsFolderWritable(string dir)
		{
			try
			{
				if (!Directory.Exists(dir))
				{
					string parent = Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd('\\'));
					return (!string.IsNullOrEmpty(parent) && IsFolderWritable(parent));
				}
				string p = Path.Combine(dir, "KeeMan-write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
				File.WriteAllText(p, "x");
				File.Delete(p);
				return true;
			}
			catch (Exception) { return false; }
		}
	}
}

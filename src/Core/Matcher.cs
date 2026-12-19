using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeeMan.Core
{
	/// <summary>Maps installed plugins to catalog entries.</summary>
	internal static class Matcher
	{
		private static readonly Regex g_rxGitHubRepo = new Regex(
			@"github(?:usercontent)?\.com/[^/]+/([^/?#]+)", RegexOptions.IgnoreCase);
		private static readonly Regex g_rxTrailingVersion = new Regex(
			@"[-_. ]*v?\d+([-_.]\d+)*$", RegexOptions.IgnoreCase);
		private static readonly Regex g_rxPlaceholder = new Regex(@"\{[^}]*\}");

		public static string Normalize(string s)
		{
			if (string.IsNullOrEmpty(s)) return string.Empty;
			return new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
		}

		private static string NormUrl(string u)
		{
			if (string.IsNullOrEmpty(u)) return string.Empty;
			u = u.Trim().ToLowerInvariant();
			if (u.StartsWith("http://")) u = "https://" + u.Substring(7);
			return u.Replace("/refs/heads/", "/");
		}

		/// <summary>"KPSyncForDrive-4.1.0.plgx" -> "kpsyncfordrive".</summary>
		public static string FileKey(string fileName)
		{
			if (string.IsNullOrEmpty(fileName)) return string.Empty;
			string f = fileName.Split('?')[0];
			// SourceForge: ".../files/1.1/SftpSync.plgx/download"
			if (f.EndsWith("/download", StringComparison.OrdinalIgnoreCase) && (f.IndexOf("/files/",
				StringComparison.OrdinalIgnoreCase) >= 0) && !f.EndsWith("/files/latest/download",
				StringComparison.OrdinalIgnoreCase))
				f = f.Substring(0, f.Length - "/download".Length);
			string s = Path.GetFileName(Uri.UnescapeDataString(f).Replace('/', '\\'));
			string ext = Path.GetExtension(s);
			if (!string.IsNullOrEmpty(ext) && (ext.Length <= 5)) s = s.Substring(0, s.Length - ext.Length);
			s = g_rxPlaceholder.Replace(s, string.Empty);
			s = g_rxTrailingVersion.Replace(s, string.Empty);
			s = s.TrimEnd('-', '_', '.', ' ');
			if (s.Equals("download", StringComparison.OrdinalIgnoreCase)) return string.Empty;
			return Normalize(s);
		}

		private static string RepoKey(string url)
		{
			if (string.IsNullOrEmpty(url)) return string.Empty;
			Match m = g_rxGitHubRepo.Match(url);
			if (m.Success) return Normalize(m.Groups[1].Value);
			Match sf = Regex.Match(url, @"sourceforge\.net/projects/([^/?#]+)", RegexOptions.IgnoreCase);
			if (sf.Success) return Normalize(sf.Groups[1].Value);
			return string.Empty;
		}

		/// <summary>Who publishes the updates at a URL: "github/owner/repo",
		/// "sourceforge/project", otherwise the host (without "www.").</summary>
		private static string OriginKey(string url)
		{
			Uri u;
			if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out u) ||
				string.IsNullOrEmpty(u.Host)) return string.Empty;
			string host = u.Host.ToLowerInvariant();
			if (host.StartsWith("www.")) host = host.Substring(4);
			string[] seg = u.AbsolutePath.Trim('/').ToLowerInvariant().Split('/');
			if (((host == "github.com") || (host == "raw.githubusercontent.com")) && (seg.Length >= 2))
				return "github/" + seg[0] + "/" + seg[1];
			if ((host == "sourceforge.net") && (seg.Length >= 2) && (seg[0] == "projects"))
				return "sourceforge/" + seg[1];
			return host;
		}

		/// <summary>The installed plugin gets its updates from somewhere else than the
		/// catalog entry: a different plugin that only shares its name, file or title
		/// (it must not become its "update").</summary>
		private static bool IsOtherOrigin(InstalledPlugin ip, CatalogPlugin cp)
		{
			string a = OriginKey(ip.UpdateUrl), b = OriginKey(cp.UpdateUrl);
			return ((a.Length > 0) && (b.Length > 0) && (a != b));
		}

		public static void MatchAll(List<InstalledPlugin> lInst, List<CatalogPlugin> lCat)
		{
			foreach (InstalledPlugin ip in lInst) ip.Catalog = null;
			if ((lCat == null) || (lCat.Count == 0)) return;

			HashSet<CatalogPlugin> used = new HashSet<CatalogPlugin>();

			// Pass 0: exact plugin name as reported by KeePass (deterministic).
			// Entries sharing a name (e.g. a plugin and its fork) are told apart
			// by update URL, then by file name; otherwise later passes decide.
			foreach (InstalledPlugin ip in lInst)
			{
				if (string.IsNullOrEmpty(ip.Name)) continue;
				List<CatalogPlugin> cands = lCat.FindAll(delegate(CatalogPlugin cp)
				{
					return !used.Contains(cp) && !IsOtherOrigin(ip, cp) && !string.IsNullOrEmpty(cp.PluginName) &&
						string.Equals(cp.PluginName.Trim(), ip.Name.Trim(), StringComparison.OrdinalIgnoreCase);
				});
				if (cands.Count > 1)
				{
					string u = NormUrl(ip.UpdateUrl);
					List<CatalogPlugin> byUrl = cands.FindAll(delegate(CatalogPlugin cp)
					{
						return (u.Length > 0) && (NormUrl(cp.UpdateUrl) == u);
					});
					if (byUrl.Count == 1) cands = byUrl;
					else
					{
						string fk = FileKey(ip.FilePath);
						List<CatalogPlugin> byFile = cands.FindAll(delegate(CatalogPlugin cp)
						{
							return (fk.Length > 0) && (FileKey(cp.Download) == fk);
						});
						if (byFile.Count >= 1) cands = byFile;
						if (cands.Count > 1)
						{
							// Same name and file: the installed version decides
							List<CatalogPlugin> byVer = cands.FindAll(delegate(CatalogPlugin cp)
							{
								return !string.IsNullOrEmpty(ip.Version) && !string.IsNullOrEmpty(cp.Version) &&
									VersionUtil.Equivalent(ip.Version, cp.Version);
							});
							if (byVer.Count == 1) cands = byVer;
						}
					}
				}
				if (cands.Count == 1) { ip.Catalog = cands[0]; used.Add(cands[0]); }
			}

			// Pass 1: update URL
			foreach (InstalledPlugin ip in lInst)
			{
				if (ip.Catalog != null) continue;
				string u = NormUrl(ip.UpdateUrl);
				if (u.Length == 0) continue;
				CatalogPlugin hit = null;
				int n = 0;
				foreach (CatalogPlugin cp in lCat)
				{
					if (NormUrl(cp.UpdateUrl) == u) { hit = cp; ++n; }
				}
				if ((n == 1) && !used.Contains(hit)) { ip.Catalog = hit; used.Add(hit); }
			}

			// Pass 2: file name of the download vs. the installed file
			MatchBy(lInst, lCat, used, delegate(InstalledPlugin ip) { return FileKey(ip.FilePath); },
				delegate(CatalogPlugin cp) { return FileKey(cp.Download); });

			// Pass 3: plugin name vs. catalog title / id
			MatchBy(lInst, lCat, used, delegate(InstalledPlugin ip) { return Normalize(ip.Name); },
				delegate(CatalogPlugin cp) { return Normalize(cp.Title); });
			MatchBy(lInst, lCat, used, delegate(InstalledPlugin ip) { return FileKey(ip.FilePath); },
				delegate(CatalogPlugin cp) { return Normalize(cp.Title); });
			MatchBy(lInst, lCat, used, delegate(InstalledPlugin ip) { return Normalize(ip.Name); },
				delegate(CatalogPlugin cp) { return Normalize(cp.Id); });

			// Pass 4: repository name (GitHub / SourceForge project)
			MatchBy(lInst, lCat, used, delegate(InstalledPlugin ip) { return FileKey(ip.FilePath); },
				delegate(CatalogPlugin cp)
				{
					string k = RepoKey(cp.Download);
					return ((k.Length > 0) ? k : RepoKey(cp.Website));
				});
		}

		private static void MatchBy(List<InstalledPlugin> lInst, List<CatalogPlugin> lCat,
			HashSet<CatalogPlugin> used, Func<InstalledPlugin, string> fInst, Func<CatalogPlugin, string> fCat)
		{
			foreach (InstalledPlugin ip in lInst)
			{
				if (ip.Catalog != null) continue;
				string k = fInst(ip);
				if (k.Length < 3) continue;

				CatalogPlugin hit = null;
				int n = 0;
				foreach (CatalogPlugin cp in lCat)
				{
					if (used.Contains(cp) || IsOtherOrigin(ip, cp)) continue;
					if (fCat(cp) == k) { hit = cp; ++n; }
				}
				if (n == 1) { ip.Catalog = hit; used.Add(hit); }
			}
		}
	}
}

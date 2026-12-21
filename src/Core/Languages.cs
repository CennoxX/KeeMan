using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using KeeMan.Infrastructure;
using KeeMan.Install;
using KeeMan.Integration;

namespace KeeMan.Core
{
	/// <summary>
	/// KeePass translations (.lngx), shown in KeeMan's language window (View ›
	/// Change Language). Available ones from keepass.info/translations.html (all
	/// languages with their translators and the current file of each, also if
	/// it was made for an older KeePass), installed ones from KeePass' Languages
	/// folder (the only place KeePass loads them from). Downloads are checked
	/// against the MD5 that SourceForge's file feed lists. They are installed,
	/// updated and removed like plugins (staged changes, applied on restart).
	/// </summary>
	internal static class Languages
	{
		public const string PageUrl = "https://keepass.info/translations.html";
		private const string FeedUrlFmt = "https://sourceforge.net/projects/keepass/rss?path=/Translations%202.x/{0}";
		private const string IdPrefix = "keepass-translation:";

		public static string Directory
		{
			get { return Path.Combine(Installed.KeePassDirectory, "Languages"); }
		}

		private static string CacheFile
		{
			get { return Path.Combine(Settings.DataDirectory, "translations.html"); }
		}

		public static bool IsLanguage(CatalogPlugin cp)
		{
			return ((cp != null) && (cp.Id != null) && cp.Id.StartsWith(IdPrefix, StringComparison.Ordinal));
		}

		public static bool IsLanguage(InstalledPlugin ip)
		{
			return ((ip != null) && (ip.FilePath != null) &&
				ip.FilePath.EndsWith(".lngx", StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>File name of the translation, e.g. "German.lngx".</summary>
		internal static string FileNameOf(CatalogPlugin cp)
		{
			return cp.Id.Substring(IdPrefix.Length) + ".lngx";
		}

		private static readonly object g_oSync = new object();
		private static List<CatalogPlugin> g_lCurrent = null;
		private static bool g_bFromCache = false;

		/// <summary>Translations loaded so far (may be null).</summary>
		public static List<CatalogPlugin> Current
		{
			get { lock (g_oSync) { return g_lCurrent; } }
		}

		/// <summary>The last list came from the cache (keepass.info not reachable).</summary>
		public static bool IsFromCache
		{
			get { lock (g_oSync) { return g_bFromCache; } }
		}

		/// <summary>Translations loaded so far, else the cached list (no download); null if neither.</summary>
		public static List<CatalogPlugin> CurrentOrCached()
		{
			List<CatalogPlugin> l = Current;
			if (l != null) return l;
			try { return Load(false); }
			catch (Exception) { return null; }
		}

		/// <summary>
		/// Available translations (one per language). Online with cache
		/// fallback; null if neither works.
		/// </summary>
		public static List<CatalogPlugin> Load(bool bOnline)
		{
			string strHtml = null;
			bool bFromCache = false;
			if (bOnline)
			{
				try
				{
					// Unchanged since the cached copy (ETag, 304): no download
					DownloadResult dl = Net.DownloadSecureIfChanged(PageUrl, null, Settings.TryReadCacheETag(CacheFile));
					if (dl.NotModified) strHtml = Settings.TryReadCache(CacheFile);
					else
					{
						strHtml = Net.DecodeText(dl.Data);
						if (Parse(strHtml).Count == 0) strHtml = null; // not the expected page
						else Settings.TryWriteCache(CacheFile, strHtml, dl.ETag);
					}
				}
				catch (Exception) { strHtml = null; }
			}
			if (strHtml == null)
			{
				strHtml = Settings.TryReadCache(CacheFile);
				bFromCache = (strHtml != null);
			}
			if (strHtml == null) return null;
			List<CatalogPlugin> l = Parse(strHtml);
			lock (g_oSync) { g_lCurrent = l; g_bFromCache = bFromCache; }
			return l;
		}

		private static readonly Regex g_rxRow = new Regex(@"<tr>([\s\S]*?)</tr>", RegexOptions.IgnoreCase);
		private static readonly Regex g_rxCell = new Regex(@"<td>([\s\S]*?)</td>", RegexOptions.IgnoreCase);
		// https://downloads.sourceforge.net/keepass/KeePass-2.62-Icelandic-c.zip: version,
		// language and revision ("c": a newer translation for the same KeePass version)
		private static readonly Regex g_rxZip = new Regex(
			@"href=""(?<u>https://downloads\.sourceforge\.net/keepass/(?<f>KeePass-(?<v>2(?:\.\d+)+)-(?<n>[A-Za-z0-9_]+?)(?:-(?<r>[b-z]))?\.zip))""",
			RegexOptions.IgnoreCase);
		private static readonly Regex g_rxHref = new Regex(@"href=""(https://[^""]+)""", RegexOptions.IgnoreCase);
		private static readonly Regex g_rxTag = new Regex(@"<[^>]+>");
		private static readonly Regex g_rxFlag = new Regex(@"src=""images/(flag[A-Za-z0-9_]+\.(?:gif|png))""", RegexOptions.IgnoreCase);
		private static readonly Regex g_rxEnglishFlag = new Regex(
			@"src=""images/(flag[A-Za-z0-9_]+\.(?:gif|png))""[^>]*>\s*English\s*<", RegexOptions.IgnoreCase);

		/// <summary>Flag image file per language id (and "" for English), from the page.</summary>
		private static Dictionary<string, string> g_dFlags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		/// <summary>The table rows of translations.html: language | translators | 1.x | 2.x.</summary>
		internal static List<CatalogPlugin> Parse(string strHtml)
		{
			Dictionary<string, CatalogPlugin> d = new Dictionary<string, CatalogPlugin>(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, string> dFlags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (Match mRow in g_rxRow.Matches(strHtml ?? string.Empty))
			{
				MatchCollection mc = g_rxCell.Matches(mRow.Groups[1].Value);
				if (mc.Count != 4) continue;
				Match mFlag = g_rxFlag.Match(mc[0].Groups[1].Value);
				if (!mFlag.Success) continue;
				Match mZip = g_rxZip.Match(mc[3].Groups[1].Value);
				if (!mZip.Success) continue; // no translation for KeePass 2.x

				string n = mZip.Groups["n"].Value;
				CatalogPlugin cp = new CatalogPlugin();
				cp.Id = IdPrefix + n;
				cp.Title = HtmlText(mc[0].Groups[1].Value);
				// Revisions ("2.62-c") are ignored: the download is always the newest one
				cp.Version = mZip.Groups["v"].Value;
				cp.Download = mZip.Groups["u"].Value;
				cp.Authors.AddRange(Translators(mc[1].Groups[1].Value));
				Match mContact = g_rxHref.Match(mc[1].Groups[1].Value);
				cp.Website = (mContact.Success ? System.Net.WebUtility.HtmlDecode(mContact.Groups[1].Value) : PageUrl);
				if (string.IsNullOrEmpty(cp.Title)) cp.Title = n.Replace('_', ' ');
				d[n] = cp;
				dFlags[cp.Id] = mFlag.Groups[1].Value;
			}
			// English (KeePass' built-in language) has a row too, without download
			Match mEn = g_rxEnglishFlag.Match(strHtml ?? string.Empty);
			if (mEn.Success) dFlags[string.Empty] = mEn.Groups[1].Value;
			if (d.Count > 0) { lock (g_oSync) { g_dFlags = dFlags; } }
			return new List<CatalogPlugin>(d.Values);
		}

		// ---- flags (keepass.info/images/flag*.gif), cached in DataDirectory\flags ----

		private const string FlagUrlFmt = "https://keepass.info/images/{0}";

		private static string FlagDirectory
		{
			get { return Path.Combine(Settings.DataDirectory, "flags"); }
		}

		/// <summary>Flag file of a translation (null: English), or null if the page has none.</summary>
		private static string FlagFileOf(CatalogPlugin cp)
		{
			string strKey = ((cp != null) ? cp.Id : string.Empty), strFile;
			lock (g_oSync) { return (g_dFlags.TryGetValue(strKey, out strFile) ? strFile : null); }
		}

		/// <summary>Cached flag of a translation (null: English), or null if not cached yet.</summary>
		public static System.Drawing.Image GetFlag(CatalogPlugin cp)
		{
			string strFile = FlagFileOf(cp);
			if (strFile == null) return null;
			try
			{
				string p = Path.Combine(FlagDirectory, strFile);
				if (!File.Exists(p)) return null;
				using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(p)))
				using (System.Drawing.Image img = System.Drawing.Image.FromStream(ms))
				{
					return new System.Drawing.Bitmap(img); // independent of the stream
				}
			}
			catch (Exception) { return null; }
		}

		/// <summary>
		/// Downloads the flags that are not cached yet (also English); returns
		/// how many were added. Only small GIF/PNG files are accepted.
		/// </summary>
		public static int DownloadMissingFlags()
		{
			List<string> lFiles;
			lock (g_oSync) { lFiles = new List<string>(g_dFlags.Values); }
			int n = 0;
			foreach (string strFile in lFiles.Distinct(StringComparer.OrdinalIgnoreCase))
			{
				string p = Path.Combine(FlagDirectory, strFile);
				if (File.Exists(p)) continue;
				try
				{
					DownloadResult dl = Net.Download(string.Format(FlagUrlFmt, strFile), "image/*", 10000);
					byte[] pb = dl.Data;
					if ((pb == null) || (pb.Length < 8) || (pb.Length > 64 * 1024)) continue;
					bool bGif = ((pb[0] == 0x47) && (pb[1] == 0x49) && (pb[2] == 0x46) && (pb[3] == 0x38)); // "GIF8"
					bool bPng = ((pb[0] == 0x89) && (pb[1] == 0x50) && (pb[2] == 0x4E) && (pb[3] == 0x47)); // "\x89PNG"
					if (!bGif && !bPng) continue;
					System.IO.Directory.CreateDirectory(FlagDirectory);
					File.WriteAllBytes(p, pb);
					++n;
				}
				catch (Exception) { } // offline: the next time
			}
			return n;
		}

		private static string HtmlText(string strHtml)
		{
			string s = System.Net.WebUtility.HtmlDecode(g_rxTag.Replace(strHtml ?? string.Empty, " "));
			return string.Join(" ", s.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
		}

		/// <summary>"A (2.x), B (1.x)" -> "A"; translators without marker count for both.</summary>
		private static List<string> Translators(string strCell)
		{
			return HtmlText(strCell).Split(',').Select(s => s.Trim())
				.Where(s => !s.EndsWith("(1.x)", StringComparison.Ordinal))
				// "(2.x)", "(2.x & 1.x)": for 2.x as well; the marker is not shown
				.Select(s => Regex.Replace(s, @"\s*\((?:2\.x|2\.x & 1\.x|1\.x & 2\.x)\)$", string.Empty).Trim())
				.Where(s => s.Length > 0).ToList();
		}

		/// <summary>MD5 that SourceForge's file feed lists for a translation's ZIP file, or null.</summary>
		private static string GetPublishedMd5(CatalogPlugin cp)
		{
			string strZip = Path.GetFileName(new Uri(cp.Download).AbsolutePath);
			string strVer = cp.Version;
			string rss = Net.DownloadString(string.Format(FeedUrlFmt, Uri.EscapeDataString(strVer)));
			// <title><![CDATA[/Translations 2.x/2.62/KeePass-2.62-German.zip]]></title> ... <media:hash algo="md5">
			Match m = Regex.Match(rss, @"<title><!\[CDATA\[/Translations 2\.x/" + Regex.Escape(strVer) + "/" +
				Regex.Escape(strZip) + @"\]\]></title>(?:(?!</item>)[\s\S])*?<media:hash algo=""md5"">([0-9A-Fa-f]{32})</media:hash>",
				RegexOptions.IgnoreCase);
			return (m.Success ? m.Groups[1].Value.ToLowerInvariant() : null);
		}

		/// <summary>
		/// Installed translations, linked to their entries in lAvailable; an
		/// installed language without entry gets one without download.
		/// </summary>
		public static List<InstalledPlugin> Scan(List<CatalogPlugin> lAvailable)
		{
			List<InstalledPlugin> l = new List<InstalledPlugin>();
			string dir = Directory;
			if (!System.IO.Directory.Exists(dir)) return l;
			string[] vFiles;
			try { vFiles = System.IO.Directory.GetFiles(dir, "*.lngx"); }
			catch (Exception) { return l; }
			Array.Sort(vFiles, StringComparer.OrdinalIgnoreCase);

			foreach (string f in vFiles)
			{
				InstalledPlugin ip = new InstalledPlugin();
				ip.FilePath = f;
				string strBase = Path.GetFileNameWithoutExtension(f);
				ip.Name = strBase.Replace('_', ' ');
				Dictionary<string, string> dProps = ReadProperties(f);
				string s;
				if (dProps.TryGetValue("ApplicationVersion", out s)) ip.Version = s;
				if (dProps.TryGetValue("AuthorName", out s)) ip.Author = s;
				string strNative, strEnglish;
				dProps.TryGetValue("NameNative", out strNative);
				dProps.TryGetValue("NameEnglish", out strEnglish);
				if (!string.IsNullOrEmpty(strNative))
					ip.Description = strNative + ((!string.IsNullOrEmpty(strEnglish) &&
						!string.Equals(strNative, strEnglish, StringComparison.OrdinalIgnoreCase)) ?
						(" (" + strEnglish + ")") : string.Empty);

				string id = IdPrefix + strBase;
				CatalogPlugin cp = Catalog.FindById(lAvailable, id);
				if (cp == null)
				{
					// Not (or no longer) on keepass.info: listed, but without download
					cp = new CatalogPlugin();
					cp.Id = id;
					cp.Title = (!string.IsNullOrEmpty(strEnglish) ? strEnglish : ip.Name);
					if (!string.IsNullOrEmpty(ip.Author)) cp.Authors.Add(ip.Author);
					cp.Website = PageUrl;
					cp.Version = ip.Version;
					if (lAvailable != null) lAvailable.Add(cp);
				}
				ip.Catalog = cp;
				l.Add(ip);
			}
			return l;
		}

		private static readonly Regex g_rxProp = new Regex(
			@"<(ApplicationVersion|AuthorName|NameNative|NameEnglish)>([^<]*)</\1>");

		/// <summary>A few properties from the file's header (gzip-compressed XML, or plain XML).</summary>
		internal static Dictionary<string, string> ReadProperties(string strFile)
		{
			try { return ReadPropertiesFromBytes(File.ReadAllBytes(strFile)); }
			catch (Exception) { return new Dictionary<string, string>(StringComparer.Ordinal); }
		}
		private static string ReadText(byte[] pb)
		{
			byte[] pbText = Net.UnpackGzip(pb, "Translation is too large unpacked.");
			if (pbText == pb) return Encoding.UTF8.GetString(pb);
			using (StreamReader sr = new StreamReader(new MemoryStream(pbText), Encoding.UTF8))
			{
				return sr.ReadToEnd();
			}
		}

		/// <summary>
		/// Downloads a translation, checks it against the MD5 that SourceForge's
		/// feed lists (always required) and stages its .lngx for the Languages
		/// folder. Runs on a worker thread; throws on failure.
		/// </summary>
		public static PendingChange Stage(CatalogPlugin cp, InstalledPlugin ip, Func<string, bool> fConfirmInsecure)
		{
			string url = cp.Download;
			if (string.IsNullOrEmpty(url)) throw new InvalidOperationException(Str.NoDownload);
			string strFile = FileNameOf(cp);
			// MD5 from SourceForge's file feed (over HTTPS); enough to detect a
			// mirror delivering a different file (a .lngx holds only texts)
			string strExpected = GetPublishedMd5(cp);
			if (string.IsNullOrEmpty(strExpected)) throw new IOException(Str.LanguageNoHash);

			DownloadResult dl = Net.Download(url, null);
			if ((dl.Data == null) || (dl.Data.Length == 0)) throw new IOException(Str.EmptyDownload);

			HashResult hr = new HashResult();
			hr.Algorithm = "MD5";
			using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
				hr.Actual = BitConverter.ToString(md5.ComputeHash(dl.Data)).Replace("-", string.Empty).ToLowerInvariant();
			hr.Expected = strExpected;
			hr.Source = "sourceforge.net";
			hr.State = ((hr.Actual == hr.Expected) ? HashState.Verified : HashState.Mismatch);
			// No exceptions for translations: the published hash must match
			if (hr.State != HashState.Verified)
				throw new IOException(string.Format(Str.MismatchIntroFmt, cp.Title, hr.Source).Replace("SHA-256", hr.Algorithm) + "\r\n" +
					Str.Expected + ": " + hr.Expected + "\r\n" + Str.Actual + ": " + hr.Actual);

			if (dl.IsInsecure && ((fConfirmInsecure == null) || !fConfirmInsecure(Installer.InsecureQuestion(cp, dl, hr))))
				throw new OperationCanceledException(Str.InsecureCancelled);

			// The archive's one .lngx (at the top level), nothing else; saved
			// under the language's name (revisions such as "Icelandic-c" also
			// contain "Icelandic.lngx")
			byte[] pbLngx = null;
			using (MemoryStream ms = new MemoryStream(dl.Data))
			using (ZipArchive za = new ZipArchive(ms, ZipArchiveMode.Read))
			{
				foreach (ZipArchiveEntry e in za.Entries.Where(x => (x.FullName.IndexOfAny(new char[] { '/', '\\' }) < 0) &&
					x.FullName.EndsWith(".lngx", StringComparison.OrdinalIgnoreCase)))
				{
					if (pbLngx != null) { pbLngx = null; break; } // more than one: unclear which
					long lBudget = Net.MaxTextBytes;
					pbLngx = Net.ReadZipEntry(e, ref lBudget);
				}
			}
			if (pbLngx == null) throw new IOException(string.Format(Str.LanguageNotInArchiveFmt, strFile));
			string strCheck;
			if (!ReadPropertiesFromBytes(pbLngx).TryGetValue("ApplicationVersion", out strCheck))
				throw new IOException(string.Format(Str.LanguageNotInArchiveFmt, strFile));

			StagingArea sa = StagingArea.Create(Installer.SafeName(cp.Id) + "-" +
				DateTime.Now.ToString("yyyyMMddHHmmss"));
			string strHash;
			string src = sa.Write(strFile, pbLngx, out strHash);
			if (src == null) throw new IOException(string.Format(Str.LanguageNotInArchiveFmt, strFile));

			PendingChange pc = new PendingChange((ip != null) ? ChangeKind.Update : ChangeKind.Install, cp, ip);
			pc.Version = cp.Version;
			pc.Hash = hr;
			pc.SourceUrl = url;
			string dst = ((ip != null) ? ip.FilePath : Path.Combine(Directory, strFile));
			pc.AddCopy(src, dst, strHash);
			return pc;
		}

		/// <summary>Properties of a translation file; empty if it is none.</summary>
		private static Dictionary<string, string> ReadPropertiesFromBytes(byte[] pb)
		{
			Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
			try
			{
				string xml = ReadText(pb);
				int iEnd = xml.IndexOf("</Properties>", StringComparison.Ordinal);
				if (iEnd < 0) return d;
				foreach (Match m in g_rxProp.Matches(xml.Substring(0, iEnd)))
					d[m.Groups[1].Value] = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
			}
			catch (Exception) { }
			return d;
		}
		/// <summary>Removes an installed translation (only directly in the Languages folder).</summary>
		public static PendingChange CreateUninstall(InstalledPlugin ip)
		{
			if (!IsLanguage(ip) || !InstalledPlugin.PathEquals(Path.GetDirectoryName(ip.FilePath), Directory))
				throw new InvalidOperationException(Str.OutsidePluginsFolder);
			PendingChange pc = new PendingChange(ChangeKind.Uninstall, ip.Catalog, ip);
			pc.DeleteFiles.Add(ip.FilePath);
			return pc;
		}
	}
}

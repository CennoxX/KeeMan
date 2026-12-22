using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

using KeeMan.Infrastructure;

namespace KeeMan.Core
{
	/// <summary>
	/// Checks that a plugin's download comes from where the plugin's own entry
	/// on keepass.info/plugins.html points to. The addresses in the catalog
	/// come from the index, so a manipulated index could name any other place.
	/// </summary>
	internal static class Origin
	{
		public const string PageUrl = "https://keepass.info/plugins.html";

		private static readonly object g_oSync = new object();
		// Only kept in memory: other programs can change a file
		private static string g_strPage = null;
		private static string g_strPageETag = null;

		/// <summary>The current plugins page; throws if it cannot be read.</summary>
		public static string GetPage()
		{
			lock (g_oSync)
			{
				DownloadResult dl = Net.DownloadSecureIfChanged(PageUrl, null, g_strPageETag, 15000);
				if (!dl.NotModified)
				{
					g_strPage = Net.DecodeText(dl.Data);
					g_strPageETag = dl.ETag;
				}
				return g_strPage;
			}
		}

		private static readonly Regex g_rxEntry = new Regex(
			@"<table\s+class=""tablebox""\s+id=""([^""]+)""", RegexOptions.IgnoreCase);

		/// <summary>
		/// The HTML of a plugin's entry (including comments), or null. Forks and
		/// plugins of a list ("breachchk" + name) belong to the entry whose id
		/// theirs starts with.
		/// </summary>
		internal static string FindEntry(string strPage, string strId)
		{
			if (string.IsNullOrEmpty(strPage) || string.IsNullOrEmpty(strId)) return null;
			List<Match> l = g_rxEntry.Matches(strPage).Cast<Match>().ToList();
			int iBest = -1;
			for (int i = 0; i < l.Count; ++i)
			{
				string s = l[i].Groups[1].Value;
				if (strId.StartsWith(s, StringComparison.OrdinalIgnoreCase) &&
					((iBest < 0) || (s.Length > l[iBest].Groups[1].Length))) iBest = i;
			}
			if (iBest < 0) return null;
			int iEnd = ((iBest + 1 < l.Count) ? l[iBest + 1].Index : strPage.Length);
			return strPage.Substring(l[iBest].Index, iEnd - l[iBest].Index);
		}

		private static readonly Regex g_rxUrl = new Regex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);

		/// <summary>Does the plugin's entry name the place this address downloads from?</summary>
		internal static bool IsListed(string strPage, string strId, string strUrl)
		{
			Uri uri;
			string strEntry = FindEntry(strPage, strId);
			if ((strEntry == null) || !Uri.TryCreate(strUrl, UriKind.Absolute, out uri)) return false;

			string strKey = DownloadKey(uri);
			if (strKey == "keepass.info") return true;
			foreach (Match m in g_rxUrl.Matches(strEntry))
			{
				Uri u;
				if (!Uri.TryCreate(WebUtility.HtmlDecode(m.Value).TrimEnd('.', ',', ';', ')'), UriKind.Absolute, out u)) continue;
				if (u == uri) return true;
				if ((strKey != null) && LinkKeys(u).Contains(strKey)) return true;
			}
			return false;
		}

		// Hosts where anyone can publish files: the host alone says nothing
		private static readonly HashSet<string> g_hShared = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			"code.google.com", "codeproject.com", "docs.google.com", "drive.google.com", "gist.github.com",
			"gitlab.com", "launchpad.net", "sites.google.com", "web.archive.org"
		};

		private static bool IsShared(string strHost)
		{
			return (g_hShared.Contains(strHost) || Regex.IsMatch(strHost,
				@"(^|\.)(dropbox|getdropbox|dropboxusercontent|githubusercontent|sourceforge)\.(com|net|io)$"));
		}

		private static string HostOf(Uri u)
		{
			string h = u.Host.ToLowerInvariant();
			return (h.StartsWith("www.", StringComparison.Ordinal) ? h.Substring(4) : h);
		}

		private static string[] SegmentsOf(Uri u)
		{
			return u.AbsolutePath.ToLowerInvariant().Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
		}

		private static string RepoKeyOf(string strHost, string strOwner, string strRepo)
		{
			if (strRepo.EndsWith(".git", StringComparison.Ordinal)) strRepo = strRepo.Substring(0, strRepo.Length - 4);
			return strHost + "/" + strOwner + "/" + strRepo;
		}

		/// <summary>
		/// The place a download comes from: "github.com/owner/repo",
		/// "sourceforge.net/project" or the host; null if it cannot be told.
		/// Below a repository's address there are also files of others (issue
		/// attachments, commits of forks), so only the forms that need the
		/// owner's rights count.
		/// </summary>
		private static string DownloadKey(Uri uri)
		{
			if (!uri.IsDefaultPort) return null;
			string h = HostOf(uri);
			string[] v = SegmentsOf(uri);
			// Encoded separators or dots: the server may read another path
			if (v.Any(s => Regex.IsMatch(s, @"%2e|%2f|%5c|%25") || (s == ".."))) return null;

			switch (h)
			{
				case "github.com":
				case "codeberg.org":
					if ((v.Length >= 6) && (v[2] == "releases") && ((v[3] == "download") ||
						((v[3] == "latest") && (v[4] == "download")))) return RepoKeyOf(h, v[0], v[1]);
					return null;
				case "raw.githubusercontent.com":
					int i = (((v.Length >= 5) && (v[2] == "refs") && (v[3] == "heads")) ? 4 : 2);
					if ((v.Length >= i + 2) && ((v[i] == "main") || (v[i] == "master")))
						return RepoKeyOf("github.com", v[0], v[1]);
					return null;
				case "bitbucket.org":
					if ((v.Length >= 4) && (v[2] == "downloads")) return RepoKeyOf(h, v[0], v[1]);
					return null;
				case "sourceforge.net":
					if ((v.Length >= 4) && (v[0] == "projects") && (v[2] == "files")) return h + "/" + v[1];
					return null;
			}
			return (IsShared(h) ? null : h);
		}

		/// <summary>The places an address in an entry stands for.</summary>
		private static IEnumerable<string> LinkKeys(Uri uri)
		{
			string h = HostOf(uri);
			string[] v = SegmentsOf(uri);
			if (h.EndsWith(".github.io", StringComparison.Ordinal))
			{
				yield return h;
				if (v.Length >= 1) yield return RepoKeyOf("github.com", h.Substring(0, h.Length - 10), v[0]);
			}
			else if ((h == "github.com") || (h == "raw.githubusercontent.com"))
			{
				if (v.Length >= 2) yield return RepoKeyOf("github.com", v[0], v[1]);
			}
			else if ((h == "codeberg.org") || (h == "bitbucket.org"))
			{
				if (v.Length >= 2) yield return RepoKeyOf(h, v[0], v[1]);
			}
			else if ((h == "sourceforge.net") || (h == "downloads.sourceforge.net"))
			{
				if ((v.Length >= 2) && ((v[0] == "projects") || (v[0] == "project") || (v[0] == "p")))
					yield return "sourceforge.net/" + v[1];
			}
			else if (Regex.IsMatch(h, @"^[^.]+\.sourceforge\.(net|io)$"))
				yield return "sourceforge.net/" + h.Substring(0, h.IndexOf('.'));
			else if (!IsShared(h)) yield return h;
		}
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

using KeeMan.Integration;

namespace KeeMan.Infrastructure
{
	internal static class Net
	{
		/// <summary>User agent with KeeMan's version, e.g. "KeeMan/1.2.0 (KeePass update manager)".</summary>
		public static readonly string UserAgent = "KeeMan/" + typeof(Net).Assembly.GetName().Version.ToString(3) +
			" (KeePass update manager)";
		private const int MaxBytes = 100 * 1024 * 1024;
		/// <summary>Most bytes all files of one archive may have unpacked.</summary>
		internal const long MaxUnpackedBytes = 256L * 1024 * 1024;
		/// <summary>Most bytes an unpacked text file (version file, translation) may have.</summary>
		internal const long MaxTextBytes = 16L * 1024 * 1024;

		static Net()
		{
			try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
			catch (Exception) { }
			try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } // TLS 1.3
			catch (Exception) { }
		}

		/// <summary>Opens a web address in the browser. Not via KeePass'
		/// WinUtil.OpenUrl: it fills in placeholders ({REF:...}, {CLIPBOARD},
		/// {CMD:...}, %VAR%, ...) from the open database first.</summary>
		public static void OpenWebUrl(string url)
		{
			Uri uri;
			if (string.IsNullOrEmpty(url) || (url.IndexOfAny(new char[] { '{', '}' }) >= 0)) return;
			if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return;
			if ((uri.Scheme != Uri.UriSchemeHttp) && (uri.Scheme != Uri.UriSchemeHttps)) return;
			try { System.Diagnostics.Process.Start(uri.AbsoluteUri); }
			catch (Exception) { }
		}

		/// <summary>Text of an https:// address; throws if a redirect went over
		/// http:// (see <see cref="DownloadSecure"/>).</summary>
		public static string DownloadString(string url)
		{
			return DecodeText(DownloadSecure(url, null).Data);
		}

		/// <summary>
		/// Download only over HTTPS, also after redirects; an unencrypted step
		/// throws a WebException. For what a download is checked against
		/// (hashes, catalog, feeds): a network attacker must not supply it.
		/// </summary>
		public static DownloadResult DownloadSecure(string url, string accept, int nTimeoutMs = 60000)
		{
			return DownloadSecureIfChanged(url, accept, null, nTimeoutMs);
		}

		/// <summary>
		/// Like <see cref="DownloadSecure"/>, but with the ETag of a cached copy
		/// (or null): if the content did not change, the server answers 304
		/// and the result has <see cref="DownloadResult.NotModified"/> set.
		/// </summary>
		public static DownloadResult DownloadSecureIfChanged(string url, string accept, string strETag, int nTimeoutMs = 60000)
		{
			DownloadResult r = Download(url, accept, nTimeoutMs, strETag);
			if (r.IsInsecure) throw new WebException("Unencrypted redirect: " + r.InsecureUris[0]);
			return r;
		}

		public static string DecodeText(byte[] pb)
		{
			if (pb == null) return null;
			int o = 0;
			if ((pb.Length >= 3) && (pb[0] == 0xEF) && (pb[1] == 0xBB) && (pb[2] == 0xBF)) o = 3;
			return Encoding.UTF8.GetString(pb, o, pb.Length - o);
		}

		public static DownloadResult Download(string url, string accept)
		{
			return Download(url, accept, 60000);
		}

		public static DownloadResult Download(string url, string accept, int nTimeoutMs)
		{
			return Download(url, accept, nTimeoutMs, null);
		}

		private static DownloadResult Download(string url, string accept, int nTimeoutMs, string strETag)
		{
			if (!BuildInfo.Debug) return DownloadPriv(url, accept, nTimeoutMs, strETag);
			// Debug builds: duration and outcome of every download (net.log)
			System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
			try
			{
				DownloadResult r = DownloadPriv(url, accept, nTimeoutMs, strETag);
				KeeMan.Install.Restarter.DebugLog("net.log", sw.ElapsedMilliseconds + " ms " +
					(r.NotModified ? "304" : (((r.Data != null) ? r.Data.Length : 0) + " B")) + " " + url);
				return r;
			}
			catch (Exception ex)
			{
				KeeMan.Install.Restarter.DebugLog("net.log", sw.ElapsedMilliseconds + " ms FAILED " + url + ": " + ex.Message);
				throw;
			}
		}

		private static DownloadResult DownloadPriv(string url, string accept, int nTimeoutMs, string strETag)
		{
			if (string.IsNullOrEmpty(url)) throw new ArgumentNullException("url");
			List<Uri> lInsecure = new List<Uri>();

			// Redirects are followed manually, so that the IPv6 check below
			// also applies to every redirect target (CDNs, mirrors).
			Uri uri = new Uri(url);
			for (int nRedirects = 0; ; ++nRedirects)
			{
				HttpWebRequest req = (HttpWebRequest)WebRequest.Create(uri);
				req.UserAgent = UserAgent;
				req.AllowAutoRedirect = false;
				req.Timeout = nTimeoutMs;
				req.ReadWriteTimeout = nTimeoutMs;
				if (uri.Scheme == Uri.UriSchemeHttp) lInsecure.Add(uri);
				req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
				if (!string.IsNullOrEmpty(accept)) req.Accept = accept;
				// Apache (keepass.info) marks the ETag of compressed content with
				// "-gzip", but does not recognize it with that suffix
				if (!string.IsNullOrEmpty(strETag)) req.Headers[HttpRequestHeader.IfNoneMatch] = strETag.Replace("-gzip\"", "\"");
				System.Diagnostics.Stopwatch swSetup = System.Diagnostics.Stopwatch.StartNew();
				SetProxy(req);
				ApplyIPv6Workaround(req, uri);
				if (BuildInfo.Debug && (swSetup.ElapsedMilliseconds > 100))
					KeeMan.Install.Restarter.DebugLog("net.log", swSetup.ElapsedMilliseconds + " ms proxy/IPv6 setup for " + uri.Host);

				HttpWebResponse resp = (HttpWebResponse)req.GetResponse();
				int code = (int)resp.StatusCode;
				if ((code == 304) && !string.IsNullOrEmpty(strETag))
				{
					resp.Close();
					DownloadResult rNm = new DownloadResult();
					rNm.FinalUri = uri;
					rNm.ETag = strETag;
					rNm.NotModified = true;
					rNm.InsecureUris.AddRange(lInsecure);
					return rNm;
				}
				if ((code == 301) || (code == 302) || (code == 303) || (code == 307) || (code == 308))
				{
					string loc = resp.Headers["Location"];
					resp.Close();
					if (string.IsNullOrEmpty(loc)) throw new WebException("Redirect without location.");
					if (nRedirects >= 20) throw new WebException("Too many redirects.");
					uri = new Uri(uri, loc);
					continue;
				}
				DownloadResult r = ReadResponse(resp);
				r.InsecureUris.AddRange(lInsecure);
				return r;
			}
		}

		/// <summary>
		/// The proxy set in KeePass' options (Tools > Options > Advanced > Proxy),
		/// with its credentials, as KeePass uses it for its own web access. If
		/// that cannot be read: the system's proxy with the user's credentials.
		/// </summary>
		private static void SetProxy(HttpWebRequest req)
		{
			try
			{
				IWebProxy prx;
				if (KpReflection.GetWebProxy(out prx)) { req.Proxy = prx; return; }
				if (req.Proxy != null) req.Proxy.Credentials = CredentialCache.DefaultCredentials;
			}
			catch (Exception) { }
		}

		// ---- IPv6 fallback ----
		// Some networks resolve IPv6 addresses but cannot reach them. Browsers
		// then fall back to IPv4 quickly; HttpWebRequest instead tries each IPv6
		// address until the request times out. If a short IPv6 probe fails and
		// the host has IPv4 addresses, IPv6 is skipped for that host.

		private static volatile bool g_bIPv6Broken = false;

		private static readonly Dictionary<string, bool> g_dAvoidIPv6 =
			new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

		private static void ApplyIPv6Workaround(HttpWebRequest req, Uri uri)
		{
			try
			{
				if (req.Proxy != null && !req.Proxy.IsBypassed(uri)) return; // proxy connects for us
			}
			catch (Exception) { }
			if (!AvoidIPv6(uri.Host, uri.Port)) return;
			req.ServicePoint.BindIPEndPointDelegate = BindWithoutIPv6;
		}

		private static IPEndPoint BindWithoutIPv6(ServicePoint sp, IPEndPoint remote, int retryCount)
		{
			// Throwing makes HttpWebRequest skip this address immediately and try
			// the next one (returning null would still connect via IPv6).
			if (remote.AddressFamily == AddressFamily.InterNetworkV6)
				throw new InvalidOperationException("IPv6 is not reachable.");
			return null;
		}

		internal static bool AvoidIPv6(string host, int port)
		{
			lock (g_dAvoidIPv6)
			{
				bool b;
				if (g_dAvoidIPv6.TryGetValue(host, out b)) return b;
			}

			bool bAvoid = false;
			try
			{
				IPAddress[] addrs = Dns.GetHostAddresses(host);
				IPAddress v6 = null;
				bool bHasV4 = false;
				foreach (IPAddress a in addrs)
				{
					if (a.AddressFamily == AddressFamily.InterNetwork) bHasV4 = true;
					else if ((a.AddressFamily == AddressFamily.InterNetworkV6) && (v6 == null)) v6 = a;
				}
				if ((v6 != null) && bHasV4)
				{
					// One failed probe means IPv6 is broken in this network: don't
					// spend another 2 s on every further host.
					if (g_bIPv6Broken) bAvoid = true;
					else
					{
						bAvoid = !CanConnect(v6, port, 2000);
						if (bAvoid) g_bIPv6Broken = true;
					}
				}
			}
			catch (Exception) { }

			lock (g_dAvoidIPv6) { g_dAvoidIPv6[host] = bAvoid; }
			return bAvoid;
		}

		private static bool CanConnect(IPAddress addr, int port, int msTimeout)
		{
			try
			{
				using (Socket s = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
				{
					IAsyncResult ar = s.BeginConnect(addr, port, null, null);
					if (!ar.AsyncWaitHandle.WaitOne(msTimeout)) return false;
					s.EndConnect(ar);
					return s.Connected;
				}
			}
			catch (Exception) { return false; }
		}

		private static DownloadResult ReadResponse(HttpWebResponse resp)
		{
			using (resp)
			{
				DownloadResult r = new DownloadResult();
				r.FinalUri = resp.ResponseUri;
				r.ContentType = resp.ContentType;
				r.ETag = resp.Headers[HttpResponseHeader.ETag];
				r.FileName = GetFileName(resp.Headers["Content-Disposition"], resp.ResponseUri);

				using (Stream s = resp.GetResponseStream())
				{
					r.Data = ReadLimited(s, MaxBytes, "Download is too large.");
				}
				return r;
			}
		}

		/// <summary>Reads a stream to its end, but at most lMax bytes (e.g. against
		/// decompression bombs); more throws an IOException.</summary>
		internal static byte[] ReadLimited(Stream s, long lMax, string strTooLarge)
		{
			using (MemoryStream ms = new MemoryStream())
			{
				byte[] buf = new byte[65536];
				int n;
				while ((n = s.Read(buf, 0, buf.Length)) > 0)
				{
					if (ms.Length + n > lMax) throw new IOException(strTooLarge);
					ms.Write(buf, 0, n);
				}
				return ms.ToArray();
			}
		}

		/// <summary>Unpacks gzip-compressed data (at most <see cref="MaxTextBytes"/>,
		/// more throws an IOException); other data is returned unchanged.</summary>
		internal static byte[] UnpackGzip(byte[] pb, string strTooLarge)
		{
			if ((pb == null) || (pb.Length <= 2) || (pb[0] != 0x1F) || (pb[1] != 0x8B)) return pb;
			using (MemoryStream ms = new MemoryStream(pb))
			using (System.IO.Compression.GZipStream gz = new System.IO.Compression.GZipStream(ms,
				System.IO.Compression.CompressionMode.Decompress))
			{
				return ReadLimited(gz, MaxTextBytes, strTooLarge);
			}
		}

		/// <summary>Unpacks a zip entry; lBudget is what the whole archive may still
		/// have unpacked and shrinks by the entry's size.</summary>
		internal static byte[] ReadZipEntry(System.IO.Compression.ZipArchiveEntry e, ref long lBudget)
		{
			byte[] pb;
			using (Stream s = e.Open())
			{
				pb = ReadLimited(s, lBudget, "Archive is too large unpacked.");
			}
			lBudget -= pb.Length;
			return pb;
		}

		private static readonly Regex g_rxCdStar = new Regex(@"filename\*\s*=\s*(?:UTF-8|utf-8)''([^;]+)",
			RegexOptions.IgnoreCase);
		private static readonly Regex g_rxCd = new Regex(@"filename\s*=\s*""?([^"";]+)""?",
			RegexOptions.IgnoreCase);

		internal static string GetFileName(string contentDisposition, Uri u)
		{
			string fn = null;
			if (!string.IsNullOrEmpty(contentDisposition))
			{
				Match m = g_rxCdStar.Match(contentDisposition);
				if (m.Success) fn = Uri.UnescapeDataString(m.Groups[1].Value.Trim());
				else
				{
					m = g_rxCd.Match(contentDisposition);
					if (m.Success) fn = m.Groups[1].Value.Trim();
				}
			}
			if (string.IsNullOrEmpty(fn) && (u != null))
			{
				string p = u.AbsolutePath;
				int i = p.LastIndexOf('/');
				fn = Uri.UnescapeDataString((i >= 0) ? p.Substring(i + 1) : p);
			}
			if (string.IsNullOrEmpty(fn)) return null;

			fn = Path.GetFileName(fn.Replace('/', '\\')); // no paths from servers
			foreach (char c in Path.GetInvalidFileNameChars()) fn = fn.Replace(c, '_');
			return fn;
		}
	}
}

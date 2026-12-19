using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

using Microsoft.Win32;

using KeePass.UI;
using KeePassLib.Interfaces;
using KeePassLib.Utility;

using KeeMan.Infrastructure;
using KeeMan.Install;
using KeeMan.Integration;

namespace KeeMan.Core
{
	internal enum KeePassInstallKind
	{
		/// <summary>Installed with the official setup (Inno Setup) into this folder.</summary>
		Installer,
		/// <summary>Installed from the MSI package: not updated automatically.</summary>
		Msi,
		/// <summary>Portable copy (ZIP package).</summary>
		Portable
	}

	/// <summary>
	/// Updates KeePass itself (from KeePass' own update check). Safety:
	///  - the version comes from KeePass' update check (its signed version file),
	///  - the file is downloaded via HTTPS only (an unencrypted redirect cancels),
	///  - its SHA-256 must match keepass.info/integrity.html (always fetched
	///    fresh; no hash or a different one cancels, without "continue anyway"),
	///  - it must carry a valid Authenticode signature by the signer of the
	///    running KeePass.exe (Dominik Reichl),
	///  - portable: the KeePass.exe in the ZIP must have the expected version.
	/// The change is applied by the restart helper after KeePass has exited:
	/// the setup runs silently (copied into an administrators-only folder and
	/// checked again first), or the files of the portable copy are replaced
	/// (never Plugins, Languages or the configuration).
	/// </summary>
	internal static class KeePassUpdater
	{
		public const string IntegrityUrl = "https://keepass.info/integrity.html";
		public const string DownloadPageUrl = "https://keepass.info/download.html";
		private const string DownloadUrlFmt = "https://sourceforge.net/projects/keepass/files/KeePass%202.x/{0}/{1}/download";
		internal const string Id = "keepass:self";

		private static string KeePassDirectory
		{
			get { return Installed.KeePassDirectory; }
		}

		public static bool IsKeePassUpdate(PendingChange pc)
		{
			return ((pc != null) && (pc.Catalog != null) && (pc.Catalog.Id == Id));
		}

		/// <summary>Version of the running KeePass (4 x 16 bits).</summary>
		public static ulong RunningVersion
		{
			get
			{
				// The KeePass assembly's version (as PwDefines.FileVersion64, which is not public)
				Version v = typeof(KeePass.Program).Assembly.GetName().Version;
				return (((ulong)(ushort)Math.Max(0, v.Major) << 48) | ((ulong)(ushort)Math.Max(0, v.Minor) << 32) |
					((ulong)(ushort)Math.Max(0, v.Build) << 16) | (ulong)(ushort)Math.Max(0, v.Revision));
			}
		}

		/// <summary>"2.63", "2.61.1": as KeePass names its files.</summary>
		public static string VersionText(ulong uVersion)
		{
			return StrUtil.VersionToString(uVersion);
		}

		// ------------------------------------------------------------ detection

		/// <summary>How the running KeePass was installed.</summary>
		public static KeePassInstallKind DetectInstallKind()
		{
			return DetectInstallKind(KeePassDirectory);
		}

		internal static KeePassInstallKind DetectInstallKind(string strDir)
		{
			bool bPerMachine;
			return DetectInstallKind(strDir, out bPerMachine);
		}

		private static readonly RegistryKey[] g_vUninstallRoots = new RegistryKey[] {
			Registry.LocalMachine, Registry.CurrentUser };
		private static readonly string[] g_vUninstallKeys = new string[] {
			@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
			@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };

		/// <param name="bPerMachine">Installed for all users (setup entry in
		/// HKLM): its setup then always runs as administrator.</param>
		internal static KeePassInstallKind DetectInstallKind(string strDir, out bool bPerMachine)
		{
			bPerMachine = false;
			string strNorm = NormDir(strDir);
			// Official setup (Inno Setup): its uninstall entry points to this
			// folder, and the uninstaller is there
			foreach (RegistryKey kRoot in g_vUninstallRoots)
			{
				foreach (string strBase in g_vUninstallKeys)
				{
					try
					{
						using (RegistryKey k = kRoot.OpenSubKey(strBase + @"\KeePassPasswordSafe2_is1"))
						{
							if (k == null) continue;
							string strApp = Convert.ToString(k.GetValue("Inno Setup: App Path"));
							if (string.IsNullOrEmpty(strApp)) strApp = Convert.ToString(k.GetValue("InstallLocation"));
							if ((NormDir(strApp) == strNorm) && File.Exists(Path.Combine(strDir, "unins000.exe")))
							{
								bPerMachine = (kRoot == Registry.LocalMachine);
								return KeePassInstallKind.Installer;
							}
						}
					}
					catch (Exception) { }
				}
			}
			if (IsMsiInstall(strNorm)) return KeePassInstallKind.Msi;
			return KeePassInstallKind.Portable;
		}

		private static bool IsMsiInstall(string strNormDir)
		{
			foreach (RegistryKey kRoot in g_vUninstallRoots)
			{
				foreach (string strBase in g_vUninstallKeys)
				{
					try
					{
						using (RegistryKey k = kRoot.OpenSubKey(strBase))
						{
							if (k == null) continue;
							foreach (string strSub in k.GetSubKeyNames())
							{
								using (RegistryKey ks = k.OpenSubKey(strSub))
								{
									if (ks == null) continue;
									if (Convert.ToInt32(ks.GetValue("WindowsInstaller", 0)) != 1) continue;
									string strName = Convert.ToString(ks.GetValue("DisplayName"));
									if ((strName == null) || !strName.StartsWith("KeePass", StringComparison.OrdinalIgnoreCase)) continue;
									string strLoc = Convert.ToString(ks.GetValue("InstallLocation"));
									// MSI entries do not always store the folder: then a KeePass
									// MSI entry together with no setup uninstaller counts
									if (string.IsNullOrEmpty(strLoc) || (NormDir(strLoc) == strNormDir)) return true;
								}
							}
						}
					}
					catch (Exception) { }
				}
			}
			return false;
		}

		private static string NormDir(string s)
		{
			if (string.IsNullOrEmpty(s)) return string.Empty;
			try { return Path.GetFullPath(s.Trim().Trim('"')).TrimEnd('\\').ToLowerInvariant(); }
			catch (Exception) { return s.Trim().TrimEnd('\\').ToLowerInvariant(); }
		}

		// ------------------------------------------------------------ signature

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		private struct WINTRUST_FILE_INFO
		{
			public uint cbStruct;
			[MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
			public IntPtr hFile;
			public IntPtr pgKnownSubject;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct WINTRUST_DATA
		{
			public uint cbStruct;
			public IntPtr pPolicyCallbackData;
			public IntPtr pSIPClientData;
			public uint dwUIChoice;
			public uint fdwRevocationChecks;
			public uint dwUnionChoice;
			public IntPtr pFile;
			public uint dwStateAction;
			public IntPtr hWVTStateData;
			public IntPtr pwszURLReference;
			public uint dwProvFlags;
			public uint dwUIContext;
			public IntPtr pSignatureSettings;
		}

		[DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
		private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

		/// <summary>
		/// Subject of the certificate that validly signed the file
		/// (Authenticode, trusted root), or null if not validly signed.
		/// </summary>
		internal static string GetValidSigner(string strFile)
		{
			if (!File.Exists(strFile)) return null;
			IntPtr pFile = IntPtr.Zero;
			try
			{
				WINTRUST_FILE_INFO fi = new WINTRUST_FILE_INFO();
				fi.cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO));
				fi.pcwszFilePath = strFile;
				pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
				Marshal.StructureToPtr(fi, pFile, false);

				WINTRUST_DATA wd = new WINTRUST_DATA();
				wd.cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA));
				wd.dwUIChoice = 2; // WTD_UI_NONE
				wd.fdwRevocationChecks = 0; // WTD_REVOKE_NONE (works offline; the hash is the main anchor)
				wd.dwUnionChoice = 1; // WTD_CHOICE_FILE
				wd.pFile = pFile;
				wd.dwStateAction = 0;
				wd.dwProvFlags = 0x1000; // WTD_CACHE_ONLY_URL_RETRIEVAL
				Guid g = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
				int r = WinVerifyTrust(new IntPtr(-1), ref g, ref wd); // INVALID_HANDLE_VALUE: no UI
				Marshal.DestroyStructure(pFile, typeof(WINTRUST_FILE_INFO));
				if (r != 0) return null;

				X509Certificate c = X509Certificate.CreateFromSignedFile(strFile);
				return ((c != null) ? c.Subject : null);
			}
			catch (Exception) { return null; }
			finally { if (pFile != IntPtr.Zero) Marshal.FreeHGlobal(pFile); }
		}

		/// <summary>
		/// Thumbprint of the root certificate of the file's signer chain, or null.
		/// The chain is built with the certificates embedded in the signature
		/// (offline); the root must be trusted on this computer. Expired
		/// certificates are allowed: WinVerifyTrust has checked the time
		/// (timestamp) already.
		/// </summary>
		internal static string GetSignerRoot(string strFile)
		{
			try
			{
				using (X509Certificate2 c = new X509Certificate2(X509Certificate.CreateFromSignedFile(strFile)))
				using (X509Chain ch = new X509Chain())
				{
					X509Certificate2Collection col = new X509Certificate2Collection();
					col.Import(strFile);
					ch.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
					ch.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid |
						X509VerificationFlags.IgnoreCtlNotTimeValid;
					ch.ChainPolicy.ExtraStore.AddRange(col);
					if (!ch.Build(c)) return null;
					X509Certificate2 r = ch.ChainElements[ch.ChainElements.Count - 1].Certificate;
					if (r.Subject != r.Issuer) return null;
					return r.Thumbprint.ToUpperInvariant();
				}
			}
			catch (Exception) { return null; }
		}

		// Publisher of KeePass and the root of its chain (Certum Trusted Network
		// CA 2): the reference if the running KeePass.exe is not validly signed
		// (self-built). Apply.ps1 has the same values.
		internal const string KnownSigner = "CN=\"Open Source Developer, Dominik Reichl\", O=Open Source Developer, " +
			"L=Metzingen, S=Baden-Württemberg, C=DE";
		internal const string KnownSignerRoot = "D3DD483E2BBF4C05E8AF10F5FA7626CFD3DC3092";

		/// <summary>
		/// Is the file validly signed by the publisher of the running KeePass.exe:
		/// the same subject and a chain to the same root certificate (a certificate
		/// with the same name from another certification authority does not count;
		/// a renewed certificate of the publisher does). For a running KeePass.exe
		/// that is not validly signed, the publisher of KeePass is the reference.
		/// </summary>
		internal static bool IsTrustedSigner(string strFile)
		{
			string strSubject, strRoot, strRefSubject, strRefRoot;
			if (!TryGetSigner(strFile, out strSubject, out strRoot)) return false;
			if (!TryGetSigner(Path.Combine(KeePassDirectory, "KeePass.exe"), out strRefSubject, out strRefRoot))
			{
				strRefSubject = KnownSigner;
				strRefRoot = KnownSignerRoot;
			}
			return ((strSubject == strRefSubject) && (strRoot == strRefRoot));
		}

		/// <summary>Valid signer and root of its chain; false if either is missing.</summary>
		private static bool TryGetSigner(string strFile, out string strSubject, out string strRoot)
		{
			strSubject = GetValidSigner(strFile);
			strRoot = ((strSubject != null) ? GetSignerRoot(strFile) : null);
			return (!string.IsNullOrEmpty(strSubject) && !string.IsNullOrEmpty(strRoot));
		}

		// ------------------------------------------------------------ download

		/// <summary>SHA-256 of a KeePass file from keepass.info/integrity.html (fetched now).</summary>
		internal static string GetPublishedSha256(string strFileName)
		{
			// Always fetched now (throws when offline: no cached hash), and only
			// over HTTPS: it is what the download is checked against
			DownloadResult r = Net.Download(IntegrityUrl, null);
			if (r.IsInsecure) return null;
			Dictionary<string, string> d = Integrity.ParseKeePassInfo(Net.DecodeText(r.Data));
			string h;
			if (!d.TryGetValue(strFileName, out h) || (h == null) || (h.Length != 64)) return null;
			return h;
		}

		/// <summary>
		/// Downloads, verifies and stages the update to the given version.
		/// Runs on a worker thread; throws (with a message for the user) if
		/// anything is wrong. fStatus gets progress texts (may be null).
		/// </summary>
		public static PendingChange Stage(ulong uVersion, KeePassInstallKind kind, Action<string> fStatus)
		{
			if (kind == KeePassInstallKind.Msi) throw new InvalidOperationException(Str.KpUpdateMsi);
			if (uVersion <= RunningVersion) throw new InvalidOperationException(string.Format(Str.KpUpdateNotNewerFmt, VersionText(uVersion)));
			return StageCore(uVersion, kind, fStatus);
		}

		/// <summary>Stage without the "newer than running" check (tests).</summary>
		internal static PendingChange StageCore(ulong uVersion, KeePassInstallKind kind, Action<string> fStatus)
		{
			if (kind == KeePassInstallKind.Msi) throw new InvalidOperationException(Str.KpUpdateMsi);
			string v = VersionText(uVersion);
			if (!Regex.IsMatch(v, @"^2(\.\d+)+$")) throw new InvalidOperationException(string.Format(Str.KpUpdateNotNewerFmt, v));
			bool bSetup = (kind == KeePassInstallKind.Installer);
			string strFile = (bSetup ? ("KeePass-" + v + "-Setup.exe") : ("KeePass-" + v + ".zip"));

			if (fStatus != null) fStatus(string.Format(Str.KpUpdateDownloadingFmt, strFile));
			string strExpected = GetPublishedSha256(strFile);
			if (strExpected == null) throw new InvalidOperationException(string.Format(Str.KpUpdateNoHashFmt, strFile));

			DownloadResult dl = Net.Download(string.Format(DownloadUrlFmt, v, strFile), null, 300000);
			if (dl.IsInsecure)
				throw new InvalidOperationException(Str.KpUpdateInsecure);
			if (fStatus != null) fStatus(Str.KpUpdateVerifying);
			string strActual = Integrity.Sha256Hex(dl.Data);
			if (!string.Equals(strActual, strExpected, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException(string.Format(Str.KpUpdateHashMismatchFmt, strFile));

			// Fresh staging folder for this version
			StagingArea sa = StagingArea.Create("KeePass-" + v);

			CatalogPlugin cp = new CatalogPlugin();
			cp.Id = Id;
			cp.Title = "KeePass";
			cp.Version = v;
			cp.Website = DownloadPageUrl;
			PendingChange pc = new PendingChange(ChangeKind.Update, cp, null);
			pc.Version = v;
			pc.SourceUrl = string.Format(DownloadUrlFmt, v, strFile);
			pc.Hash = new HashResult();
			pc.Hash.State = HashState.Verified;
			pc.Hash.Actual = strActual;
			pc.Hash.Expected = strExpected;
			pc.Hash.Source = "keepass.info";

			if (bSetup)
			{
				string strWritten;
				string strSetup = sa.Write(strFile, dl.Data, out strWritten);
				string strSigner = GetValidSigner(strSetup);
				if (!IsTrustedSigner(strSetup)) throw new InvalidOperationException(string.Format(Str.KpUpdateBadSignatureFmt, strFile));
				pc.Setup = new SetupRun(strSetup, strActual, strSigner);
				// Installed for all users: always through the administrator
				// prompt (also if its folder happens to be writable). A per-user
				// installation is updated as this user (as administrator the setup
				// would install into the administrator's profile).
				bool bPerMachine;
				DetectInstallKind(KeePassDirectory, out bPerMachine);
				pc.Setup.Elevate = bPerMachine;
			}
			else StagePortable(pc, dl.Data, sa, uVersion);
			return pc;
		}

		/// <summary>
		/// The files of the ZIP package, each to its place in the KeePass
		/// folder. Never Plugins, Languages or configuration files.
		/// </summary>
		private static void StagePortable(PendingChange pc, byte[] pbZip, StagingArea sa, ulong uVersion)
		{
			string strKpDir = Path.GetFullPath(KeePassDirectory).TrimEnd('\\') + "\\";
			string strExe = null;
			using (MemoryStream ms = new MemoryStream(pbZip))
			using (ZipArchive za = new ZipArchive(ms, ZipArchiveMode.Read))
			{
				long lBudget = Net.MaxUnpackedBytes;
				foreach (ZipArchiveEntry e in za.Entries)
				{
					string strRel = e.FullName.Replace('/', '\\');
					if (strRel.EndsWith("\\")) continue; // folder
					if (!IsAllowedPortablePath(strRel)) continue;
					string strTarget = Path.GetFullPath(Path.Combine(strKpDir, strRel));
					if (!strTarget.StartsWith(strKpDir, StringComparison.OrdinalIgnoreCase)) continue;

					string strHash;
					string strSrc = sa.Write(Path.Combine("files", strRel), Net.ReadZipEntry(e, ref lBudget), out strHash);
					if (strSrc == null) continue;
					pc.AddCopy(strSrc, strTarget, strHash);
					if (string.Equals(strRel, "KeePass.exe", StringComparison.OrdinalIgnoreCase)) strExe = strSrc;
				}
			}
			pc.KeePassFiles = true;

			// The program in the package: signed like the running one, expected version
			string strName = "KeePass-" + VersionText(uVersion) + ".zip";
			if (strExe == null) throw new InvalidOperationException(string.Format(Str.KpUpdateVersionMismatchFmt, strName, VersionText(uVersion)));
			if (!IsTrustedSigner(strExe)) throw new InvalidOperationException(string.Format(Str.KpUpdateBadSignatureFmt, strName));
			FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(strExe);
			ulong uExe = StrUtil.ParseVersion(fvi.FileVersion ?? string.Empty);
			if (uExe != uVersion) throw new InvalidOperationException(string.Format(Str.KpUpdateVersionMismatchFmt, strName, VersionText(uVersion)));
		}

		/// <summary>Relative path from the ZIP that may be written into the KeePass folder.</summary>
		internal static bool IsAllowedPortablePath(string strRel)
		{
			if (string.IsNullOrEmpty(strRel)) return false;
			if (strRel.StartsWith("\\") || (strRel.IndexOf(':') >= 0) || (strRel.IndexOfAny(Path.GetInvalidPathChars()) >= 0)) return false;
			string[] vParts = strRel.Split('\\');
			foreach (string strPart in vParts)
			{
				if ((strPart.Length == 0) || (strPart == ".") || (strPart == "..")) return false;
			}
			if (vParts[0].Equals("Plugins", StringComparison.OrdinalIgnoreCase) ||
				vParts[0].Equals("Languages", StringComparison.OrdinalIgnoreCase)) return false;
			return !OpsFile.IsKeePassConfig(Path.GetFileName(strRel));
		}

		/// <summary>Removes a pending KeePass update (its restart was called off).</summary>
		internal static void DropPending()
		{
			foreach (PendingChange pc in Installer.Pending.Where(x => IsKeePassUpdate(x))) Installer.Remove(pc);
			try { if (File.Exists(ExpectedFile)) File.Delete(ExpectedFile); }
			catch (Exception) { }
		}

		// ------------------------------------------------------------ after the restart

		private static string ExpectedFile
		{
			get { return Path.Combine(Settings.WorkDirectory, "keepass-update.txt"); }
		}

		/// <summary>Remembers the version the helper is about to install.</summary>
		internal static void RememberExpected(List<PendingChange> l)
		{
			try
			{
				PendingChange pc = l.FirstOrDefault(x => IsKeePassUpdate(x));
				if (pc != null)
				{
					File.WriteAllText(ExpectedFile, pc.Version ?? string.Empty);
					return;
				}
				if (File.Exists(ExpectedFile)) File.Delete(ExpectedFile);
			}
			catch (Exception) { }
		}

		/// <summary>
		/// After a restart with a KeePass update: the expected version if the
		/// running KeePass is older (the update did not take effect), else null.
		/// </summary>
		internal static string TakeMissedUpdate()
		{
			bool bUpdate;
			return TakeMissedUpdate(out bUpdate);
		}

		/// <param name="bWasUpdate">The last restart installed a KeePass update.</param>
		internal static string TakeMissedUpdate(out bool bWasUpdate)
		{
			bWasUpdate = false;
			try
			{
				if (!File.Exists(ExpectedFile)) return null;
				string v = File.ReadAllText(ExpectedFile).Trim();
				File.Delete(ExpectedFile);
				if (v.Length == 0) return null;
				bWasUpdate = true;
				return ((RunningVersion < StrUtil.ParseVersion(v)) ? v : null);
			}
			catch (Exception) { return null; }
		}

		// ------------------------------------------------------------ release notes

		/// <summary>KeePass' news on SourceForge: one entry per release, with the
		/// link to its change log on keepass.info. 1.x releases are listed too.</summary>
		internal const string NewsFeedUrl = "https://sourceforge.net/p/keepass/news/feed?limit=10";
		/// <summary>If the change log of a version cannot be found.</summary>
		internal const string NewsFallbackUrl = "https://keepass.info/";

		/// <summary>
		/// The change log page of a KeePass version (e.g. "2.62" ->
		/// https://keepass.info/news/n261104_2.62.html) from the news feed;
		/// the feed entry itself if it has no such link; otherwise null.
		/// </summary>
		internal static string FindReleaseNotesUrl(string strFeed, string strVersion)
		{
			if (string.IsNullOrEmpty(strFeed) || string.IsNullOrEmpty(strVersion)) return null;
			try
			{
				System.Xml.XmlReaderSettings xrs = new System.Xml.XmlReaderSettings();
				xrs.DtdProcessing = System.Xml.DtdProcessing.Prohibit;
				xrs.XmlResolver = null;
				System.Xml.XmlDocument doc = new System.Xml.XmlDocument();
				doc.XmlResolver = null;
				using (StringReader sr = new StringReader(strFeed))
				using (System.Xml.XmlReader xr = System.Xml.XmlReader.Create(sr, xrs))
					doc.Load(xr);

				foreach (System.Xml.XmlNode n in doc.SelectNodes("/rss/channel/item"))
				{
					System.Xml.XmlNode nTitle = n.SelectSingleNode("title");
					if (nTitle == null) continue;
					// "KeePass: 2.62 released"
					Match mt = Regex.Match(nTitle.InnerText.Trim(), @"^KeePass:?\s+v?(\d+(?:\.\d+)+)\s+released\b",
						RegexOptions.IgnoreCase);
					if (!mt.Success || (mt.Groups[1].Value != strVersion)) continue;

					System.Xml.XmlNode nDesc = n.SelectSingleNode("description");
					string strDesc = ((nDesc != null) ? nDesc.InnerText : string.Empty);
					string strFirst = null;
					foreach (Match ml in Regex.Matches(strDesc, @"https://keepass\.info/news/[A-Za-z0-9_.\-]+\.html(?:#[A-Za-z0-9_\-]+)?"))
					{
						if (ml.Value.Contains("_" + strVersion + ".html")) return ml.Value;
						if (strFirst == null) strFirst = ml.Value;
					}
					if (strFirst != null) return strFirst;

					System.Xml.XmlNode nLink = n.SelectSingleNode("link");
					string strLink = ((nLink != null) ? nLink.InnerText.Trim() : string.Empty);
					if (strLink.StartsWith("https://sourceforge.net/p/keepass/news/", StringComparison.Ordinal)) return strLink;
					return null;
				}
			}
			catch (Exception) { }
			return null;
		}

		/// <summary>Opens the change log of a KeePass version in the browser
		/// (looked up in the background; keepass.info if not found).</summary>
		public static void OpenReleaseNotes(ulong uVersion)
		{
			string v = VersionText(uVersion);
			Form fMain = KeePass.Program.MainForm;
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				string strUrl = null;
				try { strUrl = FindReleaseNotesUrl(Net.DecodeText(Net.Download(NewsFeedUrl, null, 15000).Data), v); }
				catch (Exception) { }
				if (strUrl == null) strUrl = NewsFallbackUrl;
				MethodInvoker fOpen = delegate
				{
					Net.OpenWebUrl(strUrl);
				};
				try
				{
					if ((fMain != null) && !fMain.IsDisposed) fMain.BeginInvoke(fOpen);
					else fOpen();
				}
				catch (Exception) { }
			});
		}

		// ------------------------------------------------------------ user interface

		/// <summary>
		/// Double-click on KeePass in the update check dialog: asks, then
		/// (after that dialog has closed) downloads, verifies and restarts
		/// KeePass to install the update. Returns false if nothing was started.
		/// </summary>
		public static bool Offer(Form fDialog, ulong uAvailable)
		{
			string v = VersionText(uAvailable), vCur = VersionText(RunningVersion);
			KeePassInstallKind kind = DetectInstallKind();
			if (kind == KeePassInstallKind.Msi)
			{
				if (MessageService.AskYesNo(string.Format(Str.KpUpdateMsiAskFmt, v), Str.KpUpdateTitle))
					Net.OpenWebUrl(DownloadPageUrl);
				return false;
			}
			string strHow = ((kind == KeePassInstallKind.Installer) ? Str.KpUpdateHowSetup : Str.KpUpdateHowPortable);
			if (!MessageService.AskYesNo(string.Format(Str.KpUpdateAskFmt, v, vCur) + MessageService.NewParagraph + strHow,
				Str.KpUpdateTitle)) return false;

			fDialog.FormClosed += delegate(object s, FormClosedEventArgs e)
			{
				Form fMain = KeePass.Program.MainForm;
				if ((fMain != null) && !fMain.IsDisposed)
					fMain.BeginInvoke(new MethodInvoker(delegate { Run(fMain, uAvailable, kind); }));
			};
			fDialog.Close();
			return true;
		}

		private static void Run(Form fMain, ulong uVersion, KeePassInstallKind kind)
		{
			Form fStatus = null;
			IStatusLogger sl = null;
			try
			{
				sl = StatusUtil.CreateStatusDialog(fMain, out fStatus, Str.KpUpdateTitle,
					string.Format(Str.KpUpdateDownloadingFmt, VersionText(uVersion)), true, true);
			}
			catch (Exception) { sl = null; }
			IStatusLogger slCur = sl;
			// "Cancel": the dialog closes right away; the download is dropped
			bool bCancelled = false, bDone = false;
			KeePass.Forms.StatusProgressForm spf = (fStatus as KeePass.Forms.StatusProgressForm);
			if (spf != null)
			{
				System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer();
				tm.Interval = 100;
				tm.Tick += delegate(object s, EventArgs e)
				{
					bool bUser = false;
					try { bUser = (!spf.IsDisposed && spf.UserCancelled); }
					catch (Exception) { }
					if (!bDone && !bUser && !spf.IsDisposed) return;
					tm.Stop();
					tm.Dispose();
					if (!bUser || bDone) return;
					bCancelled = true;
					IStatusLogger slEnd = slCur;
					slCur = null;
					if (slEnd != null) { try { slEnd.EndLogging(); } catch (Exception) { } }
				};
				tm.Start();
			}

			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				PendingChange pc = null;
				Exception exStage = null;
				try
				{
					pc = Stage(uVersion, kind, delegate(string t)
					{
						OnUi(fMain, delegate
						{
							try { if (slCur != null) slCur.SetText(t, LogStatusType.Info); }
							catch (Exception) { }
						});
					});
				}
				catch (Exception ex) { exStage = ex; }

				OnUi(fMain, delegate
				{
					bDone = true;
					if (slCur != null) { try { slCur.EndLogging(); } catch (Exception) { } }
					slCur = null;
					if (bCancelled) return; // the user cancelled: nothing is installed
					if (exStage != null)
					{
						MessageService.ShowWarning(Str.KpUpdateTitle, string.Format(Str.KpUpdateFailedFmt, exStage.Message));
						return;
					}
					if (Restarter.IsRestartPrepared)
					{
						// A restart prepared before (e.g. by the plugin manager) does
						// not include this update
						MessageService.ShowWarning(Str.KpUpdateTitle, string.Format(Str.KpUpdateFailedFmt, Str.KpUpdateBusy));
						return;
					}
					Installer.Add(pc);
					Restarter.Restart();
				});
			});
		}

		/// <summary>Runs f on the UI thread; nothing if KeePass is closing meanwhile.</summary>
		private static void OnUi(Form fMain, MethodInvoker f)
		{
			try
			{
				if (!fMain.IsDisposed && !fMain.Disposing) fMain.BeginInvoke(f);
			}
			catch (Exception) { } // window gone (KeePass closed during the download)
		}
	}
}

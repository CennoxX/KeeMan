using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

using KeePass;
using KeePass.Resources;
using KeePassLib;
using KeePassLib.Cryptography;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using KeePassLib.Utility;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Integration;

namespace KeeMan.Install
{
	/// <summary>
	/// Restarts KeePass and applies staged plugin changes.
	///
	/// Sequence: KeePass exits normally (saving as usual) -> a hidden helper
	/// (normal user rights) waits for the process to end -> file operations
	/// run, elevated via UAC only if the Plugins folder is not writable ->
	/// the helper starts KeePass again (never elevated) and passes the
	/// master password via -pw-stdin, so it never appears on a command line.
	/// </summary>
	internal static class Restarter
	{
		/// <summary>
		/// Where a restart stands. Idle -> Prepared (helper started, KeePass
		/// still open) -> Exiting (KeePass asked to close) -> Closing (KeePass
		/// is closing; final). KeePass may also close by itself, from Idle (then
		/// a helper only applies changes, see ApplyOnExit) or from Prepared. If
		/// KeePass does not close, Prepared/Exiting go back to Idle and the
		/// helper is called off.
		/// </summary>
		private enum RestartState
		{
			Idle,
			Prepared,
			Exiting,
			Closing
		}

		private static volatile RestartState g_state = RestartState.Idle;
		/// <summary>The helper started for this KeePass process, or null.</summary>
		private static HelperLaunch g_launch = null;
		private static bool g_bApplyOnExit = false;

		/// <summary>
		/// A started helper: whether it starts KeePass again and applies changes,
		/// and the two events shared with it (set by the helper once its status
		/// window is visible; set by KeePass if the restart is called off).
		/// </summary>
		private sealed class HelperLaunch
		{
			/// <summary>Every helper's events stay open until KeePass exits, also
			/// after a cancelled restart: the helper may open them only later, and
			/// a named event disappears with its last handle (then the helper
			/// would not notice the cancellation).</summary>
			private static readonly List<HelperLaunch> g_lKeepAlive = new List<HelperLaunch>();

			public readonly bool Relaunch;
			public readonly bool WithOps;
			public readonly string UiEventName;
			public readonly string AbortEventName;
			private readonly System.Threading.EventWaitHandle m_evUi;
			private readonly System.Threading.EventWaitHandle m_evAbort;

			public HelperLaunch(bool bRelaunch, bool bOps)
			{
				this.Relaunch = bRelaunch;
				this.WithOps = bOps;
				string strId = Guid.NewGuid().ToString("N");
				this.UiEventName = @"Local\KeeMan-ui-" + strId;
				this.AbortEventName = @"Local\KeeMan-abort-" + strId;
				m_evUi = new System.Threading.EventWaitHandle(false,
					System.Threading.EventResetMode.ManualReset, this.UiEventName);
				m_evAbort = new System.Threading.EventWaitHandle(false,
					System.Threading.EventResetMode.ManualReset, this.AbortEventName);
				lock (g_lKeepAlive) { g_lKeepAlive.Add(this); }
			}

			public bool WaitUiShown(int nMs)
			{
				return m_evUi.WaitOne(nMs);
			}

			/// <summary>The waiting helper closes its window and exits without doing anything.</summary>
			public void Abort()
			{
				try { m_evAbort.Set(); }
				catch (Exception) { }
			}
		}

		public static string ResultFile
		{
			get { return Path.Combine(Settings.WorkDirectory, "result.txt"); }
		}

		private static string RestartMarkerFile
		{
			get { return Path.Combine(Settings.WorkDirectory, "restarted.txt"); }
		}

		/// <summary>
		/// True (once) if this KeePass instance was started by a KeeMan restart
		/// within the last minutes.
		/// </summary>
		public static bool TakeRestartMarker()
		{
			try
			{
				string p = RestartMarkerFile;
				if (!File.Exists(p)) return false;
				DateTime dt = File.GetLastWriteTimeUtc(p);
				File.Delete(p);
				return ((DateTime.UtcNow - dt).TotalMinutes < 30);
			}
			catch (Exception) { return false; }
		}

		/// <summary>True while KeeMan is closing KeePass for a restart, or
		/// KeePass is closing.</summary>
		public static bool IsExiting
		{
			get { RestartState st = g_state; return ((st == RestartState.Exiting) || (st == RestartState.Closing)); }
		}

		/// <summary>True if KeePass is closing (or about to) to be started again.</summary>
		public static bool IsRestarting
		{
			get { HelperLaunch hl = g_launch; return ((hl != null) && hl.Relaunch); }
		}

		/// <summary>The helper is already started for a restart/exit (its
		/// operations are fixed).</summary>
		internal static bool IsRestartPrepared
		{
			get { return (g_launch != null); }
		}

		public static bool ApplyOnExit
		{
			get { return g_bApplyOnExit; }
			set { g_bApplyOnExit = value; }
		}

		/// <summary>Called when the main window is closed or plugins unload.</summary>
		public static void NotifyClosing()
		{
			if (g_state == RestartState.Closing) return; // called twice (window, plugins)
			if (IsRestarting) TimeLog("KeePass is closing");
			g_state = RestartState.Closing;
			LaunchHelperIfNeeded();
		}

		private static bool g_bExitLogHooked = false;

		/// <summary>
		/// Closes KeePass and starts it again. Pending plugin changes are
		/// applied in between.
		/// </summary>
		public static void Restart()
		{
			// Normally already done by the update manager (with its status line)
			if (g_launch == null)
			{
				Form mf = Program.MainForm;
				if (mf != null) mf.UseWaitCursor = true;
				bool bOk = PrepareRestart();
				if (mf != null) mf.UseWaitCursor = false;
				if (!bOk) { KeePassUpdater.DropPending(); return; }
			}
			if (g_state != RestartState.Closing) g_state = RestartState.Exiting;

			if (!InvokeExit())
			{
				AbortRestart();
				MessageService.ShowWarning(Str.RestartFailed);
				return;
			}

			if (g_state == RestartState.Closing) return;

			// Closing may have been cancelled (e.g. "Save changes?" -> Cancel).
			// Give KeePass a moment, then call the restart off.
			Timer t = new Timer();
			t.Interval = 3000;
			t.Tick += delegate(object sender, EventArgs e)
			{
				t.Stop();
				t.Dispose();
				if (g_state != RestartState.Closing) AbortRestart();
			};
			t.Start();
		}

		private static bool InvokeExit()
		{
			Form mf = Program.MainForm;
			if (mf == null) return false;
			if (KpReflection.InvokeFileExit(mf)) return true;
			mf.Close();
			return true;
		}

		// ---------------------------------------------------------------

		private static string Quote(string s)
		{
			if (s == null) return "\"\"";
			// Backslashes before the closing quote must be doubled.
			string t = s;
			if (t.EndsWith("\\")) t += "\\";
			return "\"" + t.Replace("\"", "\\\"") + "\"";
		}

		/// <summary>
		/// Command line for the new KeePass instance: the active database,
		/// its key file / Windows user account and, if obtainable, the
		/// master password (sent via stdin).
		/// </summary>
		internal static void BuildRelaunchArgs(out string strArgs, out ProtectedString psPassword)
		{
			strArgs = string.Empty;
			psPassword = null;

			try
			{
				MainFormAccess mf = new MainFormAccess();
				PwDatabase pd = mf.ActiveDatabase;
				IOConnectionInfo ioc = mf.ActiveIoc;
				if (ioc == null || string.IsNullOrEmpty(ioc.Path)) return;

				List<string> l = new List<string>();
				l.Add(Quote(ioc.Path));

				if ((pd != null) && pd.IsOpen && ioc.IsLocalFile() &&
					(pd.MasterKey != null))
				{
					bool bPwKey = false, bComplete = true;
					ProtectedString ps = null;
					List<string> lKey = new List<string>();
					foreach (IUserKey k in pd.MasterKey.UserKeys)
					{
						KcpPassword kp = (k as KcpPassword);
						if (kp != null) { bPwKey = true; ps = kp.Password; continue; }

						KcpKeyFile kf = (k as KcpKeyFile);
						if (kf != null)
						{
							if (!string.IsNullOrEmpty(kf.Path)) lKey.Add(Quote("-keyfile:" + kf.Path));
							else bComplete = false;
							continue;
						}

						if (k is KcpUserAccount) { lKey.Add("-useraccount"); continue; }
						bComplete = false; // other key providers cannot be passed
					}

					// The password is only available if KeePass remembers it
					// ("Remember master password ... while it is open").
					if (bPwKey && (ps == null)) bComplete = false;
					// KeePass reads -pw-stdin in the ANSI code page: a password with
					// other characters (emoji, CJK, ...) would arrive changed
					if (bPwKey && (ps != null) && !IsStdInPassable(ps)) bComplete = false;

					// Only a complete key is passed: with any key argument KeePass
					// tries that key directly instead of asking, and an incomplete
					// one fails with "invalid master key". Otherwise KeePass shows
					// its usual key prompt.
					if (bComplete)
					{
						l.AddRange(lKey);
						if (bPwKey)
						{
							l.Add("-pw-stdin");
							psPassword = ps;
						}
					}
				}

				strArgs = string.Join(" ", l.ToArray());
			}
			catch (Exception) { strArgs = string.Empty; psPassword = null; }
		}

		/// <summary>
		/// Can KeePass read the password unchanged from -pw-stdin? It reads one
		/// line (Console.ReadLine) and, as a GUI process without console, decodes
		/// it with the ANSI code page; the helper encodes it the same way (see
		/// Waiter.ps1). So: every character must survive that code page exactly
		/// (no "?" or best-fit replacement), and there must be no line break.
		/// </summary>
		internal static bool IsStdInPassable(ProtectedString ps)
		{
			char[] v = null;
			byte[] pb = null;
			try
			{
				v = ps.ReadChars();
				foreach (char ch in v)
				{
					if ((ch == '\r') || (ch == '\n')) return false;
				}
				Encoding enc = Encoding.GetEncoding(Encoding.Default.CodePage, EncoderFallback.ExceptionFallback,
					DecoderFallback.ExceptionFallback);
				pb = enc.GetBytes(v);
				char[] vBack = enc.GetChars(pb);
				bool bSame = (vBack.Length == v.Length);
				for (int i = 0; bSame && (i < v.Length); ++i) bSame = (vBack[i] == v[i]);
				MemUtil.ZeroArray<char>(vBack);
				return bSame;
			}
			catch (Exception) { return false; }
			finally
			{
				if (v != null) MemUtil.ZeroArray<char>(v);
				if (pb != null) MemUtil.ZeroByteArray(pb);
			}
		}

		// ---------------------------------------------------------------

		/// <summary>KeePass' "Remember master password (in encrypted form) of a
		/// database while it is open"; without it the restarted KeePass asks for
		/// the key.</summary>
		internal static bool RememberPwEnabled
		{
			get
			{
				try { return Program.Config.Security.MasterPassword.RememberWhileOpen; }
				catch (Exception) { return true; }
			}
		}

		/// <summary>
		/// If KeePass does not remember the master password: points out that
		/// option, which allows restarting without entering it again. Once
		/// (again only after the option has been on in between).
		/// </summary>
		internal static void ShowRememberPwHintIfNeeded(PwDatabase pd)
		{
			try
			{
				if (RememberPwEnabled) { Settings.RememberPwHintShown = false; return; }
				if (Settings.RememberPwHintShown) return;
				// A database without password (e.g. key file only) does not need it
				if ((pd != null) && pd.IsOpen && (pd.MasterKey != null) &&
					(pd.MasterKey.GetUserKey(typeof(KcpPassword)) == null)) return;
				Settings.RememberPwHintShown = true;
				MessageService.ShowInfoEx(Str.UpdateManager, string.Format(Str.RememberPwHintFmt, KPRes.MasterPasswordRmbWhileOpen));
			}
			catch (Exception) { }
		}

		/// <summary>DPAPI-encrypted master password for the helper (current user only).</summary>
		internal static string PasswordFile
		{
			get { return Path.Combine(Settings.WorkDirectory, "pw.bin"); }
		}

		/// <summary>Removes a password file the helper did not consume (e.g. the
		/// helper could not run). Called on start and when launching fails.</summary>
		internal static void DeletePasswordFile()
		{
			try { if (File.Exists(PasswordFile)) File.Delete(PasswordFile); }
			catch (Exception) { }
		}

		/// <summary>KeePass closes without a restart: a helper applies pending
		/// changes if the user chose that (ApplyOnExit).</summary>
		private static void LaunchHelperIfNeeded()
		{
			if (g_launch != null) return;
			if ((Installer.PendingCount == 0) || !g_bApplyOnExit) return;

			g_launch = TryLaunchHelper(false, true, null, null);
		}

		/// <summary>LaunchHelper; on failure shows a warning and returns null.</summary>
		private static HelperLaunch TryLaunchHelper(bool bRelaunch, bool bOps, string strKpArgs, ProtectedString psPassword)
		{
			try { return LaunchHelper(bRelaunch, bOps, strKpArgs, psPassword); }
			catch (Exception ex)
			{
				DeletePasswordFile(); // the helper will not read (and delete) it
				try { MessageService.ShowWarning(Str.HelperFailed, ex.Message); }
				catch (Exception) { }
				return null;
			}
		}

		/// <summary>Writes the helper's files and starts it.</summary>
		/// <param name="strKpArgs">Command line of the new KeePass (bRelaunch).</param>
		/// <param name="psPassword">Master password for it, or null.</param>
		private static HelperLaunch LaunchHelper(bool bRelaunch, bool bOps, string strKpArgs, ProtectedString psPassword)
		{
			string strPowerShell = PowerShellPath; // throws before anything is written
			string dir = Settings.WorkDirectory;
			Directory.CreateDirectory(dir);

			// "none" = no operations
			string strOps = "none";
			bool bElevate = false;
			string strApplyFile = "none", strApplyHash = string.Empty;
			if (bOps)
			{
				// Two apply steps: changes in folders the user can write to run
				// unelevated, only the others elevated (never an elevated step in
				// a folder where links of other programs could redirect it).
				// The step with a KeePass update runs first.
				List<PendingChange> lAdmin = Installer.Pending.FindAll(Installer.NeedsElevation);
				List<PendingChange> lUser = Installer.Pending.FindAll(pc => !Installer.NeedsElevation(pc));
				bool bUserFirst = lUser.Exists(KeePassUpdater.IsKeePassUpdate);
				List<string> lSteps = new List<string>();
				string strFirstOps = null;
				if (bUserFirst) lSteps.Add(ApplyStepLine(lUser, false, ref strFirstOps));
				if (lAdmin.Count > 0) lSteps.Add(ApplyStepLine(lAdmin, true, ref strFirstOps));
				if (!bUserFirst && (lUser.Count > 0)) lSteps.Add(ApplyStepLine(lUser, false, ref strFirstOps));
				strOps = strFirstOps;
				strApplyFile = WriteApplyArgsFile(lSteps, out strApplyHash);
				Installer.WriteReleaseNotesFile(Installer.Pending);
				KeePassUpdater.RememberExpected(Installer.Pending);
				bElevate = (lAdmin.Count > 0);
				try { if (File.Exists(ResultFile)) File.Delete(ResultFile); }
				catch (Exception) { }
			}

			// Tells the new instance to show its window instead of staying in the tray
			if (bRelaunch) File.WriteAllText(RestartMarkerFile, DateTime.UtcNow.ToString("o"), new UTF8Encoding(false));

			// The password goes to the helper in a DPAPI-encrypted file (current
			// user only), with a random entropy per restart that is passed only
			// on the helper's command line: the file alone is useless. The
			// helper decrypts it right before starting KeePass and deletes it.
			string strPwFile = "none";
			byte[] pbPwEntropy = null;
			if (bRelaunch && (psPassword != null))
			{
				strPwFile = PasswordFile;
				pbPwEntropy = CryptoRandom.Instance.GetRandomBytes(32);
				byte[] pb = psPassword.ReadUtf8();
				try
				{
					File.WriteAllBytes(strPwFile, ProtectedData.Protect(pb, pbPwEntropy,
						DataProtectionScope.CurrentUser));
				}
				finally { MemUtil.ZeroByteArray(pb); }
			}

			HelperLaunch hl = new HelperLaunch(bRelaunch, bOps);
			string strWaiter = BuildWaiterScript(Process.GetCurrentProcess().Id, KeePass.Util.WinUtil.GetExecutable(),
				strOps, ResultFile, bElevate, bRelaunch, strPwFile, pbPwEntropy, strKpArgs ?? string.Empty,
				(BuildInfo.Debug ? Path.Combine(dir, "waiter.log") : "none"), strApplyFile, strApplyHash, true,
				hl.UiEventName, hl.AbortEventName);
			if (pbPwEntropy != null) MemUtil.ZeroByteArray(pbPwEntropy);
			TimeLog("starting helper");
			StartDetached(strPowerShell, EncodedArgs(strWaiter), dir);
			TimeLog("helper started");
			return hl;
		}

		/// <summary>True if the helper was started and will apply KeeMan's own
		/// uninstallation once KeePass has exited.</summary>
		public static bool SelfUninstallScheduled
		{
			get
			{
				HelperLaunch hl = g_launch;
				return ((hl != null) && hl.WithOps && Installer.Pending.Exists(delegate(PendingChange pc)
				{
					return ((pc.Kind == ChangeKind.Uninstall) && (pc.Installed != null) && pc.Installed.IsSelf);
				}));
			}
		}

		/// <summary>
		/// First step of a restart, while KeePass is still open: starts the
		/// helper and waits until its status window is visible (PowerShell
		/// needs 1-6 s). Only then KeePass closes, so the status is visible
		/// the whole time and there is only one status window. The UI stays
		/// responsive meanwhile; the caller shows its own busy state.
		/// </summary>
		public static bool PrepareRestart()
		{
			if (g_launch != null) return true;
			TimeLog("restart requested");
			if (!g_bExitLogHooked)
			{
				g_bExitLogHooked = true;
				AppDomain.CurrentDomain.ProcessExit += delegate(object sender, EventArgs e)
				{
					if (IsRestarting) TimeLog("process exit");
				};
			}
			string strArgs;
			ProtectedString psPw;
			BuildRelaunchArgs(out strArgs, out psPw);
			if (RememberPwEnabled) Settings.RememberPwHintShown = false; // notice again after it is turned off

			HelperLaunch hl = TryLaunchHelper(true, (Installer.PendingCount > 0), strArgs, psPw);
			if (hl == null) return false;
			g_launch = hl;
			g_state = RestartState.Prepared;

			// At most 10 s: a helper without window (failed) must not block
			Stopwatch sw = Stopwatch.StartNew();
			while ((sw.ElapsedMilliseconds < 10000) && !hl.WaitUiShown(50))
				Application.DoEvents();
			TimeLog("helper window visible");
			return true;
		}

		/// <summary>
		/// KeePass did not close (e.g. "Save changes?" -> Cancel): the waiting
		/// helper closes its window and exits without doing anything.
		/// </summary>
		private static void AbortRestart()
		{
			TimeLog("restart cancelled");
			HelperLaunch hl = g_launch;
			if (hl != null) hl.Abort();
			DeletePasswordFile();
			try { if (File.Exists(RestartMarkerFile)) File.Delete(RestartMarkerFile); }
			catch (Exception) { }
			g_launch = null;
			if (g_state != RestartState.Closing) g_state = RestartState.Idle;
			// A KeePass update is only meant for this restart: not left pending
			// (unseen in the lists) for a later one
			KeePassUpdater.DropPending();
		}

		/// <summary>Timing of a restart for diagnosis, in the helper's log
		/// (one timeline; debug builds only).</summary>
		internal static void TimeLog(string s)
		{
			if (BuildInfo.Debug) DebugLog("waiter.log", "[KeePass " + Process.GetCurrentProcess().Id + "] " + s);
		}

		/// <summary>Appends a time-stamped line to a log file in the work folder
		/// (debug builds only).</summary>
		internal static void DebugLog(string strFileName, string s)
		{
			if (!BuildInfo.Debug) return;
			try
			{
				Directory.CreateDirectory(Settings.WorkDirectory);
				File.AppendAllText(Path.Combine(Settings.WorkDirectory, strFileName),
					DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + s + Environment.NewLine);
			}
			catch (Exception) { }
		}

		// ---- Inline scripts ----
		// The helper and the (possibly elevated) apply step are passed on the
		// command line (-EncodedCommand), never as script files: files in
		// %TEMP% could be swapped by any program of the user before an
		// elevated PowerShell runs them. All values are embedded Base64-encoded
		// (PsB64), so no file name, database path or text can break out of a
		// string literal. The scripts themselves are in src\Install\Scripts\*.ps1;
		// build.ps1 turns them into string constants (Scripts.g.cs).

		/// <summary>
		/// Single-quoted PowerShell literal. PowerShell treats the typographic
		/// quotes ‘ ’ ‚ ‛ like ' as well, so each of them is doubled (as
		/// PowerShell's own escaping does). Prefer PsB64 for embedded values.
		/// </summary>
		internal static string PsLit(string s)
		{
			StringBuilder sb = new StringBuilder("'");
			foreach (char ch in (s ?? string.Empty))
			{
				sb.Append(ch);
				if ((ch == '\'') || (ch == '‘') || (ch == '’') || (ch == '‚') || (ch == '‛'))
					sb.Append(ch);
			}
			return sb.Append('\'').ToString();
		}

		/// <summary>powershell.exe arguments that run the script inline.</summary>
		internal static string EncodedArgs(string strScript)
		{
			// Plain -EncodedCommand, no compressed loader: Defender's script scan
			// (AMSI) treats Base64+GZip+Invoke-Expression as suspicious and can
			// hold the start for 10-40 s while it asks the cloud.
			return "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " +
				Convert.ToBase64String(Encoding.Unicode.GetBytes(Minify(strScript)));
		}

		/// <summary>
		/// powershell.exe arguments that run the apply step. The script itself
		/// is too long for a command line (max. 32767 characters, -EncodedCommand
		/// takes 8/3 characters per script character), so it is written to a file
		/// and the command line holds a short loader with its SHA-256: the loader
		/// reads the file once, checks the hash and runs exactly the bytes it
		/// checked (no window to swap the file; a changed file is not run).
		/// </summary>
		/// <param name="p">Script file (one per apply step; null: the default
		/// one); the helper deletes it afterwards.</param>
		internal static string ApplyLaunchArgs(string strApplyScript, string p = null)
		{
			if (p == null) p = Path.Combine(Settings.WorkDirectory, "apply-script.txt");
			byte[] pb = Encoding.UTF8.GetBytes(Minify(strApplyScript));
			File.WriteAllBytes(p, pb);
			return EncodedArgs(new PsScript(Scripts.ApplyLoader).Set("p", p)
				.SetRaw("h", PsLit(Integrity.Sha256Hex(pb))).ToString());
		}

		/// <summary>
		/// Drops comment lines, blank lines and indentation, so the scripts fit
		/// on a command line (max. 32767 characters). The scripts contain no
		/// multi-line strings, so this does not change what runs.
		/// </summary>
		internal static string Minify(string strScript)
		{
			StringBuilder sb = new StringBuilder();
			foreach (string strLine in strScript.Replace("\r\n", "\n").Split('\n'))
			{
				string t = strLine.Trim();
				if ((t.Length == 0) || t.StartsWith("#")) continue;
				sb.Append(t).Append('\n');
			}
			return sb.ToString();
		}

		/// <summary>
		/// Writes the powershell.exe arguments of the apply step to a file and
		/// returns its path; the helper checks the SHA-256 before using the
		/// bytes it read. Kept out of the helper's own script, because a large
		/// embedded script slows down its start (Defender scans it).
		/// </summary>
		internal static string WriteApplyArgsFile(string strOpsFile, string strOpsHash, string strApplyScript,
			out string strHash)
		{
			string strFirst = null;
			List<string> l = new List<string>();
			l.Add(StepLine(false, strOpsFile, strOpsHash, strApplyScript,
				Path.Combine(Settings.WorkDirectory, "apply-script.txt"), ref strFirst));
			return WriteApplyArgsFile(l, out strHash);
		}

		/// <summary>The same with one line per apply step (see StepLine).</summary>
		internal static string WriteApplyArgsFile(List<string> lSteps, out string strHash)
		{
			byte[] pb = Encoding.UTF8.GetBytes(string.Join("\n", lSteps.ToArray()));
			strHash = Integrity.Sha256Hex(pb);
			string p = Path.Combine(Settings.WorkDirectory, "apply-args.txt");
			File.WriteAllBytes(p, pb);
			return p;
		}

		/// <summary>
		/// Writes the operations and script file of one apply step and returns
		/// its line for the helper: elevated (1/0), result pipe, operations
		/// file, script file, powershell.exe arguments (tab-separated).
		/// </summary>
		/// <param name="strFirstOps">Set to the operations file if still null.</param>
		private static string ApplyStepLine(List<PendingChange> l, bool bElevated, ref string strFirstOps)
		{
			string strSuffix = (bElevated ? "-admin" : string.Empty);
			string strHash;
			string strOps = OpsFile.Write(l, "ops" + strSuffix + ".txt", out strHash);
			return StepLine(bElevated, strOps, strHash, BuildApplyScript(strOps, strHash, ResultFile,
				Installed.PluginsDirectory), Path.Combine(Settings.WorkDirectory, "apply-script" + strSuffix + ".txt"),
				ref strFirstOps);
		}

		private static string StepLine(bool bElevated, string strOps, string strHash, string strApplyScript,
			string strScript, ref string strFirstOps)
		{
			string strArgs = ApplyLaunchArgs(strApplyScript, strScript);
			string[] v = new string[] { (bElevated ? "1" : "0"), PipeNameFor(strHash), strOps, strScript, strArgs };
			foreach (string s in v)
			{
				if (s.IndexOfAny(new char[] { '\t', '\r', '\n' }) >= 0)
					throw new InvalidOperationException("Invalid path for the apply step: " + OpsFile.OneLine(s));
			}
			if (strFirstOps == null) strFirstOps = strOps;
			return string.Join("\t", v);
		}

		/// <summary>The apply step with its parameters embedded.</summary>
		/// <param name="strResultFile">Unused: the apply step never writes to
		/// user-writable places; it sends its result through a named pipe
		/// to the helper (see PipeNameFor).</param>
		/// <param name="strKeePassDir">KeePass folder (null: the running one); tests use another.</param>
		/// <param name="strLanguagesDir">Its Languages folder (null: the running one's).</param>
		internal static string BuildApplyScript(string strOpsFile, string strOpsHash, string strResultFile,
			string strPluginsDir, string strKeePassDir = null, string strLanguagesDir = null)
		{
			// Old files: when elevated, in a protected folder next to the Plugins
			// folder (never in %TEMP%, which any program of the user can redirect)
			string strAdminTrash = string.Empty;
			try
			{
				string strParent = Path.GetDirectoryName(Path.GetFullPath(strPluginsDir).TrimEnd('\\'));
				if (!string.IsNullOrEmpty(strParent)) strAdminTrash = Path.Combine(strParent, "KeeMan.old");
			}
			catch (Exception) { }
			return new PsScript(Scripts.Apply)
				.Set("OpsFile", strOpsFile)
				.Set("OpsHash", strOpsHash)
				.Set("PipeName", PipeNameFor(strOpsHash))
				.Set("PluginsDir", strPluginsDir)
				.Set("LanguagesDir", strLanguagesDir ?? Languages.Directory)
				.Set("KeePassDir", strKeePassDir ?? Installed.KeePassDirectory)
				.Set("TrashDir", Installer.TrashDirectory)
				.Set("TrashDirAdmin", strAdminTrash)
				.Set("StagingDir", Installer.StagingRoot)
				.Set("OpsHeader", OpsFile.Header)
				.Set("OldSuffix", OpsFile.OldSuffix)
				.Set("KpConfigPattern", OpsFile.KeePassConfigPattern)
				.Set("SetupPattern", OpsFile.SetupNamePattern)
				.Set("KnownSigner", KeePassUpdater.KnownSigner + "\t" + KeePassUpdater.KnownSignerRoot)
				.ToString();
		}

		/// <summary>PowerShell expression for a string, Base64-encoded: no quoting
		/// pitfalls (PowerShell also treats typographic quotes as quotes).</summary>
		internal static string PsB64(string s)
		{
			return "[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
				Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? string.Empty)) + "'))";
		}

		/// <summary>Name of the pipe through which the apply step reports its
		/// result to the (unelevated) helper; derived from the operations list.</summary>
		internal static string PipeNameFor(string strOpsHash)
		{
			string h = (strOpsHash ?? string.Empty);
			return "KeeMan-apply-" + ((h.Length > 32) ? h.Substring(0, 32) : h);
		}

		/// <summary>The helper with its parameters embedded.</summary>
		/// <param name="bShowUi">Show a small status window while the helper works.</param>
		internal static string BuildWaiterScript(int nKpPid, string strKpExe, string strOpsFile, string strResultFile,
			bool bElevate, bool bRelaunch, string strPwFile, byte[] pbPwEntropy, string strKpArgs, string strLogFile,
			string strApplyFile, string strApplyHash, bool bShowUi = false, string strUiEvent = null,
			string strAbortEvent = null)
		{
			// KeePass itself is updated: its own status text
			string strKpUpdate = string.Empty;
			if ((strOpsFile != null) && (strOpsFile != "none"))
			{
				PendingChange pcKp = Installer.Pending.FindLast(KeePassUpdater.IsKeePassUpdate);
				if (pcKp != null) strKpUpdate = string.Format(Str.HelperUpdatingKeePassFmt, pcKp.Version);
			}
			string strApplying = ((strKpUpdate.Length != 0) ? strKpUpdate : Str.HelperApplying);
			string strApplyingAdmin = ((strKpUpdate.Length != 0) ? strKpUpdate : Str.HelperApplyingAdmin);
			return new PsScript(Scripts.Waiter)
				.Set("KpPid", nKpPid)
				.Set("KpExe", strKpExe)
				.Set("OpsFile", strOpsFile)
				.Set("ResultFile", strResultFile)
				.Set("ElevatePrompt", (bElevate && UacWillPrompt()))
				.Set("Relaunch", bRelaunch)
				.Set("PwFile", strPwFile)
				// Random per restart, known only to this helper (its command line):
				// pw.bin cannot be decrypted without it
				.SetRaw("PwEntropy", (((pbPwEntropy != null) && (pbPwEntropy.Length > 0)) ?
					("[Convert]::FromBase64String('" + Convert.ToBase64String(pbPwEntropy) + "')") : "$null"))
				.Set("KpArgs", strKpArgs)
				.Set("logFile", strLogFile)
				.Set("ApplyFile", strApplyFile)
				.Set("ApplyHash", strApplyHash)
				.Set("ShowUi", bShowUi)
				.Set("UiEvent", strUiEvent ?? "none")
				.Set("AbortEvent", strAbortEvent ?? "none")
				.Set("TxtClosing", Str.HelperClosing)
				// (The helper's command line is close to its limit: the KeePass text
				// replaces the usual ones instead of adding a variable)
				.Set("TxtApplying", strApplying)
				.Set("TxtApplyingAdmin", strApplyingAdmin)
				.Set("TxtStarting", Str.HelperStarting)
				.Set("TxtApplied", Str.HelperApplied)
				.Set("TxtRestarted", Str.HelperRestarted)
				.ToString();
		}

		[System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
		private static extern bool GetTokenInformation(IntPtr hToken, int nClass, out int nInfo,
			int cbInfo, out int cbReturn);

		/// <summary>
		/// True if running something as administrator will show a UAC prompt.
		/// Not when UAC is off, or an administrator has "elevate without
		/// prompting" (ConsentPromptBehaviorAdmin = 0).
		/// </summary>
		internal static bool UacWillPrompt()
		{
			try
			{
				using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
					@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
				{
					if (k == null) return true;
					if (Convert.ToInt32(k.GetValue("EnableLUA", 1)) == 0) return false;

					// TokenElevationType (18): 1 = default (standard user or UAC
					// off), 2 = already elevated, 3 = limited (administrator)
					int nType = 0, cb;
					using (System.Security.Principal.WindowsIdentity wi = System.Security.Principal.WindowsIdentity.GetCurrent())
					{
						if (!GetTokenInformation(wi.Token, 18, out nType, 4, out cb)) return true;
					}
					if (nType == 2) return false;
					if (nType == 3) return (Convert.ToInt32(k.GetValue("ConsentPromptBehaviorAdmin", 5)) != 0);
					return true; // standard user: asks for administrator credentials
				}
			}
			catch (Exception) { return true; }
		}

		/// <summary>
		/// Starts a hidden process that survives KeePass' exit. KeePass may run
		/// inside a Windows job object that kills all child processes when it
		/// closes, so the process is created by WMI (outside the job). Falls
		/// back to a normal child process.
		/// </summary>
		internal static void StartDetached(string strExe, string strArgs, string strWorkDir)
		{
			try
			{
				using (ManagementClass mcProc = new ManagementClass("Win32_Process"))
				{
					using (ManagementClass mcStartup = new ManagementClass("Win32_ProcessStartup"))
					{
						ManagementObject si = mcStartup.CreateInstance();
						si["ShowWindow"] = (ushort)0; // SW_HIDE

						ManagementBaseObject pIn = mcProc.GetMethodParameters("Create");
						pIn["CommandLine"] = Quote(strExe) + " " + strArgs;
						pIn["CurrentDirectory"] = strWorkDir;
						pIn["ProcessStartupInformation"] = si;

						ManagementBaseObject pOut = mcProc.InvokeMethod("Create", pIn, null);
						if ((pOut != null) && (Convert.ToUInt32(pOut["ReturnValue"]) == 0)) return;
					}
				}
			}
			catch (Exception) { }

			ProcessStartInfo psi = new ProcessStartInfo(strExe, strArgs);
			psi.UseShellExecute = false;
			psi.CreateNoWindow = true;
			psi.WindowStyle = ProcessWindowStyle.Hidden;
			psi.WorkingDirectory = strWorkDir;
			Process.Start(psi);
		}

		private static string PowerShellPath
		{
			get
			{
				// Only this path: a bare "powershell.exe" would also be searched
				// in the working folder (%TEMP%\KeeMan), which any program can fill
				string p = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
				if (!File.Exists(p)) throw new FileNotFoundException("Windows PowerShell not found.", p);
				return p;
			}
		}

		/// <summary>"Update QuickSearch 2.46" -> "QuickSearch 2.46 (updated)".</summary>
		private static string FormatChange(string strInfo)
		{
			string s = (strInfo ?? string.Empty).Trim();
			int i = s.IndexOf(' ');
			if (i <= 0) return s;
			string strKind = s.Substring(0, i), strRest = s.Substring(i + 1).Trim();
			if (strKind == ChangeKind.Install.ToString()) return strRest + " (" + Str.ChangeInstalled + ")";
			if (strKind == ChangeKind.Update.ToString()) return strRest + " (" + Str.ChangeUpdated + ")";
			if (strKind == ChangeKind.Uninstall.ToString()) return strRest + " (" + Str.ChangeRemoved + ")";
			return s;
		}

		/// <summary>
		/// Reads the result of the last apply run (if any), deletes it and
		/// returns the details (or null); strSummary lists the changes, one per line.
		/// </summary>
		public static string TakeLastResult(out bool bErrors, out string strSummary)
		{
			bErrors = false;
			strSummary = null;
			try
			{
				string p = ResultFile;
				if (!File.Exists(p)) return null;
				string[] lines = File.ReadAllLines(p, Encoding.UTF8);
				File.Delete(p);

				StringBuilder sb = new StringBuilder();
				List<string> lSummary = new List<string>();
				foreach (string line in lines)
				{
					string[] f = line.Split('\t');
					if (f.Length < 2) continue;
					if (f[0] == "INFO")
					{
						string strChange = FormatChange(f[1]);
						sb.AppendLine("• " + strChange);
						lSummary.Add(strChange);
					}
					else if (f[0] == "ERROR")
					{
						bErrors = true;
						// "ERROR<TAB>plugin<TAB>message": that plugin was rolled back
						if (f.Length >= 3)
							sb.AppendLine("  \u2717 " + string.Format(Str.ChangeRolledBackFmt, FormatChange(f[1])) +
								"\r\n     " + f[2]);
						else sb.AppendLine("  \u2717 " + f[1]);
					}
				}
				// One line per change ("• QuickSearch 2.46 (updated)")
				strSummary = ((lSummary.Count > 0) ? ("\u2022 " + string.Join("\n\u2022 ", lSummary.ToArray())) : string.Empty);

				// Staging files are no longer needed
				try
				{
					string st = Installer.StagingRoot;
					if (Directory.Exists(st)) Directory.Delete(st, true);
				}
				catch (Exception) { }

				string s = sb.ToString().Trim();
				return ((s.Length > 0) ? s : null);
			}
			catch (Exception) { return null; }
		}
	}
}

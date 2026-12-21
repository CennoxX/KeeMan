using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

using KeePass.Plugins;
using KeePass.UI;
using KeePassLib;
using KeePassLib.Interfaces;
using KeePassLib.Utility;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Install;
using KeeMan.Integration;
using KeeMan.UI;

namespace KeeMan
{
	public sealed class KeeManExt : Plugin
	{
		private static IPluginHost g_host = null;
		private static KeeManExt g_inst = null;
		private int m_nUpdates = 0;
		private int m_nLangUpdates = 0;

		/// <summary>Version of this build (stamped by build.ps1).</summary>
		internal static string VersionString
		{
			get { return typeof(KeeManExt).Assembly.GetName().Version.ToString(); }
		}

		private const string VersionUrl = "https://raw.githubusercontent.com/CennoxX/KeeMan/main/version.txt";

		/// <summary>
		/// Public key of the signed version file (RSA 4096, SHA-512): KeePass'
		/// update check accepts version.txt only with a valid signature. The
		/// private key is not part of the repository; sign-version.ps1 signs.
		/// </summary>
		internal const string VersionKey = "<RSAKeyValue><Modulus>y90/bDFjr2qlAp+ypizds7l5bLE4T+dWaIivQDrg/MRYS3T2Km6N54DEMcj9+ucSFT75f/SxHqh14vu91iTfuYSlD8esOTRdehQqjf6PwmyBglrMhzeFX5ln6FJBdYxQXYPnS+8CnO0+ZtB8JPdXlyzF+ianYrHr1+yeH2pksxqa7HSsXQ//tD2oDywsai3957zrpYZMXt7FHz0qxE3bLn09uGixB2MHUjQzXCNfnFgD/wLI6Ia4F4S0tjky0yEphifp9qv64AL+TupM6O25YwlsS/v5hUaq+4+ewM36J64e27VOpW5S/o8Twrqz7ynUtCDX3itcYy0uEfx0MK7/X3kntyXZUs+zmBY3RlL38D8QRUPpGQ8LZSyxoYKVYwfZxurbYBAjnOG2MhdDk3Ua9mWdkzWtIHJ1PYFszJH9Gyc/tTEAIhV/FI7/jv9CnexOyYqTGECYs0s2oW434UG5F2M947Q6ji3wm55IeHb9DkkGV1CD8l/oh4G0V1g2c1+EmpzEJ7v+DopB5VqOYcYlH1fXhtjx6eSKz4ldn/5WXlj5ky2bQCldhjMQoZ9djRLn3A7N4xFVruIWgh/TKxD4IK8zsbMGPJF72kdw2T0Ihy/+T+DVftgq46rOugiLGCYrrzI9+N3YaHzKSw2PPES6XWOTYvstDdx8ahyU0hwfqEk=</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

		public override string UpdateUrl
		{
			get { return VersionUrl; }
		}

		/// <summary>
		/// Icon shown for KeeMan in plugin lists: KeePass' "package" icon
		/// (already scaled for the current DPI by KeePass).
		/// </summary>
		public override System.Drawing.Image SmallIcon
		{
			get
			{
				try
				{
					if (g_host != null) return g_host.MainWindow.ClientIcons.Images[(int)KeePassLib.PwIcon.Package];
				}
				catch (Exception) { }
				return null;
			}
		}

		public override bool Initialize(IPluginHost host)
		{
			if (host == null) return false;
			g_host = host;
			g_inst = this;

			// Only a version file signed with KeeMan's key is accepted
			KeePass.Util.UpdateCheckEx.SetFileSigKey(VersionUrl, VersionKey);

			PluginsFormHook.Attach();
			UpdateCheckFormHook.Attach();
			m_mrPlugins = MenuRedirect.Hook(KpReflection.GetToolsPluginsMenu, OnToolsPlugins);
			// The language KeePass runs with; a change takes effect after a restart
			try { LanguagesForm.RunningLanguageFile = (KeePass.Program.Config.Application.LanguageFile ?? string.Empty); }
			catch (Exception) { }
			m_mrLanguage = MenuRedirect.Hook(KpReflection.GetChangeLanguageMenu, OnChangeLanguage);
			host.MainWindow.FormClosed += OnMainFormClosed;

			// A password file left behind (the helper never ran or failed): remove.
			// The helper deletes it before it starts KeePass, so it is not needed now.
			Restarter.DeletePasswordFile();
			// Read now: the update check may set LastNotified before a database is opened
			Settings.RememberPwHintShown = (!Restarter.RememberPwEnabled && (Settings.LastNotified.Length > 0));
			host.MainWindow.FileOpened += OnFileOpenedHint;
			GlobalWindowManager.WindowRemoved += OnWindowRemovedHint;
			if (Restarter.TakeRestartMarker())
			{
				try
				{
					Restarter.TimeLog("process started at " + System.Diagnostics.Process.GetCurrentProcess()
						.StartTime.ToString("HH:mm:ss.fff") + ", KeeMan initialized");
				}
				catch (Exception) { }
				host.MainWindow.FileOpened += OnFileOpenedAfterRestart;
				RestoreWindowAfterRestart();
			}
			Installer.RemoveLeftovers(); // files moved aside by an earlier update

			// Deferred startup work: report results of the last apply run, check for
			// updates.
			System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
			t.Interval = 2500;
			t.Tick += delegate(object sender, EventArgs e)
			{
				t.Stop();
				t.Dispose();
				OnStartupDelayed();
			};
			t.Start();
			return true;
		}

		/// <summary>
		/// After a KeeMan restart the window should be visible, even if KeePass
		/// puts it into the tray or minimizes it (e.g. "minimize to tray").
		/// The window is shown once as soon as it exists, and restored once more
		/// after the first database was opened (within 30 seconds), as KeePass
		/// may minimize it then. Otherwise it stays as it is: the user may have
		/// minimized it. Nothing happens while KeePass is exiting or a KeePass
		/// dialog is open. Steps (and who hid the window) are logged to
		/// %TEMP%\KeeMan\restore.log in debug builds.
		/// </summary>
		private void RestoreWindowAfterRestart()
		{
			DateTime dtEnd = DateTime.UtcNow.AddSeconds(30);
			bool bShownOnce = false, bCheck = true, bOpened = false, bClosing = false, bStopped = false;
			RestoreLog("restart detected, restoring window");

			KeePass.Forms.MainForm mfHook = KeePass.Program.MainForm;

			// Only logs who hid the window; restoring happens in the timer
			EventHandler ehVisible = delegate(object sender, EventArgs e)
			{
				try
				{
					KeePass.Forms.MainForm mf = KeePass.Program.MainForm;
					if (BuildInfo.Debug && (mf != null) && !mf.Visible && !bClosing && !Restarter.IsExiting)
						RestoreLog("window hidden by:" + Environment.NewLine + Environment.StackTrace);
				}
				catch (Exception) { }
			};
			FormClosingEventHandler ehClosing = delegate(object sender, FormClosingEventArgs e)
			{
				bClosing = true;
			};
			// KeePass minimizes the window only after this event, so check in the next tick
			EventHandler<KeePass.Forms.FileOpenedEventArgs> ehOpened = delegate(object sender, KeePass.Forms.FileOpenedEventArgs e)
			{
				bOpened = true;
				bCheck = true;
			};

			MethodInvoker fStop = null;
			System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
			fStop = delegate
			{
				if (bStopped) return;
				bStopped = true;
				t.Stop();
				t.Dispose();
				if (mfHook != null)
				{
					mfHook.VisibleChanged -= ehVisible;
					mfHook.FormClosing -= ehClosing;
					mfHook.FileOpened -= ehOpened;
				}
			};

			if (mfHook != null)
			{
				mfHook.VisibleChanged += ehVisible;
				mfHook.FormClosing += ehClosing;
				mfHook.FileOpened += ehOpened;
			}

			t.Interval = 400;
			t.Tick += delegate(object sender, EventArgs e)
			{
				KeePass.Forms.MainForm mf = KeePass.Program.MainForm;
				if ((mf == null) || mf.IsDisposed || bClosing || Restarter.IsExiting)
				{
					RestoreLog("stopped: KeePass is exiting");
					fStop();
					return;
				}
				if (DateTime.UtcNow >= dtEnd)
				{
					RestoreLog("done");
					fStop();
					return;
				}
				if (!bCheck) return;
				try
				{
					if (!mf.IsHandleCreated) return;
					if (GlobalWindowManager.WindowCount > 0) return; // e.g. a save prompt
					bool bTrayed = mf.IsTrayed();
					bool bMin = (mf.WindowState == FormWindowState.Minimized);
					bool bHidden = !mf.Visible;
					if (!bShownOnce || bTrayed || bMin || bHidden)
					{
						RestoreLog("state: trayed=" + bTrayed + " minimized=" + bMin + " hidden=" + bHidden +
							(bShownOnce ? " -> restore" : " -> show once"));
						bShownOnce = true;
						mf.EnsureVisibleForegroundWindow(true, true);
						RestoreLog("after: trayed=" + mf.IsTrayed() + " state=" + mf.WindowState + " visible=" + mf.Visible);
					}
					bCheck = false;
					if (bOpened)
					{
						RestoreLog("done: database opened");
						fStop();
					}
				}
				catch (Exception ex) { RestoreLog("error: " + ex.Message); }
			};
			t.Start();
		}

		private static void RestoreLog(string s)
		{
			Restarter.DebugLog("restore.log", s);
		}

		public override void Terminate()
		{
			Restarter.NotifyClosing();
			if (Restarter.IsRestarting) Restarter.TimeLog("plugins terminated");
			PluginsFormHook.Detach();
			UpdateCheckFormHook.Detach();
			UnhookMenus();
			if (g_host != null)
			{
				g_host.MainWindow.FormClosed -= OnMainFormClosed;
				g_host.MainWindow.FileOpened -= OnFileOpenedHint;
			}
			GlobalWindowManager.WindowRemoved -= OnWindowRemovedHint;
			if (Restarter.SelfUninstallScheduled) Settings.RemoveAll();
		}

		private void OnFileOpenedAfterRestart(object sender, KeePass.Forms.FileOpenedEventArgs e)
		{
			if (g_host != null) g_host.MainWindow.FileOpened -= OnFileOpenedAfterRestart;
			Restarter.TimeLog("database opened");
		}

		// ---- notice about KeePass' "Remember master password" option ----

		/// <summary>After a database was opened (the key prompt is gone then).</summary>
		private void OnFileOpenedHint(object sender, KeePass.Forms.FileOpenedEventArgs e)
		{
			PwDatabase pd = ((e != null) ? e.Database : null);
			ShowRememberPwHintLater(pd);
		}

		/// <summary>After KeePass' options dialog was closed: the option may
		/// just have been turned off.</summary>
		private void OnWindowRemovedHint(object sender, GwmWindowEventArgs e)
		{
			if ((e == null) || !(e.Form is KeePass.Forms.OptionsForm)) return;
			PwDatabase pd = null;
			try { pd = g_host.Database; } catch (Exception) { }
			ShowRememberPwHintLater(pd);
		}

		private static void ShowRememberPwHintLater(PwDatabase pd)
		{
			if (Restarter.RememberPwEnabled) { Settings.RememberPwHintShown = false; return; }
			if (Settings.RememberPwHintShown || (g_host == null) || Restarter.IsRestarting) return;
			try
			{
				g_host.MainWindow.BeginInvoke(new MethodInvoker(delegate { Restarter.ShowRememberPwHintIfNeeded(pd); }));
			}
			catch (Exception) { }
		}

		private void OnMainFormClosed(object sender, FormClosedEventArgs e)
		{
			if (Restarter.IsRestarting) Restarter.TimeLog("main window closed");
			Restarter.NotifyClosing();
		}

		public override ToolStripMenuItem GetMenuItem(PluginMenuType t)
		{
			// Normally KeeMan has no menu entry of its own: Tools > Plugins
			// opens it. Only if that could not be redirected (e.g. a future
			// KeePass version), offer an entry so the manager stays reachable.
			if ((t != PluginMenuType.Main) || (m_mrPlugins != null)) return null;

			ToolStripMenuItem tsmi = new ToolStripMenuItem(Str.MenuOpen);
			tsmi.Click += delegate(object s, EventArgs e) { OpenPlugins(false); };
			m_tsmiFallback = tsmi;
			UpdateMenuText();
			return tsmi;
		}

		// ---- Tools > Plugins and View > Change Language redirection ----

		private ToolStripMenuItem m_tsmiFallback = null;
		/// <summary>Tools > Plugins opens KeeMan's plugin window.</summary>
		private MenuRedirect m_mrPlugins = null;
		/// <summary>View > Change Language opens KeeMan's language window.</summary>
		private MenuRedirect m_mrLanguage = null;

		private delegate bool MenuGetter(Form mf, out ToolStripMenuItem tsmi, out EventHandler eh);

		/// <summary>A KeePass menu item whose own Click handler is replaced by KeeMan's.</summary>
		private sealed class MenuRedirect
		{
			public readonly ToolStripMenuItem Item;
			public readonly string OrigText;
			private readonly EventHandler m_ehOrig;
			private readonly EventHandler m_ehNew;

			private MenuRedirect(ToolStripMenuItem tsmi, EventHandler ehOrig, EventHandler ehNew)
			{
				this.Item = tsmi;
				this.OrigText = tsmi.Text;
				m_ehOrig = ehOrig;
				m_ehNew = ehNew;
			}

			/// <summary>Redirects the item; null if it or KeePass' handler is
			/// missing, or that handler could not be removed (then the menu is
			/// left alone).</summary>
			public static MenuRedirect Hook(MenuGetter fGet, EventHandler ehNew)
			{
				try
				{
					ToolStripMenuItem tsmi;
					EventHandler ehOrig;
					if (!fGet(g_host.MainWindow, out tsmi, out ehOrig)) return null;

					tsmi.Click -= ehOrig;
					if (KpReflection.HasClickHandler(tsmi, ehOrig)) return null;

					tsmi.Click += ehNew;
					return new MenuRedirect(tsmi, ehOrig, ehNew);
				}
				catch (Exception) { return null; }
			}

			public void Unhook()
			{
				try
				{
					this.Item.Click -= m_ehNew;
					this.Item.Click += m_ehOrig;
					this.Item.Text = this.OrigText;
				}
				catch (Exception) { }
			}
		}

		private void UnhookMenus()
		{
			if (m_mrPlugins != null) { m_mrPlugins.Unhook(); m_mrPlugins = null; }
			if (m_mrLanguage != null) { m_mrLanguage.Unhook(); m_mrLanguage = null; }
		}

		private void OnToolsPlugins(object sender, EventArgs e)
		{
			OpenPlugins(false);
		}

		private void OnChangeLanguage(object sender, EventArgs e)
		{
			OpenLanguages(false);
		}

		/// <summary>Shows the language window; returns true if KeePass should restart.</summary>
		internal static bool ShowLanguages(IWin32Window owner, bool bShowUpdates)
		{
			// As for the plugin window: status dialog first, the window appears
			// only once it is loaded
			bool bRestart = CatalogListForm.ShowWithStartupStatus(owner,
				delegate { return new LanguagesForm(bShowUpdates); });
			if (g_inst != null) g_inst.RecountUpdates();
			return bRestart;
		}

		internal static void OpenLanguages(bool bShowUpdates)
		{
			if (ShowLanguages(g_host.MainWindow, bShowUpdates)) Restarter.Restart();
		}

		private void UpdateMenuText()
		{
			string strUpd = ((m_nUpdates > 0) ? (" (" + Str.UpdatesAvailable(m_nUpdates) + ")") :
				string.Empty);
			if (m_mrPlugins != null) m_mrPlugins.Item.Text = m_mrPlugins.OrigText + strUpd;
			if (m_tsmiFallback != null) m_tsmiFallback.Text = Str.MenuOpen + strUpd;
			if (m_mrLanguage != null)
				m_mrLanguage.Item.Text = m_mrLanguage.OrigText + ((m_nLangUpdates > 0) ?
					(" (" + Str.UpdatesAvailable(m_nLangUpdates) + ")") : string.Empty);
		}

		/// <summary>Shows the plugin window; returns true if KeePass should restart.</summary>
		internal static bool ShowPlugins(IWin32Window owner, bool bShowUpdates)
		{
			// First the status dialog, then the window: building it takes a moment
			bool bRestart = CatalogListForm.ShowWithStartupStatus(owner,
				delegate { return new PluginsForm(bShowUpdates); });
			if (g_inst != null) g_inst.RecountUpdates();
			return bRestart;
		}

		internal static void OpenPlugins(bool bShowUpdates)
		{
			if (ShowPlugins(g_host.MainWindow, bShowUpdates)) Restarter.Restart();
		}

		private void RecountUpdates()
		{
			try
			{
				int n = Installed.Scan(Catalog.Current).Count(CanUpdate);
				List<CatalogPlugin> lLang = Languages.Current;
				if (lLang == null) lLang = Languages.Load(false);
				int nLang = ((lLang != null) ? Languages.Scan(lLang).Count(CanUpdate) : 0);
				m_nUpdates = n;
				m_nLangUpdates = nLang;
				UpdateMenuText();
			}
			catch (Exception) { }
		}

		private static bool CanUpdate(InstalledPlugin ip)
		{
			return ip.CanUpdate;
		}

		private void OnStartupDelayed()
		{
			bool bErrors;
			string strSummary;
			string res = Restarter.TakeLastResult(out bErrors, out strSummary);
			List<string> lRepos = Installer.TakeReleaseNotesRepos();
			bool bOnlyLang = Installer.TakeLanguagesOnly();
			// KeePass update: is the new version running? (Errors are reported below)
			bool bKeePass;
			string strMissed = KeePassUpdater.TakeMissedUpdate(out bKeePass);
			if ((strMissed != null) && !bErrors)
			{
				string strMsg = string.Format(Str.KpUpdateNotAppliedFmt, KeePassUpdater.VersionText(KeePassUpdater.RunningVersion), strMissed);
				MethodInvoker fShow = delegate { MessageService.ShowWarning(Str.KpUpdateTitle, strMsg); };
				Notifier.Show("KeeMan", strMsg, ToolTipIcon.Warning, fShow, fShow);
			}
			if (res != null)
			{
				// Click on the notification: details or the manager
				string strDetails = res;
				bool bKpUpdated = (bKeePass && (strMissed == null));
				if (bErrors)
				{
					MethodInvoker fShow = delegate { MessageService.ShowWarning(Str.ResultErrorsTitle, strDetails); };
					Notifier.Show("KeeMan", Str.NotifyAppliedErrors, ToolTipIcon.Warning, fShow, fShow);
				}
				else if (bKpUpdated || (lRepos.Count > 0))
				{
					// KeePass and/or plugins from GitHub updated: the click opens
					// their release notes
					ulong uKp = (bKpUpdated ? KeePassUpdater.RunningVersion : 0);
					MethodInvoker fNotes = delegate
					{
						if (bKpUpdated) KeePassUpdater.OpenReleaseNotes(uKp);
						OpenReleaseNotes(lRepos);
					};
					Notifier.Show("KeeMan", Notifier.FormatList(Str.NotifyAppliedNotes, strSummary), ToolTipIcon.Info,
						fNotes, delegate
						{
							if (MessageService.AskYesNo(strDetails + "\r\n\r\n" + Str.AskOpenReleaseNotes, Str.ResultTitle))
								fNotes();
						});
				}
				else
					Notifier.Show("KeeMan", Notifier.FormatList(bOnlyLang ? Str.NotifyAppliedLanguages : Str.NotifyApplied, strSummary),
						ToolTipIcon.Info, delegate { if (bOnlyLang) OpenLanguages(false); else OpenPlugins(false); },
						delegate { MessageService.ShowInfo(Str.ResultTitle, strDetails); });
			}

			// Follows KeePass' own "Check for update at KeePass startup" (Tools >
			// Options > Advanced); KeePass' update check covers plugins as well
			if (CheckOnStartup) CheckForUpdates(false);
		}

		private static bool CheckOnStartup
		{
			get
			{
				try { return KeePass.Program.Config.Application.Start.CheckForUpdate; }
				catch (Exception) { return false; }
			}
		}

		/// <summary>Opens the GitHub releases page of each repository ("owner/repo") in the browser.</summary>
		private static void OpenReleaseNotes(List<string> lRepos)
		{
			foreach (string r in lRepos)
			{
				Net.OpenWebUrl("https://github.com/" + r + "/releases/latest");
			}
		}

		/// <summary>Checks the catalog (and version files) for updates in the background.</summary>
		private void CheckForUpdates(bool bInteractive)
		{
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				List<CatalogPlugin> lCat = null;
				Exception exLoad = null;
				try { lCat = Catalog.Load(true); }
				catch (Exception ex) { exLoad = ex; }

				Invoke(delegate
				{
					if (lCat == null)
					{
						if (bInteractive)
							MessageService.ShowWarning(Str.CatalogLoadFailed, (exLoad != null) ? exLoad.Message : null);
						return;
					}

					List<InstalledPlugin> lInst = Installed.Scan(lCat);
					ThreadPool.QueueUserWorkItem(delegate(object o2)
					{
						List<KeyValuePair<InstalledPlugin, string>> lLive = null;
						try { lLive = Catalog.FetchLiveVersions(lInst); }
						catch (Exception) { }
						// KeePass translations (keepass.info); offline: the cached list
						List<InstalledPlugin> lLang = null;
						try { lLang = Languages.Scan(Languages.Load(true)); }
						catch (Exception) { }
						Invoke(delegate
						{
							Catalog.ApplyLiveVersions(lLive);
							if (lLang != null) lInst.AddRange(lLang);
							ReportUpdates(lInst, bInteractive);
						});
					});
				});
			});
		}

		/// <summary>Name in update messages; a translation by its file name (e.g. "German.lngx").</summary>
		private static string UpdateName(InstalledPlugin ip)
		{
			return (Languages.IsLanguage(ip) ? System.IO.Path.GetFileName(ip.FilePath) : ip.Name);
		}

		private void ReportUpdates(List<InstalledPlugin> lInst, bool bInteractive)
		{
			List<string> lNames = new List<string>(), lShort = new List<string>();
			StringBuilder sbSig = new StringBuilder();
			int nLang = 0;
			foreach (InstalledPlugin ip in lInst.Where(x => x.CanUpdate))
			{
				lNames.Add(UpdateName(ip) + " " + ip.Version + " → " + ip.AvailableVersion);
				lShort.Add(UpdateName(ip) + " " + ip.AvailableVersion);
				sbSig.Append(((ip.Catalog != null) ? ip.Catalog.Id : ip.Name) + "=" + ip.AvailableVersion + ";");
				if (Languages.IsLanguage(ip)) ++nLang;
			}
			m_nUpdates = lNames.Count - nLang;
			m_nLangUpdates = nLang;
			UpdateMenuText();
			// Only translations: the click opens the language window
			bool bOnlyLang = ((nLang > 0) && (nLang == lNames.Count));
			MethodInvoker fOpen = delegate
			{
				if (bOnlyLang) OpenLanguages(true);
				else OpenPlugins(true);
			};

			if (lNames.Count == 0)
			{
				if (bInteractive) MessageService.ShowInfo(Str.NoUpdates);
				return;
			}

			// At startup, only ask once per set of available updates.
			string sig = sbSig.ToString();
			if (!bInteractive && (sig == Settings.LastNotified)) return;
			Settings.LastNotified = sig;

			string strCount = Str.UpdatesAvailable(lNames.Count);
			string strAsk = strCount + ":\r\n\r\n" + string.Join("\r\n", lNames.ToArray()) + "\r\n\r\n" +
				Str.AskOpenManager;
			if (bInteractive)
			{
				if (MessageService.AskYesNo(strAsk, Str.UpdateManager)) fOpen();
				return;
			}

			// Click opens the manager with the "Updates available" filter.
			Notifier.Show("KeeMan", string.Format(Str.NotifyUpdates, strCount, string.Join(", ", lShort.ToArray())),
				ToolTipIcon.Info, delegate { fOpen(); },
				delegate { if (MessageService.AskYesNo(strAsk, Str.UpdateManager)) fOpen(); });
		}

		private static void Invoke(MethodInvoker f)
		{
			try
			{
				Form mf = g_host.MainWindow;
				if (mf == null || mf.IsDisposed) return;
				mf.BeginInvoke(f);
			}
			catch (Exception) { }
		}
	}
}

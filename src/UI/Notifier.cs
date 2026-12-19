using System;
using System.Collections.Generic;
using System.Windows.Forms;

using KeePass;
using KeePass.Forms;
using KeePass.UI;

namespace KeeMan.UI
{
	/// <summary>
	/// Non-blocking notifications via KeePass' tray icon (like KeePassFerry).
	/// Nothing has to be clicked away, and it works while the database is
	/// locked. Without a visible tray icon, a fallback (usually a dialog) runs
	/// once KeePass is idle: no other dialog open and a database unlocked, so
	/// it does not fight with the unlock prompt for the foreground.
	/// </summary>
	internal static class Notifier
	{
		private const int BalloonMs = 15000;
		private const int MaxTextLength = 250; // Windows truncates longer balloon texts

		/// <summary>
		/// string.Format(strFmt, list) with as many lines of the list (one per
		/// line) as fit into a balloon; the rest as "• … (+N)", so the text
		/// around the list (e.g. what a click does) is never cut off.
		/// </summary>
		public static string FormatList(string strFmt, string strLines)
		{
			List<string> l = new List<string>((strLines ?? string.Empty).Split(new char[] { '\n' },
				StringSplitOptions.RemoveEmptyEntries));
			int nDropped = 0;
			while (true)
			{
				string strList = string.Join("\n", l.ToArray());
				if (nDropped > 0) strList += ((strList.Length > 0) ? "\n" : string.Empty) + "\u2022 \u2026 (+" + nDropped + ")";
				string s = string.Format(strFmt, strList);
				if ((s.Length <= MaxTextLength) || (l.Count == 0)) return s;
				l.RemoveAt(l.Count - 1);
				++nDropped;
			}
		}

		public static void Show(string strTitle, string strText, ToolTipIcon icon, MethodInvoker fOnClick,
			MethodInvoker fFallback)
		{
			int nTicks = 0;
			Timer t = new Timer();
			t.Interval = 2000;
			t.Tick += delegate(object sender, EventArgs e)
			{
				MainForm mf = Program.MainForm;
				// Give up after ~30 minutes or when KeePass is closing
				bool bGiveUp = ((mf == null) || mf.IsDisposed || (++nTicks > 900));
				NotifyIcon ni = null;
				if (!bGiveUp)
				{
					try { ni = mf.MainNotifyIcon; }
					catch (Exception) { }
					if ((ni == null) || !ni.Visible)
					{
						ni = null;
						try
						{
							if ((GlobalWindowManager.WindowCount > 0) || !mf.IsAtLeastOneFileOpen() || mf.IsFileLocked(null))
								return; // wait until KeePass is idle
						}
						catch (Exception) { return; }
					}
				}

				t.Stop();
				t.Dispose();
				if (bGiveUp) return;
				if (ni != null) ShowBalloon(ni, strTitle, strText, icon, fOnClick);
				else if (fFallback != null) fFallback();
			};
			t.Start();
		}

		private static void ShowBalloon(NotifyIcon ni, string strTitle, string strText, ToolTipIcon icon,
			MethodInvoker fOnClick)
		{
			EventHandler ehClicked = null, ehClosed = null;
			MethodInvoker fUnhook = delegate
			{
				ni.BalloonTipClicked -= ehClicked;
				ni.BalloonTipClosed -= ehClosed;
			};
			ehClicked = delegate(object sender, EventArgs e)
			{
				fUnhook();
				if (fOnClick != null) fOnClick();
			};
			ehClosed = delegate(object sender, EventArgs e) { fUnhook(); };
			ni.BalloonTipClicked += ehClicked;
			ni.BalloonTipClosed += ehClosed;

			string s = (strText ?? string.Empty);
			if (s.Length > MaxTextLength) s = s.Substring(0, MaxTextLength - 1) + "…";
			ni.ShowBalloonTip(BalloonMs, strTitle, s, icon);
		}
	}
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

using KeePass.Resources;
using KeePass.UI;
using KeePass.Util;
using KeePassLib.Utility;

using KeeMan.Core;
using KeeMan.Infrastructure;

namespace KeeMan.Integration
{
	/// <summary>
	/// Completes KeePass' update check dialog (Help › Check for Updates):
	/// plugins whose version file failed (or that have none) get the version
	/// from KeeMan's catalog (plugin index, cached version
	/// files), and installed KeePass translations are added as a group.
	/// KeePass adds the window (WindowAdded) before building its list from
	/// m_lInfo, so changes there are drawn by KeePass itself.
	/// </summary>
	internal static class UpdateCheckFormHook
	{
		/// <summary>For tests: the last tooltip text shown.</summary>
		internal static string TestTipShown = null;

		public static void Attach()
		{
			GlobalWindowManager.WindowAdded += OnWindowAdded;
		}

		public static void Detach()
		{
			GlobalWindowManager.WindowAdded -= OnWindowAdded;
		}

		private static void OnWindowAdded(object sender, GwmWindowEventArgs e)
		{
			Form f = e.Form;
			if (!KpReflection.IsUpdateCheckForm(f)) return;
			try
			{
				List<UpdateComponentInfo> l = KpReflection.GetUpdateCheckInfo(f);
				if (l == null) return;

				CompletePlugins(l);
				AddLanguages(l);
				RedirectDoubleClick(f, l);
			}
			catch (Exception) { }
		}

		/// <summary>Plugins without a result from their version file: the catalog's version.</summary>
		private static void CompletePlugins(List<UpdateComponentInfo> l)
		{
			List<CatalogPlugin> lCat = Catalog.CurrentOrCached();
			if (lCat == null) return;
			CompletePlugins(l, Installed.Scan(lCat));
		}

		internal static void CompletePlugins(List<UpdateComponentInfo> l, List<InstalledPlugin> lInst)
		{
			foreach (UpdateComponentInfo uci in l)
			{
				if ((uci.Status != UpdateComponentStatus.DownloadFailed) && (uci.Status != UpdateComponentStatus.Unknown)) continue;
				if (uci.Category != KPRes.Plugins) continue;
				InstalledPlugin ip = FindInstalled(uci.Name, lInst);
				if (ip == null) continue;
				string strAvail = ip.AvailableVersion;
				if (string.IsNullOrEmpty(strAvail)) continue;
				ulong uAvail = ToKpVersion(strAvail);
				if (uAvail == 0) continue;
				uci.VerAvailable = uAvail;
				uci.Status = (ip.HasUpdate ? UpdateComponentStatus.NewVerAvailable : UpdateComponentStatus.UpToDate);
			}
		}

		private static InstalledPlugin FindInstalled(string strName, List<InstalledPlugin> lInst)
		{
			string strNorm = Matcher.Normalize(strName ?? string.Empty);
			foreach (InstalledPlugin ip in lInst)
			{
				if (string.Equals(ip.Name, strName, StringComparison.OrdinalIgnoreCase)) return ip;
			}
			if (strNorm.Length == 0) return null;
			foreach (InstalledPlugin ip in lInst)
			{
				if (Matcher.Normalize(ip.Name ?? string.Empty) == strNorm) return ip;
			}
			return null;
		}

		/// <summary>Adds the installed translations (group "KeePass translations").</summary>
		private static void AddLanguages(List<UpdateComponentInfo> l)
		{
			List<CatalogPlugin> lAvail = Languages.CurrentOrCached();
			List<InstalledPlugin> lInst = Languages.Scan(lAvail ?? new List<CatalogPlugin>());
			lInst.Sort(delegate(InstalledPlugin a, InstalledPlugin b) { return string.Compare(Title(a), Title(b), StringComparison.CurrentCultureIgnoreCase); });

			foreach (InstalledPlugin ip in lInst)
			{
				ulong uInst = ToKpVersion(ip.Version);
				UpdateComponentInfo uci = new UpdateComponentInfo(Title(ip), uInst, Languages.PageUrl, Str.LanguagesCategory);
				string strAvail = ((ip.Catalog != null) && ip.Catalog.CanDownload) ? ip.Catalog.Version : null;
				if (string.IsNullOrEmpty(strAvail)) uci.Status = UpdateComponentStatus.Unknown;
				else
				{
					uci.VerAvailable = ToKpVersion(strAvail);
					uci.Status = (ip.HasUpdate ? UpdateComponentStatus.NewVerAvailable : UpdateComponentStatus.UpToDate);
				}
				l.Add(uci);
			}
		}

		private static string Title(InstalledPlugin ip)
		{
			return ((ip.Catalog != null) ? ip.Catalog.Title : ip.Name);
		}

		/// <summary>KeePass' version number (4 x 16 bits).</summary>
		private static ulong ToKpVersion(string v)
		{
			if (string.IsNullOrEmpty(v)) return 0;
			List<long> lParts = VersionUtil.Parts(v);
			ulong u = 0;
			for (int k = 0; k < 4; ++k)
			{
				long p = ((k < lParts.Count) ? lParts[k] : 0);
				u = (u << 16) | (ulong)Math.Max(0, Math.Min(0xFFFF, p));
			}
			return u;
		}

		/// <summary>
		/// Double-click on a plugin or translation: closes the dialog and opens
		/// KeeMan's plugin or language window (with the update filter if that
		/// entry has an update). Other entries (KeePass): KeePass' own handler.
		/// </summary>
		private static void RedirectDoubleClick(Form f, List<UpdateComponentInfo> l)
		{
			ListView lv;
			EventHandler ehOrig;
			if (!KpReflection.GetUpdateCheckList(f, out lv, out ehOrig)) return;

			// Rows can be clicked: hand cursor over them (not over group headers)
			// and a tooltip that says what a click does. The list shows its own
			// item tooltips (ShowItemToolTips), which take over a tooltip set for
			// the whole control, so this one is shown explicitly after the delay.
			// A WinForms ToolTip swallows the first Show after it was created or
			// hidden, so Show is called twice.
			ToolTip tt = new ToolTip();
			Timer tmTip = new Timer();
			tmTip.Interval = Math.Max(100, SystemInformation.MouseHoverTime + 300);
			ListViewItem itTip = null;
			string strTip = null;
			bool bMsi = false, bMsiKnown = false;
			MethodInvoker fHideTip = delegate
			{
				tmTip.Stop();
				try { tt.Hide(lv); } catch (Exception) { }
			};
			tmTip.Tick += delegate(object s, EventArgs e)
			{
				tmTip.Stop();
				try
				{
					if (lv.IsDisposed || string.IsNullOrEmpty(strTip)) return;
					Point pt = lv.PointToClient(Control.MousePosition);
					if (!lv.ClientRectangle.Contains(pt)) return;
					ListViewItem it = lv.HitTest(pt).Item;
					if ((it == null) || (it != itTip)) return;
					int dy = ((Cursor.Current != null) ? Cursor.Current.Size.Height : 32) * 2 / 3;
					tt.Show(strTip, lv, pt.X, pt.Y + dy, 8000);
					tt.Show(strTip, lv, pt.X, pt.Y + dy, 8000);
					TestTipShown = strTip;
				}
				catch (Exception) { }
			};
			f.FormClosed += delegate(object s, FormClosedEventArgs e)
			{
				fHideTip();
				tmTip.Dispose();
				tt.Dispose();
			};
			lv.MouseMove += delegate(object s, MouseEventArgs e)
			{
				ListViewItem it = null;
				try { it = lv.HitTest(e.Location).Item; }
				catch (Exception) { }
				Cursor c = ((it != null) ? Cursors.Hand : Cursors.Default);
				if (lv.Cursor != c) lv.Cursor = c;
				if (it == itTip) return;
				itTip = it;
				fHideTip();
				strTip = null;
				try
				{
					if ((it != null) && !bMsiKnown && (FindKeePass(l, it) != null))
					{
						bMsi = (KeePassUpdater.DetectInstallKind() == KeePassInstallKind.Msi);
						bMsiKnown = true;
					}
					strTip = RowTip(l, it, bMsi);
				}
				catch (Exception) { }
				if (!string.IsNullOrEmpty(strTip)) tmTip.Start();
			};
			lv.MouseLeave += delegate(object s, EventArgs e)
			{
				lv.Cursor = Cursors.Default;
				itTip = null;
				fHideTip();
			};
			lv.MouseDown += delegate(object s, MouseEventArgs e) { fHideTip(); };

			lv.ItemActivate -= ehOrig;
			bool bBusy = false;
			EventHandler ehActivate = delegate(object sender, EventArgs e)
			{
				if (bBusy) return; // e.g. the KeePass update question is open
				bBusy = true;
				try { Activate(f, lv, l, ehOrig, sender, e); }
				finally { bBusy = false; }
			};
			// A single click is enough (Enter still works); the second click of
			// a double-click then does nothing more
			DateTime dtClick = DateTime.MinValue;
			lv.MouseClick += delegate(object sender, MouseEventArgs e)
			{
				if ((e.Button != MouseButtons.Left) || (Control.ModifierKeys != Keys.None)) return;
				ListViewItem it = null;
				try { it = lv.HitTest(e.Location).Item; }
				catch (Exception) { }
				if (it == null) return;
				dtClick = DateTime.UtcNow;
				if (!it.Selected) it.Selected = true;
				lv.BeginInvoke(new MethodInvoker(delegate { if (!lv.IsDisposed) ehActivate(lv, EventArgs.Empty); }));
			};
			lv.ItemActivate += delegate(object sender, EventArgs e)
			{
				if ((DateTime.UtcNow - dtClick).TotalMilliseconds <= SystemInformation.DoubleClickTime) return;
				ehActivate(sender, e);
			};
		}

		/// <summary>What a click on the row does (tooltip), or null.</summary>
		internal static string RowTip(List<UpdateComponentInfo> l, ListViewItem lvi, bool bMsi)
		{
			if (lvi == null) return null;
			UpdateComponentInfo uciKp = FindKeePass(l, lvi);
			if (uciKp != null)
				return (bMsi ? Str.UcTipKpDownloadPage : string.Format(Str.UcTipKpUpdateFmt,
					KeePassUpdater.VersionText(uciKp.VerAvailable)));
			UpdateComponentInfo uciRow = FindKeePassRow(l, lvi);
			if (uciRow != null)
				return ((uciRow.Status == UpdateComponentStatus.UpToDate) ? string.Format(Str.UcTipKpUpToDateFmt,
					KeePassUpdater.VersionText(KeePassUpdater.RunningVersion)) : null);

			string strGroup = ((lvi.Group != null) ? lvi.Group.Header : null);
			bool bLang = (strGroup == Str.LanguagesCategory), bPlugin = (strGroup == KPRes.Plugins);
			if (!bLang && !bPlugin) return null;
			bool bUpdate = RowHasUpdate(l, lvi, strGroup);
			if (bLang) return (bUpdate ? Str.UcTipLanguageUpdate : Str.UcTipLanguages);
			return (bUpdate ? Str.UcTipPluginUpdate : Str.UcTipPlugins);
		}

		/// <summary>Does the (last) entry of the row in its group have an update?</summary>
		private static bool RowHasUpdate(List<UpdateComponentInfo> l, ListViewItem lvi, string strGroup)
		{
			bool bUpdate = false;
			foreach (UpdateComponentInfo uci in l)
			{
				if ((uci.Name == lvi.Text) && (uci.Category == strGroup))
					bUpdate = (uci.Status == UpdateComponentStatus.NewVerAvailable);
			}
			return bUpdate;
		}

		/// <summary>Click/Enter on a row of the update check.</summary>
		private static void Activate(Form f, ListView lv, List<UpdateComponentInfo> l, EventHandler ehOrig,
			object sender, EventArgs e)
		{
			ListViewItem lvi = ((lv.SelectedItems.Count == 1) ? lv.SelectedItems[0] : null);
			string strGroup = (((lvi != null) && (lvi.Group != null)) ? lvi.Group.Header : null);
			bool bLang = (strGroup == Str.LanguagesCategory), bPlugin = (strGroup == KPRes.Plugins);

			// KeePass itself: newer version -> offer to install it; up to date
			// (as the check just found) -> say so instead of opening the website
			UpdateComponentInfo uciKp = FindKeePass(l, lvi);
			if (uciKp != null)
			{
				try { KeePassUpdater.Offer(f, uciKp.VerAvailable); }
				catch (Exception ex) { MessageService.ShowWarning(ex.Message); }
				return;
			}
			UpdateComponentInfo uciRow = FindKeePassRow(l, lvi);
			if ((uciRow != null) && (uciRow.Status == UpdateComponentStatus.UpToDate))
			{
				MessageService.ShowInfo(Str.KpUpdateTitle, string.Format(Str.KpUpToDateFmt,
					KeePassUpdater.VersionText(KeePassUpdater.RunningVersion)));
				return;
			}
			if (!bLang && !bPlugin) { ehOrig(sender, e); return; }

			bool bUpdate = RowHasUpdate(l, lvi, strGroup);
			f.FormClosed += delegate(object s2, FormClosedEventArgs e2)
			{
				MethodInvoker fOpen = delegate
				{
					try
					{
						if (bLang) KeeManExt.OpenLanguages(bUpdate);
						else KeeManExt.OpenPlugins(bUpdate);
					}
					catch (Exception ex) { MessageService.ShowWarning(ex.Message); }
				};
				Form fMain = KeePass.Program.MainForm;
				if ((fMain != null) && !fMain.IsDisposed) fMain.BeginInvoke(fOpen);
			};
			f.Close();
		}

		/// <summary>
		/// The KeePass entry of the clicked row if KeePass reports a newer,
		/// final (not pre-release) version than the running one; else null.
		/// </summary>
		private static UpdateComponentInfo FindKeePass(List<UpdateComponentInfo> l, ListViewItem lvi)
		{
			UpdateComponentInfo uci = FindKeePassRow(l, lvi);
			return (((uci != null) && (uci.Status == UpdateComponentStatus.NewVerAvailable) &&
				(uci.VerAvailable > KeePassUpdater.RunningVersion)) ? uci : null);
		}

		/// <summary>KeePass' own entry if the clicked row is it; else null.</summary>
		private static UpdateComponentInfo FindKeePassRow(List<UpdateComponentInfo> l, ListViewItem lvi)
		{
			if (lvi == null) return null;
			ListViewGroup g = lvi.Group;
			foreach (UpdateComponentInfo uci in l)
			{
				// KeePass' own entry: UpdateCheckEx.CompMain ("KeePass") in the category
				// PwDefs.ShortProductName ("KeePass"); a plugin of that name is in "Plugins"
				if ((uci.Name != "KeePass") || (uci.Category != "KeePass")) continue;
				if ((uci.Name != lvi.Text) || ((g != null) && (g.Header != uci.Category))) return null;
				return uci;
			}
			return null;
		}
	}
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

using KeePass;
using KeePass.UI;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Install;
using KeeMan.UI;

namespace KeeMan.Integration
{
	/// <summary>
	/// Integrates KeeMan into KeePass' own plugins dialog (Tools > Plugins):
	/// adds a "KeeMan..." button and an "Update" column.
	/// </summary>
	internal static class PluginsFormHook
	{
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
			if (!KpReflection.IsPluginsForm(f)) return;
			try
			{
				AddButton(f);
				f.Shown += delegate(object s, EventArgs ea) { AddUpdateColumn(f); };
			}
			catch (Exception) { }
		}

		private static void AddButton(Form f)
		{
			Control btnMore = KpReflection.FindControl(f, KpReflection.PluginsForm.BtnMore);
			Control btnFolder = KpReflection.FindControl(f, KpReflection.PluginsForm.BtnOpenFolder);
			Control btnClose = KpReflection.FindControl(f, KpReflection.PluginsForm.BtnClose);
			Control anchor = (btnFolder ?? btnMore);
			if (anchor == null) return;

			Button b = new Button();
			b.Name = "m_btnKeeMan";
			b.Text = Str.ButtonInPluginsForm;
			b.UseVisualStyleBackColor = true;
			b.Size = anchor.Size;
			b.Anchor = anchor.Anchor;
			b.Location = new Point(anchor.Right + DpiUtil.ScaleIntX(6), anchor.Top);
			if ((btnClose != null) && (btnClose.Parent == anchor.Parent) && (b.Right > btnClose.Left - 6) &&
				(btnClose.Top == anchor.Top))
			{
				// Not enough room next to the existing buttons: place it left of "Get More".
				Control left = (btnMore ?? anchor);
				b.Location = new Point(left.Left, left.Top);
				foreach (Control c in new Control[] { btnMore, btnFolder }.Where(x => x != null))
					c.Left += b.Width + DpiUtil.ScaleIntX(6);
			}
			b.Click += delegate(object s, EventArgs e)
			{
				bool bRestart = KeeManExt.ShowPlugins(f, false);
				if (bRestart)
				{
					f.FormClosed += delegate(object s2, FormClosedEventArgs e2)
					{
						Program.MainForm.BeginInvoke(new MethodInvoker(Restarter.Restart));
					};
					f.Close();
				}
			};
			anchor.Parent.Controls.Add(b);
			b.BringToFront();
		}

		/// <summary>Adds the latest version from the (cached) catalog to KeePass' plugin list.</summary>
		private static void AddUpdateColumn(Form f)
		{
			ListView lv = (KpReflection.FindControl(f, KpReflection.PluginsForm.List) as ListView);
			if (lv == null) return;

			List<CatalogPlugin> lCat = Catalog.CurrentOrCached();
			if (lCat == null) return;

			List<InstalledPlugin> lInst = Installed.Scan(lCat);
			ColumnHeader ch = lv.Columns.Add(Str.ColUpdate, DpiUtil.ScaleIntX(110));

			foreach (ListViewItem lvi in lv.Items)
			{
				InstalledPlugin ip = FindInstalled(lvi, lInst);
				string s = string.Empty;
				if (ip != null && ip.Catalog != null)
				{
					string avail = ip.AvailableVersion;
					if (ip.HasUpdate) s = "→ " + PluginsForm.DisplayVersion(avail);
					else if (!string.IsNullOrEmpty(avail)) s = "✓ " + Str.UpToDate;
				}
				while (lvi.SubItems.Count < ch.Index) lvi.SubItems.Add(string.Empty);
				lvi.SubItems.Add(s);
			}
		}

		private static InstalledPlugin FindInstalled(ListViewItem lvi, List<InstalledPlugin> l)
		{
			LoadedPlugin pi = (KpReflection.IsPluginInfo(lvi.Tag) ? KpReflection.FromPluginInfo(lvi.Tag) : null);
			foreach (InstalledPlugin ip in l)
			{
				if (pi != null)
				{
					string p = pi.DisplayFilePath;
					if (!string.IsNullOrEmpty(p) && string.Equals(p, ip.FilePath, StringComparison.OrdinalIgnoreCase))
						return ip;
					if (string.Equals(pi.FilePath, ip.FilePath, StringComparison.OrdinalIgnoreCase)) return ip;
				}
				else if (string.Equals(lvi.Text, ip.Name, StringComparison.OrdinalIgnoreCase)) return ip;
			}
			if (pi != null)
			{
				foreach (InstalledPlugin ip in l)
				{
					if (string.Equals(pi.Name, ip.Name, StringComparison.OrdinalIgnoreCase)) return ip;
				}
			}
			return null;
		}
	}
}

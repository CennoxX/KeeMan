using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using KeePass;
using KeePass.Resources;
using KeePassLib.Utility;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Install;

namespace KeeMan.UI
{
	internal sealed class PluginsForm : CatalogListForm
	{
		private ComboBox m_cmbGroup;
		private RichTextBox m_rtb;
		private Button m_btnUpdateAll;
		private GroupBox m_grpDesc;
		private ImageList m_ilIcons;
		private Label m_lblCacheSize;
		private CheckBox m_cbCacheDeleteOld;

		private List<CatalogPlugin> m_lCatalog = new List<CatalogPlugin>();
		private List<InstalledPlugin> m_lInstalled = new List<InstalledPlugin>();
		private List<PluginRow> m_lRows = new List<PluginRow>();
		private readonly ListFilter m_initialFilter;

		public PluginsForm(bool bShowUpdates)
		{
			m_nBannerWidth = -1;
			m_initialFilter = (bShowUpdates ? ListFilter.Updates : ListFilter.Installed);
			// Opened for updates (e.g. from the notification): "Update all"
			// gets the focus as soon as it is available
			m_bFocusUpdateAll = bShowUpdates;
			BuildUi();
		}

		protected override string DialogCaption { get { return Str.UpdateManager; } }
		protected override Image BannerImage { get { return KpImage("B48x48_BlockDevice"); } }
		protected override string BannerTitle { get { return KPRes.Plugins; } }
		protected override string BannerDescription { get { return Str.BannerDesc; } }

		private void BuildUi()
		{
			this.SuspendLayout();
			InitWindow(KPRes.Plugins, new Size(Sx(860), Sy(720)), new Size(Sx(640), Sy(560)));

			// ---- search row ----
			m_cmbGroup = new ComboBox();
			m_cmbGroup.DropDownStyle = ComboBoxStyle.DropDownList;
			m_cmbGroup.Width = Sx(180);
			m_cmbGroup.Margin = new Padding(0, Sy(3), Sx(6), 0);
			m_cmbGroup.SelectedIndexChanged += delegate(object s, EventArgs e) { if (!m_bFillingGroups) FillList(); };
			TableLayoutPanel top = CreateTopRow(Str.FilterAll, m_initialFilter, m_cmbGroup);

			// ---- plugin list ----
			Panel listPanel = CreateList(KPRes.Plugin, new int[] { 190, 75, 75, 130, 120 });
			m_ilIcons = m_lv.SmallImageList;
			m_lv.SelectedIndexChanged += delegate(object s, EventArgs e) { PostSelectionChanged(UpdateDetails); };
			m_lv.DoubleClick += delegate(object s, EventArgs e) { OnPrimaryAction(); };
			m_lv.Resize += delegate(object s, EventArgs e) { FitAuthorColumn(); };

			// ---- description (details + plugin actions) ----
			m_grpDesc = new GroupBox();
			m_grpDesc.Dock = DockStyle.Fill;
			m_grpDesc.Padding = new Padding(Sx(8), Sy(4), Sx(8), Sy(6));

			m_rtb = new RichTextBox();
			m_rtb.Dock = DockStyle.Fill;
			m_rtb.ReadOnly = true;
			// Links are set by KeeMan (web addresses and similar plugins): the
			// automatic detection would remove links that are no web address
			m_rtb.DetectUrls = false;
			m_rtb.BorderStyle = BorderStyle.None;
			m_rtb.BackColor = SystemColors.Control;
			m_rtb.LinkClicked += delegate(object s, LinkClickedEventArgs e)
			{
				// A similar plugin: select it in the list; otherwise a web address
				string id;
				// After the click is handled: selecting rewrites the details box,
				// which must not happen while it is still processing the click
				if (m_dDetailLinks.TryGetValue(e.LinkText ?? string.Empty, out id))
					SafeInvoke(delegate { SelectPlugin(id); });
				else Net.OpenWebUrl(e.LinkText);
			};

			m_grpDesc.Controls.Add(m_rtb);
			Panel descPanel = Pad(m_grpDesc, DockStyle.Bottom, Sy(180), new Padding(Sx(10), 0, Sx(10), Sy(4)));

			// ---- plugin cache (as in KeePass' plugins dialog) ----
			GroupBox grpCache = new GroupBox();
			grpCache.Text = Str.PluginCache;
			grpCache.Dock = DockStyle.Fill;
			// One line: cache size | delete old files | [Clear]
			TableLayoutPanel tCache = new TableLayoutPanel();
			tCache.Dock = DockStyle.Fill;
			tCache.ColumnCount = 3;
			tCache.RowCount = 1;
			tCache.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			tCache.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			tCache.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			m_lblCacheSize = new Label();
			m_lblCacheSize.AutoSize = true;
			m_lblCacheSize.Anchor = AnchorStyles.Left;
			m_lblCacheSize.Margin = new Padding(Sx(3), 0, Sx(16), 0);
			m_cbCacheDeleteOld = new CheckBox();
			m_cbCacheDeleteOld.Text = Str.PluginCacheDeleteOld;
			m_cbCacheDeleteOld.AutoSize = true;
			m_cbCacheDeleteOld.Anchor = AnchorStyles.Left;
			Button btnClearCache = MakeButton(Str.PluginCacheClear, OnClearCache);
			btnClearCache.Anchor = AnchorStyles.Right;
			tCache.Controls.Add(m_lblCacheSize, 0, 0);
			tCache.Controls.Add(m_cbCacheDeleteOld, 1, 0);
			tCache.Controls.Add(btnClearCache, 2, 0);
			grpCache.Controls.Add(tCache);
			Panel cachePanel = Pad(grpCache, DockStyle.Bottom, Sy(58), new Padding(Sx(10), 0, Sx(10), Sy(6)));

			// ---- bottom bar ----
			Button btnFolder = MakeButton(Str.BtnOpenFolder, OnOpenFolder);
			// Plugin action: Install / Uninstall / Undo, or Website for plugins
			// without download
			m_btnInstall = MakeButton(Str.BtnInstall, OnInstallButton);
			// Update: "Update" for the selected plugins, "Update all" when
			// several updates exist and none is selected; hidden otherwise
			m_btnUpdateAll = MakeButton(Str.BtnUpdateAll, OnUpdateAll);
			TableLayoutPanel bottom = CreateBottomBar(btnFolder, m_btnInstall, m_btnUpdateAll);

			AddLayout(listPanel, bottom, top, descPanel, cachePanel);
			HookWindowEvents();

			this.ResumeLayout(true);
			UpdateButtons();
		}

		protected override void OnWindowLoad()
		{
			UpdateCacheInfo();
		}

		protected override void OnWindowClosed()
		{
			try
			{
				if (m_cbCacheDeleteOld.Enabled)
					Program.Config.Application.Start.PluginCacheDeleteOld = m_cbCacheDeleteOld.Checked;
			}
			catch (Exception) { }
		}

		/// <summary>Always checks online (also on F5).</summary>
		protected override void ReloadData()
		{
			LoadData(true);
		}

		/// <summary>Focus logic for "Update all" needs the visible window.</summary>
		protected override void OnRevealed()
		{
			UpdateButtons();
		}

		/// <summary>The window becomes visible once the first update check is done.</summary>
		protected override void OnBusyChanged(bool bBusy)
		{
			if (!bBusy) Reveal();
		}

		private void UpdateCacheInfo()
		{
			m_lblCacheSize.Text = Str.PluginCacheSize + " \u2026";
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				string strSize = "?";
				try { strSize = StrUtil.FormatDataSize(KeePass.Plugins.PlgxCache.GetUsedCacheSize()); }
				catch (Exception) { }
				SafeInvoke(delegate { m_lblCacheSize.Text = Str.PluginCacheSize + " " + strSize + "."; });
			});
			try
			{
				m_cbCacheDeleteOld.Checked = Program.Config.Application.Start.PluginCacheDeleteOld;
				m_cbCacheDeleteOld.Enabled = !KeePass.App.Configuration.AppConfigEx.IsOptionEnforced(
					Program.Config.Application.Start, "PluginCacheDeleteOld");
			}
			catch (Exception) { }
		}

		private void OnClearCache(object sender, EventArgs e)
		{
			Program.Config.Application.Start.PluginCacheClearOnce = true;
			MessageService.ShowInfo(KPRes.PluginCacheClearInfo);
		}

		private void OnOpenFolder(object sender, EventArgs e)
		{
			OpenFolder(Installed.PluginsDirectory);
		}

		// ------------------------------------------------------------ data

		/// <summary>The known catalog (loaded or cached; null if none), read on a
		/// worker thread while the window is built: checking the cache's
		/// attestation takes a moment.</summary>
		private readonly Task<List<CatalogPlugin>> m_tCached =
			Task.Factory.StartNew<List<CatalogPlugin>>(Catalog.CurrentOrCached);

		private void LoadData(bool bOnline)
		{
			if (m_bBusy) return;

			// Show what is known right away (loaded or cached catalog), then
			// refresh online in the background.
			bool bCachePending = false;
			if (m_lRows.Count == 0)
			{
				bCachePending = !m_tCached.IsCompleted;
				if (!bCachePending) ApplyCatalog(m_tCached.Result);
			}

			SetBusy(true, null);
			m_bLoading = true;
			ShowBusyStatus((m_lCatalog.Count > 0), Str.LoadingCatalog);

			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				List<CatalogPlugin> l = null;
				Exception exLoad = null;
				if (bCachePending)
				{
					List<CatalogPlugin> lCached = m_tCached.Result;
					SafeInvoke(delegate
					{
						ApplyCatalog(lCached);
						ShowBusyStatus((m_lCatalog.Count > 0), Str.LoadingCatalog);
					});
				}
				if (TestLoadDelayMs > 0) Thread.Sleep(TestLoadDelayMs);
				try
				{
					l = (bOnline ? null : Catalog.Current);
					if (l == null) l = Catalog.Load(true);
				}
				catch (Exception ex) { exLoad = ex; }

				SafeInvoke(delegate
				{
					ApplyCatalog(l);
					LoadIcons();
					if (exLoad != null)
					{
						SetBusy(false, Str.CatalogLoadFailed + " " + exLoad.Message);
						return;
					}
					ShowBusyStatus((m_lCatalog.Count > 0), Str.CheckingVersions);

					// Second phase: live version files of installed plugins
					List<InstalledPlugin> lInst = m_lInstalled;
					ThreadPool.QueueUserWorkItem(delegate(object o2)
					{
						// Always: also covers plugins outside the catalog
						List<KeyValuePair<InstalledPlugin, string>> lLive = null;
						try { lLive = Catalog.FetchLiveVersions(lInst); }
						catch (Exception) { }
						SafeInvoke(delegate
						{
							Catalog.ApplyLiveVersions(lLive);
							FillList();
							SetBusy(false, null);
							UpdateStatusText();
						});
					});
				});
			});
		}

		/// <summary>Takes the catalog (if loaded), scans the installed plugins and refills the list.</summary>
		private void ApplyCatalog(List<CatalogPlugin> l)
		{
			if (l != null) m_lCatalog = l;
			m_lInstalled = Installed.Scan(m_lCatalog);
			RebuildRows();
			FillGroups();
			FillList();
		}

		private void RebuildRows()
		{
			List<PluginRow> l = new List<PluginRow>();
			Dictionary<CatalogPlugin, InstalledPlugin> d = new Dictionary<CatalogPlugin, InstalledPlugin>();
			foreach (InstalledPlugin ip in m_lInstalled.Where(x => x.Catalog != null)) d[ip.Catalog] = ip;
			foreach (CatalogPlugin cp in m_lCatalog)
			{
				PluginRow r = new PluginRow();
				r.Cat = cp;
				InstalledPlugin ip;
				if (d.TryGetValue(cp, out ip)) r.Inst = ip;
				l.Add(r);
			}
			foreach (InstalledPlugin ip in m_lInstalled.Where(x => x.Catalog == null))
			{
				PluginRow r = new PluginRow();
				r.Inst = ip;
				l.Add(r);
			}
			m_lRows = l;
		}

		private bool m_bFillingGroups = false;

		private void FillGroups()
		{
			SortedDictionary<string, bool> groups = new SortedDictionary<string, bool>(StringComparer.CurrentCultureIgnoreCase);
			foreach (CatalogPlugin cp in m_lCatalog) groups[cp.Group] = true;

			List<string> lNew = new List<string>();
			lNew.Add(Str.AllCategories);
			lNew.AddRange(groups.Keys);

			// Unchanged: keep the box as it is (no flicker, no extra list refill)
			if (m_cmbGroup.Items.Cast<object>().Select(o => o as string).SequenceEqual(lNew, StringComparer.Ordinal)) return;

			string strSel = m_cmbGroup.SelectedItem as string;
			m_bFillingGroups = true;
			try
			{
				m_cmbGroup.BeginUpdate();
				m_cmbGroup.Items.Clear();
				foreach (string g in lNew) m_cmbGroup.Items.Add(g);
				int iSel = ((strSel != null) ? m_cmbGroup.Items.IndexOf(strSel) : -1);
				m_cmbGroup.SelectedIndex = ((iSel >= 0) ? iSel : 0);
				m_cmbGroup.EndUpdate();
			}
			finally { m_bFillingGroups = false; }
		}

		/// <summary>Stable identity of a row across reloads (rows are re-created).</summary>
		private static string RowKey(PluginRow r)
		{
			string k = ((r.Cat != null) ? ("c:" + r.Cat.Id) : ("i:" + r.Inst.FilePath));
			return k.ToLowerInvariant();
		}

		private sealed class ListEntry
		{
			public PluginRow Row;
			public string Key;
			public string[] Cells;
			public int Style; // 0 normal, 1 bold (update), 2 italic (pending)
			public int Image;
			public string ToolTip;
		}

		/// <summary>Is the row in the chosen group, filter and search?</summary>
		private static bool IsShown(PluginRow r, string group, ListFilter f, string[] terms)
		{
			if ((group != null) && !string.Equals(r.Group, group, StringComparison.Ordinal)) return false;
			if (f == ListFilter.Installed && r.Inst == null) return false;
			if (f == ListFilter.Updates && !r.CanUpdate) return false;
			if (f == ListFilter.NotInstalled && r.Inst != null) return false;
			if (f == ListFilter.Pending && r.Pending == null) return false;
			return r.Matches(terms);
		}

		/// <summary>
		/// Shows the rows that match the search and filters. If the same plugins
		/// are already listed, only changed cells are updated in place (no
		/// clearing, no flicker); the list is rebuilt only when rows come or go.
		/// The selection is kept by plugin, not by object.
		/// </summary>
		protected override void FillList()
		{
			if (m_lv == null) return;

			HashSet<string> selKeys = new HashSet<string>();
			foreach (PluginRow r in SelectedRows()) selKeys.Add(RowKey(r));

			string[] terms = SearchTerms();
			string group = ((m_cmbGroup.SelectedIndex > 0) ? (m_cmbGroup.SelectedItem as string) : null);
			ListFilter f = this.CurrentFilter;

			List<ListEntry> lWanted = new List<ListEntry>();
			foreach (PluginRow r in m_lRows.Where(x => IsShown(x, group, f, terms)))
			{
				ListEntry le = new ListEntry();
				le.Row = r;
				le.Key = RowKey(r);
				le.Cells = new string[] { r.Title,
					((r.Inst != null) ? DisplayVersion(r.InstalledVersion) : string.Empty),
					DisplayVersion(r.AvailableVersion),
					r.Author, r.Status };
				le.Style = ((r.Pending != null) ? 2 : (r.CanUpdate ? 1 : 0));
				le.Image = IconIndex(r);
				le.ToolTip = r.ShortDescription;
				lWanted.Add(le);
			}

			// Same plugins already listed? Then update in place.
			Dictionary<string, ListViewItem> dItems = new Dictionary<string, ListViewItem>();
			foreach (ListViewItem lvi in m_lv.Items)
			{
				PluginRow r = (lvi.Tag as PluginRow);
				if (r != null) dItems[RowKey(r)] = lvi;
			}
			bool bSameSet = (dItems.Count == lWanted.Count) && (m_lv.Items.Count == lWanted.Count) &&
				lWanted.All(le => dItems.ContainsKey(le.Key));

			if (bSameSet) UpdateItemsInPlace(lWanted, dItems);
			else RebuildItems(lWanted, selKeys);

			// Details only when the shown plugin or its data changed
			PluginRow rSel = this.SelectedRow;
			if ((rSel == null) || (DetailsSignature(rSel) != m_strDetailsSig)) UpdateDetails();
			else UpdateButtons();
			UpdateStatusText();
		}

		private void UpdateItemsInPlace(List<ListEntry> lWanted, Dictionary<string, ListViewItem> dItems)
		{
			bool bChanged = false, bSortChanged = false;
			foreach (ListEntry le in lWanted)
			{
				ListViewItem lvi = dItems[le.Key];
				lvi.Tag = le.Row; // new data objects, same plugin
				for (int i = 0; i < le.Cells.Length; ++i)
				{
					string strOld = ((i < lvi.SubItems.Count) ? lvi.SubItems[i].Text : null);
					if (string.Equals(strOld, le.Cells[i], StringComparison.Ordinal)) continue;
					if (!bChanged) { m_lv.BeginUpdate(); bChanged = true; }
					if (i < lvi.SubItems.Count) lvi.SubItems[i].Text = le.Cells[i];
					else lvi.SubItems.Add(le.Cells[i]);
					if (i == m_iSortColumn) bSortChanged = true;
				}
				Font fWanted = StyleFont(le.Style);
				if (!object.ReferenceEquals(lvi.Font, fWanted) && !lvi.Font.Equals(fWanted))
				{
					if (!bChanged) { m_lv.BeginUpdate(); bChanged = true; }
					lvi.Font = fWanted;
				}
				if (lvi.ImageIndex != le.Image) lvi.ImageIndex = le.Image;
				if (lvi.ToolTipText != le.ToolTip) lvi.ToolTipText = le.ToolTip;
			}
			if (!bChanged) return;
			if (bSortChanged) m_lv.Sort();
			ResizeColumns();
			m_lv.EndUpdate();
		}

		private void RebuildItems(List<ListEntry> lWanted, HashSet<string> selKeys)
		{
			m_lv.BeginUpdate();
			m_lv.Items.Clear();
			foreach (ListEntry le in lWanted)
			{
				ListViewItem lvi = new ListViewItem(le.Cells[0]);
				for (int i = 1; i < le.Cells.Length; ++i) lvi.SubItems.Add(le.Cells[i]);
				lvi.ImageIndex = le.Image;
				lvi.Tag = le.Row;
				lvi.ToolTipText = le.ToolTip;
				if (le.Style != 0) lvi.Font = StyleFont(le.Style);
				if (selKeys.Contains(le.Key)) lvi.Selected = true;
				m_lv.Items.Add(lvi);
			}
			m_lv.ShowItemToolTips = true;
			m_lv.ListViewItemSorter = CreateComparer();
			m_lv.Sort();
			ResizeColumns();
			m_lv.EndUpdate();
		}

		private string m_strDetailsSig = null;

		/// <summary>Everything the details pane shows of a row, to detect changes.</summary>
		private static string DetailsSignature(PluginRow r)
		{
			if (r == null) return null;
			CatalogPlugin cp = r.Cat;
			PendingChange pc = r.Pending;
			// string[] overload: Join(string, object[]) returns "" if the first element is null
			return string.Join("|", new string[] { RowKey(r), r.Status, r.InstalledVersion, r.AvailableVersion,
				(cp != null) ? string.Join("|", new string[] { cp.Description, cp.Note, cp.Website, cp.SourceCode,
					cp.ResolvedDownloadUrl, cp.UpdateUrl, string.Join(",", cp.Similar.ToArray()),
					cp.Released.HasValue ? cp.Released.Value.ToString("yyyy-MM-dd") : null, cp.Discontinued.ToString() }) : null,
				(r.Inst != null) ? (r.Inst.Description + "|" + r.Inst.FilePath) : null,
				((pc != null) && (pc.Hash != null)) ? pc.Hash.ToString() : null });
		}

		protected override string StatusText()
		{
			int nInst = m_lRows.Count(r => r.Inst != null), nUpd = m_lRows.Count(r => r.CanUpdate);
			string s = "KeeMan " + KeeManExt.VersionString + " · " + string.Format(Str.CatalogFmt, Str.PluginsAvailable(m_lCatalog.Count), nInst, Str.UpdateCount(nUpd));
			// While loading the cache is shown on purpose: not "offline" (yet)
			if (Catalog.IsFromCache && !m_bBusy) s += " (" + Str.CatalogOffline + ")";
			return StatusSuffix(s, false);
		}

		private List<PluginRow> SelectedRows()
		{
			return SelectedTags<PluginRow>();
		}

		private PluginRow SelectedRow
		{
			get
			{
				List<PluginRow> l = SelectedRows();
				return ((l.Count > 0) ? l[0] : null);
			}
		}

		// ------------------------------------------------------------ details

		private void AppendText(string text, FontStyle st, float fSizeDelta)
		{
			if (string.IsNullOrEmpty(text)) return;
			m_rtb.SelectionStart = m_rtb.TextLength;
			m_rtb.SelectionLength = 0;
			Font f = m_rtb.Font;
			// The control copies the font into its text; the object can go right away
			using (Font fSel = new Font(f.FontFamily, f.Size + fSizeDelta, st)) m_rtb.SelectionFont = fSel;
			int iStart = m_rtb.TextLength;
			m_rtb.AppendText(text);

			// Web addresses in the text become links
			bool bAny = false;
			foreach (System.Text.RegularExpressions.Match m in g_rxUrl.Matches(text))
			{
				string u = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '\'', '"');
				if (u.Length == 0) continue;
				m_rtb.Select(iStart + m.Index, u.Length);
				SetSelectionLink(m_rtb, true);
				bAny = true;
			}
			if (bAny)
			{
				m_rtb.Select(m_rtb.TextLength, 0);
				SetSelectionLink(m_rtb, false);
			}
		}

		private static readonly System.Text.RegularExpressions.Regex g_rxUrl =
			new System.Text.RegularExpressions.Regex(@"https?://[^\s<>""]+",
			System.Text.RegularExpressions.RegexOptions.IgnoreCase);

		// Links to other plugins in the details pane (link text -> catalog id)
		private readonly Dictionary<string, string> m_dDetailLinks = new Dictionary<string, string>(StringComparer.Ordinal);

		/// <summary>Appends a link that selects the plugin with this catalog id.</summary>
		private void AppendPluginLink(string text, string id)
		{
			int iStart = m_rtb.TextLength;
			AppendText(text, FontStyle.Regular, 0);
			m_rtb.Select(iStart, m_rtb.TextLength - iStart);
			SetSelectionLink(m_rtb, true);
			m_rtb.Select(m_rtb.TextLength, 0);
			SetSelectionLink(m_rtb, false); // text appended later is no link
			m_dDetailLinks[text] = id;
		}

		[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential,
			CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
		private struct CHARFORMAT2
		{
			public int cbSize; public uint dwMask; public uint dwEffects; public int yHeight; public int yOffset;
			public int crTextColor; public byte bCharSet; public byte bPitchAndFamily;
			[System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
			public string szFaceName;
			public short wWeight; public short sSpacing; public int crBackColor; public int lcid; public int dwReserved;
			public short sStyle; public short wKerning; public byte bUnderlineType; public byte bAnimation;
			public byte bRevAuthor; public byte bReserved1;
		}

		[System.Runtime.InteropServices.DllImport("user32.dll")]
		private static extern IntPtr SendMessage(IntPtr hWnd, int nMsg, IntPtr wParam, ref CHARFORMAT2 cf);

		/// <summary>Sets or clears the link effect (CFE_LINK) of the selection.</summary>
		private static void SetSelectionLink(RichTextBox rtb, bool bLink)
		{
			const int EM_SETCHARFORMAT = 0x0444, SCF_SELECTION = 1;
			const uint CFM_LINK = 0x20, CFE_LINK = 0x20;
			CHARFORMAT2 cf = new CHARFORMAT2();
			cf.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(CHARFORMAT2));
			cf.dwMask = CFM_LINK;
			cf.dwEffects = (bLink ? CFE_LINK : 0);
			try { SendMessage(rtb.Handle, EM_SETCHARFORMAT, (IntPtr)SCF_SELECTION, ref cf); }
			catch (Exception) { }
		}

		/// <summary>
		/// Selects a plugin in the list by catalog id. Search, category and
		/// filter are reset if they hide it.
		/// </summary>
		private void SelectPlugin(string id)
		{
			Func<PluginRow, bool> fIsIt = delegate(PluginRow r)
			{
				return (r.Cat != null) && string.Equals(r.Cat.Id, id, StringComparison.OrdinalIgnoreCase);
			};
			ListViewItem lvi = FindItem(fIsIt);
			if (lvi == null)
			{
				m_tbSearch.Text = string.Empty;
				m_cmbGroup.SelectedIndex = 0;
				m_cmbFilter.SelectedIndex = (int)ListFilter.All;
				FillList();
				lvi = FindItem(fIsIt);
			}
			if (lvi == null) return;
			m_lv.BeginUpdate();
			foreach (ListViewItem x in m_lv.SelectedItems) x.Selected = false;
			lvi.Selected = true;
			lvi.Focused = true;
			m_lv.EndUpdate();
			lvi.EnsureVisible();
			m_lv.Focus();
		}

		private void AppendField(string label, string value)
		{
			if (string.IsNullOrEmpty(value)) return;
			AppendText(label + ": ", FontStyle.Bold, 0);
			AppendText(value + "\n", FontStyle.Regular, 0);
		}

		private void UpdateDetails()
		{
			UpdateButtons();
			m_rtb.Clear();
			m_dDetailLinks.Clear();
			PluginRow r = this.SelectedRow;
			m_strDetailsSig = DetailsSignature(r);
			m_grpDesc.Text = ((r != null) ? r.Title : string.Empty);
			if (r == null) return;

			CatalogPlugin cp = r.Cat;
			InstalledPlugin ip = r.Inst;

			// Start with the description; name, versions, author and status
			// are already shown in the list.
			// Without a description in the plugin index: the plugin's own
			// AssemblyDescription (as read by KeePass).
			string desc = ((cp != null) ? cp.Description : null);
			if (string.IsNullOrEmpty(desc) || (desc.Trim().Length == 0))
				desc = ((ip != null) ? ip.Description : null);
			if (!string.IsNullOrEmpty(desc) && (desc.Trim().Length > 0)) AppendText(desc.Trim() + "\n\n", FontStyle.Regular, 0);

			PendingChange pc = r.Pending;
			if ((pc != null) && (pc.Hash != null))
			{
				AppendField(Str.IntegrityLabel, pc.Hash.ToString());
				AppendText("\n", FontStyle.Regular, 0);
			}
			if ((cp != null) && !string.IsNullOrEmpty(cp.Note))
			{
				AppendText(Str.Note + "\n", FontStyle.Bold, 0);
				AppendText(cp.Note.Trim() + "\n\n", FontStyle.Regular, 0);
			}

			if ((cp != null) && (cp.Similar.Count > 0))
			{
				// Each similar plugin is a link that selects it in the list
				AppendText(Str.Similar + ": ", FontStyle.Bold, 0);
				for (int i = 0; i < cp.Similar.Count; ++i)
				{
					if (i > 0) AppendText(", ", FontStyle.Regular, 0);
					CatalogPlugin s = Catalog.FindById(m_lCatalog, cp.Similar[i]);
					if (s != null) AppendPluginLink(s.Title, s.Id);
					else AppendText(cp.Similar[i], FontStyle.Regular, 0);
				}
				AppendText("\n", FontStyle.Regular, 0);
			}

			if (cp != null)
			{
				string strChanged = (cp.Released.HasValue ? cp.Released.Value.ToShortDateString() : null);
				if (cp.Discontinued)
					strChanged = ((strChanged != null) ? (strChanged + " (" + Str.Discontinued + ")") : Str.Discontinued);
				AppendField(Str.LastChanged, strChanged);
				AppendField(Str.Website, cp.Website);
				// {major}.{minor}... filled in like the download (null if unknown)
				AppendField(Str.SourceCode, VersionUtil.FillTemplate(cp.SourceCode, cp.Version));
			}
			if (ip != null) AppendField(Str.InstalledFile, ip.FilePath);

			m_rtb.SelectionStart = 0;
			try { m_rtb.ScrollToCaret(); }
			catch (System.Runtime.InteropServices.COMException) { } // box busy (E_PENDING): it is at the top anyway
		}

		protected override void UpdateButtonsCore()
		{
			bool bIdle = !m_bBusy;

			// The action button follows the first selected plugin: a staged
			// change can be undone, an installed plugin uninstalled, others
			// installed. Plugins with only a website get "Website" instead of
			// a disabled "Install" (otherwise the website is in the details).
			PluginRow p = this.SelectedRow;
			PendingChange pc = ((p != null) ? p.Pending : null);
			if (pc != null) SetInstallMode(InstallMode.Undo);
			else if ((p != null) && (p.Inst != null)) SetInstallMode(InstallMode.Uninstall);
			else if ((p != null) && !p.CanDownload && (WebsiteOf(p) != null)) SetInstallMode(InstallMode.Website);
			else SetInstallMode(InstallMode.Install);
			bool bCanDownload = ((p != null) && p.CanDownload);
			m_btnInstall.Enabled = ((m_installMode == InstallMode.Website) || (bIdle &&
				((m_installMode != InstallMode.Install) || bCanDownload)));

			// "Update" for selected plugins with an update; without such a
			// selection "Update all", but only if there really are several
			m_bUpdateSelected = SelectedRows().Any(IsUpdatable);
			int nUpdates = m_lRows.Count(IsUpdatable);
			m_btnUpdateAll.Text = (m_bUpdateSelected ? Str.BtnUpdate : Str.BtnUpdateAll);
			m_btnUpdateAll.Visible = (m_bUpdateSelected || (nUpdates >= 2));
			m_btnUpdateAll.Enabled = bIdle;

			// Without pending changes the button just restarts KeePass
			UpdateApplyButton();

			// Opened for updates: focus the update button, as long as the focus
			// is still untouched in the empty search box. A single update gets
			// selected, so the button offers it as "Update".
			if (m_bFocusUpdateAll && bIdle && (nUpdates > 0) && m_bRevealed)
			{
				m_bFocusUpdateAll = false;
				if ((this.ActiveControl == m_tbSearch) && (m_tbSearch.TextLength == 0))
				{
					if ((nUpdates == 1) && (m_lv.SelectedItems.Count == 0)) SelectFirst<PluginRow>(IsUpdatable);
					if (m_btnUpdateAll.Visible) m_btnUpdateAll.Focus();
				}
			}
		}

		private bool m_bFocusUpdateAll = false;
		private bool m_bUpdateSelected = false;

		private static bool IsUpdatable(PluginRow r)
		{
			return ((r != null) && r.CanUpdate && (r.Pending == null));
		}

		private static string WebsiteOf(PluginRow r)
		{
			if ((r == null) || (r.Cat == null)) return null;
			if (!string.IsNullOrEmpty(r.Cat.Website)) return r.Cat.Website;
			return (!string.IsNullOrEmpty(r.Cat.SourceCode) ? r.Cat.SourceCode : null);
		}

		// Column indices
		private const int ColName = 0, ColVersion = 1, ColAvailable = 2, ColAuthor = 3, ColStatus = 4;

		/// <summary>
		/// Sizes the columns to their content: name, versions and status as
		/// wide as needed, the author column takes the remaining width. The
		/// description is shown as tooltip.
		/// </summary>
		private void ResizeColumns()
		{
			if (m_lv.Columns.Count < 5) return;
			int pad = Sx(16);
			int icon = m_ilIcons.ImageSize.Width;
			// KeeTheme draws the list itself (OwnerDraw) and shrinks the text area
			// of the first column by (icon + 6 px) on both sides, so the right
			// side needs the same space again.
			int themeExtra = (m_lv.OwnerDraw ? (icon + 6) : 0);
			m_lv.Columns[ColName].Width = Math.Max(Sx(120), Math.Min(Sx(360), MeasureColumn(ColName) + icon + themeExtra + pad));
			m_lv.Columns[ColVersion].Width = MeasureColumn(ColVersion) + pad;
			m_lv.Columns[ColAvailable].Width = MeasureColumn(ColAvailable) + pad;
			m_lv.Columns[ColStatus].Width = MeasureColumn(ColStatus) + pad;
			FitAuthorColumn();
		}

		private void FitAuthorColumn()
		{
			if (m_lv.Columns.Count < 5) return;
			int used = 0;
			for (int i = 0; i < m_lv.Columns.Count; ++i)
			{
				if (i != ColAuthor) used += m_lv.Columns[i].Width;
			}
			int w = m_lv.ClientSize.Width - used - SystemInformation.VerticalScrollBarWidth;
			m_lv.Columns[ColAuthor].Width = Math.Max(MeasureColumn(ColAuthor) + Sx(16), w);
		}

		/// <summary>Widest text in a column (header included), in pixels.</summary>
		private int MeasureColumn(int iCol)
		{
			int w = TextRenderer.MeasureText(m_lv.Columns[iCol].Text, m_lv.Font).Width;
			foreach (ListViewItem lvi in m_lv.Items)
			{
				if (iCol >= lvi.SubItems.Count) continue;
				Font f = ((lvi.Font != null) ? lvi.Font : m_lv.Font);
				w = Math.Max(w, TextRenderer.MeasureText(lvi.SubItems[iCol].Text, f).Width);
			}
			return w;
		}

		private readonly Dictionary<string, int> m_dIconIndex = new Dictionary<string, int>();

		/// <summary>
		/// Display only, like KeePass' update check: trailing zero parts are
		/// dropped, but at least two parts are kept ("1.0.0" -> "1.0",
		/// "2.3.0.0" -> "2.3", "5" stays "5"). Unknown version: "?".
		/// </summary>
		internal static string DisplayVersion(string v)
		{
			if (string.IsNullOrEmpty(v) || (v.Trim().Length == 0)) return "?";
			List<string> parts = new List<string>(v.Trim().Split('.'));
			while ((parts.Count > 2) && IsZeroPart(parts[parts.Count - 1]))
				parts.RemoveAt(parts.Count - 1);
			return string.Join(".", parts.ToArray());
		}

		private static bool IsZeroPart(string p)
		{
			return ((p.Length > 0) && (p.Trim('0').Length == 0));
		}

		/// <summary>
		/// The plugin's own small icon if installed, otherwise the icon from the
		/// plugin index (once cached), otherwise KeePass' default icon.
		/// </summary>
		private int IconIndex(PluginRow r)
		{
			string key;
			Image img = null;
			int i;
			bool bOwnIcon = ((r.Inst != null) && (r.Inst.SmallIcon != null));
			if (!bOwnIcon && (r.Cat != null) && (r.Cat.IconSha256 != null))
			{
				key = "cat:" + r.Cat.IconSha256;
				if (m_dIconIndex.TryGetValue(key, out i)) return i;
				using (Image imgCat = Catalog.GetIcon(r.Cat))
				{
					if (imgCat != null)
					{
						m_ilIcons.Images.Add(ScaleIcon(imgCat, m_ilIcons.ImageSize));
						i = m_ilIcons.Images.Count - 1;
						m_dIconIndex[key] = i;
						return i;
					}
				}
			}

			if (bOwnIcon)
			{
				key = "inst:" + r.Inst.FilePath;
				img = r.Inst.SmallIcon;
			}
			else key = "B16x16_BlockDevice"; // KeePass' default plugin icon

			if (m_dIconIndex.TryGetValue(key, out i)) return i;
			if (img == null) img = KpImage(key);
			if (img == null) return -1;
			m_ilIcons.Images.Add(img);
			i = m_ilIcons.Images.Count - 1;
			m_dIconIndex[key] = i;
			return i;
		}

		/// <summary>
		/// The 32x32 index icon in the list's size (16x16 at 100 %). Icons that
		/// are 16x16 pixel art doubled (each 2x2 block one color) are halved
		/// pixel-exact, others smoothly.
		/// </summary>
		private static Image ScaleIcon(Image img, Size sz)
		{
			Bitmap bmp = new Bitmap(sz.Width, sz.Height);
			Bitmap bmpSrc = (img as Bitmap);
			if ((img.Width == sz.Width * 2) && (img.Height == sz.Height * 2) && IsDoubled(bmpSrc))
			{
				// Pixel copy: drawing would round semi-transparent colors
				for (int y = 0; y < sz.Height; ++y)
				{
					for (int x = 0; x < sz.Width; ++x) bmp.SetPixel(x, y, bmpSrc.GetPixel(x * 2, y * 2));
				}
				return bmp;
			}
			using (Graphics g = Graphics.FromImage(bmp))
			{
				g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
				g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
				g.DrawImage(img, new Rectangle(0, 0, sz.Width, sz.Height));
			}
			return bmp;
		}

		private static bool IsDoubled(Bitmap bmp)
		{
			if ((bmp == null) || ((bmp.Width % 2) != 0) || ((bmp.Height % 2) != 0)) return false;
			for (int y = 0; y < bmp.Height; y += 2)
			{
				for (int x = 0; x < bmp.Width; x += 2)
				{
					Color c = bmp.GetPixel(x, y);
					if ((bmp.GetPixel(x + 1, y) != c) || (bmp.GetPixel(x, y + 1) != c) || (bmp.GetPixel(x + 1, y + 1) != c))
						return false;
				}
			}
			return true;
		}

		/// <summary>Icons not cached yet: downloaded in the background, then shown.</summary>
		private void LoadIcons()
		{
			List<CatalogPlugin> l = m_lCatalog;
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				int n = 0;
				try { n = Catalog.DownloadMissingIcons(l); }
				catch (Exception) { }
				if (n > 0) SafeInvoke(delegate { if (!m_bBusy) FillList(); });
			});
		}

		// ------------------------------------------------------------ actions

		private void OnPrimaryAction()
		{
			PluginRow r = this.SelectedRow;
			if (r == null || m_bBusy) return;
			if (r.Pending != null) return;
			if (r.Inst == null && r.CanDownload) StageSelected(false);
			else if (r.CanUpdate) StageSelected(true);
		}

		/// <summary>Stages install (or update) of the selection; then the restart is next.</summary>
		private void StageSelected(bool bUpdate)
		{
			Stage(SelectedRows().Where(r => (r.Pending == null) && r.CanDownload &&
				(bUpdate ? r.CanUpdate : (r.Inst == null))).ToList(), FocusApply);
		}

		/// <summary>"Update" (selected plugins) or "Update all".</summary>
		private void OnUpdateAll(object sender, EventArgs e)
		{
			if (m_bUpdateSelected) { StageSelected(true); return; }
			// Next step is the restart: Enter (or a click next to it) applies
			Stage(m_lRows.Where(IsUpdatable).ToList(), FocusApply);
		}

		/// <param name="fDone">Called on the UI thread after staging (not if nothing was staged).</param>
		private void Stage(List<PluginRow> l, Action fDone)
		{
			if (l.Count == 0 || m_bBusy) return;

			l.RemoveAll(r => (r.Inst != null) && r.Inst.IsInstallerManaged &&
				!MessageService.AskYesNo(r.Title + ":\r\n" + Str.InstallerManagedUpdate, Str.UpdateManager, false));
			if (l.Count == 0) return;

			StageInBackground(l, delegate(PluginRow r) { return r.Title; },
				delegate(PluginRow r)
				{
					Func<HashResult, bool> fAsk = delegate(HashResult hr)
					{
						return AskOnUiThread(Installer.MismatchQuestion(r.Cat, hr));
					};
					return Installer.Stage(r.Cat, r.Inst, fAsk, AskOnUiThread);
				}, null, fDone);
		}

		private void OnInstallButton(object sender, EventArgs e)
		{
			if (m_installMode == InstallMode.Install) StageSelected(false);
			else if (m_installMode == InstallMode.Uninstall) UninstallSelected();
			else if (m_installMode == InstallMode.Website) Net.OpenWebUrl(WebsiteOf(this.SelectedRow));
			else UndoSelected();
		}

		/// <summary>Undoes the staged changes of the selection.</summary>
		private void UndoSelected()
		{
			foreach (PendingChange pc in SelectedRows().Select(r => r.Pending).Where(x => x != null))
				Installer.Remove(pc);
			FillList();
			FocusApply();
		}

		private void UninstallSelected()
		{
			List<string> errors = new List<string>();
			// Uninstalling KeeMan itself is confirmed first
			foreach (PluginRow r in SelectedRows().Where(x => (x.Inst != null) && (x.Pending == null) &&
				(!x.Inst.IsSelf || MessageService.AskYesNo(Str.ConfirmUninstallSelf, Str.UpdateManager, false))))
			{
				try { Installer.Add(Installer.CreateUninstall(r.Inst)); }
				catch (Exception ex) { errors.Add(r.Title + ":\r\n" + ex.Message); }
			}
			FillList();
			ShowErrors(errors);
			FocusApply();
		}
	}
}

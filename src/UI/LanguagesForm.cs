using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using KeePass;
using KeePass.Resources;
using KeePass.UI;
using KeePassLib.Interfaces;
using KeePassLib.Utility;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Install;

namespace KeeMan.UI
{
	/// <summary>
	/// KeeMan's replacement of KeePass' language dialog (View › Change
	/// Language): installed and available translations, with search and
	/// status filter; install, update, remove and activate them.
	/// </summary>
	internal sealed class LanguagesForm : CatalogListForm
	{
		/// <summary>One line: a translation (available and/or installed), or the built-in English.</summary>
		private sealed class LangRow
		{
			public CatalogPlugin Cat;
			public InstalledPlugin Inst;
			public bool IsEnglish;

			/// <summary>Value of KeePass' LanguageFile setting for this language ("" for English).</summary>
			public string FileName
			{
				get
				{
					if (this.IsEnglish) return string.Empty;
					if (this.Inst != null) return System.IO.Path.GetFileName(this.Inst.FilePath);
					return Languages.FileNameOf(this.Cat);
				}
			}

			public string Title
			{
				get
				{
					if (this.IsEnglish) return "English";
					return ((this.Cat != null) ? this.Cat.Title : this.Inst.Name);
				}
			}

			public PendingChange Pending
			{
				get { return (this.IsEnglish ? null : Installer.FindPending(this.Cat, this.Inst)); }
			}

			public bool HasUpdate
			{
				get { return ((this.Inst != null) && this.Inst.CanUpdate); }
			}

			public bool IsInstalled
			{
				get { return (this.IsEnglish || (this.Inst != null)); }
			}
		}

		private Button m_btnActivate;
		private Button m_btnUpdate;    // Update (selection) / Update all

		private List<CatalogPlugin> m_lAvailable = new List<CatalogPlugin>();
		private List<LangRow> m_lRows = new List<LangRow>();
		private bool m_bFocusUpdate;
		private bool m_bHasKeyboardIcon = false;

		/// <summary>Language KeePass runs with (its LanguageFile setting at
		/// startup); changing the setting takes effect after a restart.</summary>
		internal static string RunningLanguageFile = null;

		/// <summary>Staged changes that also changed the active language:
		/// (language before, language set) - undo restores the one before.</summary>
		private readonly Dictionary<PendingChange, KeyValuePair<string, string>> m_dActiveChange =
			new Dictionary<PendingChange, KeyValuePair<string, string>>();

		private static string ConfiguredLanguageFile
		{
			get
			{
				try { return (Program.Config.Application.LanguageFile ?? string.Empty); }
				catch (Exception) { return string.Empty; }
			}
			set
			{
				try { Program.Config.Application.LanguageFile = (value ?? string.Empty); }
				catch (Exception) { }
			}
		}

		private static string Running
		{
			get { return (RunningLanguageFile ?? ConfiguredLanguageFile); }
		}

		/// <summary>The language setting was changed (takes effect on restart).</summary>
		private static bool LanguageChanged
		{
			get { return !string.Equals(ConfiguredLanguageFile, Running, StringComparison.OrdinalIgnoreCase); }
		}

		public LanguagesForm(bool bShowUpdates)
		{
			m_bFocusUpdate = bShowUpdates;
			BuildUi(bShowUpdates ? ListFilter.Updates : ListFilter.Installed);
		}

		protected override string DialogCaption { get { return KPRes.SelectLanguage; } }
		protected override Image BannerImage { get { return KpImage("B48x48_Keyboard_Layout"); } }
		protected override string BannerTitle { get { return KPRes.SelectLanguage; } }
		protected override string BannerDescription { get { return KPRes.SelectLanguageDesc; } }

		/// <summary>A changed language setting also needs a restart.</summary>
		protected override bool HasChangesToApply
		{
			get { return ((Installer.PendingCount > 0) || LanguageChanged); }
		}

		private void BuildUi(ListFilter fInitial)
		{
			this.SuspendLayout();
			InitWindow(KPRes.SelectLanguage, new Size(Sx(760), Sy(560)), new Size(Sx(600), Sy(420)));

			TableLayoutPanel top = CreateTopRow(Str.FilterAllLanguages, fInitial);

			// ---- list ----
			Panel listPanel = CreateList(Str.ColLanguage, new int[] { 190, 80, 80, 200, 140 });
			Image img = KpImage("B16x16_Keyboard_Layout");
			if (img != null) { m_lv.SmallImageList.Images.Add(img); m_bHasKeyboardIcon = true; } // without a flag
			m_lv.SelectedIndexChanged += delegate(object s, EventArgs e) { PostSelectionChanged(UpdateButtons); };
			m_lv.DoubleClick += delegate(object s, EventArgs e) { if (m_btnActivate.Enabled) OnActivate(null, EventArgs.Empty); };

			// ---- bottom bar ----
			Button btnFolder = MakeButton(Str.BtnOpenFolder, OnOpenFolder);
			m_btnActivate = MakeButton(Str.BtnActivate, OnActivate);
			m_btnInstall = MakeButton(Str.BtnInstall, OnInstallButton);
			m_btnUpdate = MakeButton(Str.BtnUpdateAll, OnUpdate);
			TableLayoutPanel bottom = CreateBottomBar(btnFolder, m_btnActivate, m_btnInstall, m_btnUpdate);

			AddLayout(listPanel, bottom, top);
			HookWindowEvents();

			this.ResumeLayout(true);
		}

		/// <summary>What is known right away (cache), then online in the background (Shown).</summary>
		protected override void OnWindowLoad()
		{
			m_bCachePending = !m_tCached.IsCompleted;
			ApplyLanguages(m_bCachePending ? null : m_tCached.Result);
		}

		/// <summary>The known translations (loaded or cached; null if none), read
		/// on a worker thread while the window is built.</summary>
		private readonly Task<List<CatalogPlugin>> m_tCached =
			Task.Factory.StartNew<List<CatalogPlugin>>(Languages.CurrentOrCached);
		/// <summary><see cref="m_tCached"/> is not shown yet.</summary>
		private bool m_bCachePending = false;

		/// <summary>Takes the translations (if loaded) and refills the list.</summary>
		private void ApplyLanguages(List<CatalogPlugin> l)
		{
			if (l != null) m_lAvailable = l;
			RebuildRows();
			FillList();
		}

		protected override void ReloadData()
		{
			LoadData();
		}

		protected override void OnRevealed()
		{
			FocusUpdateIfWanted(); // needs the visible window
		}

		protected override int CompareText(string a, string b)
		{
			return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
		}

		/// <summary>English (built-in) always first.</summary>
		protected override int SortRank(ListViewItem lvi)
		{
			LangRow r = (lvi.Tag as LangRow);
			return (((r != null) && r.IsEnglish) ? 0 : 1);
		}

		private void LoadData()
		{
			if (m_bBusy) return;
			SetBusy(true, null);
			m_bLoading = true;
			ShowBusyStatus((m_lRows.Count > 1), Str.LoadingLanguages);
			bool bCachePending = m_bCachePending;
			m_bCachePending = false;
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				List<CatalogPlugin> l = null;
				if (bCachePending)
				{
					List<CatalogPlugin> lCached = m_tCached.Result;
					SafeInvoke(delegate
					{
						ApplyLanguages(lCached);
						ShowBusyStatus((m_lRows.Count > 1), Str.LoadingLanguages);
					});
				}
				if (TestLoadDelayMs > 0) Thread.Sleep(TestLoadDelayMs);
				try { l = Languages.Load(true); }
				catch (Exception) { }
				SafeInvoke(delegate
				{
					ApplyLanguages(l);
					SetBusy(false, null);
					UpdateStatusText();
					if (m_bRevealed) FocusUpdateIfWanted();
					else Reveal();
					LoadFlags();
				});
			});
		}

		/// <summary>Flags not cached yet: downloaded in the background, then shown.</summary>
		private void LoadFlags()
		{
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				int n = 0;
				try { n = Languages.DownloadMissingFlags(); }
				catch (Exception) { }
				if (n > 0) SafeInvoke(delegate { if (!m_bBusy) FillList(); });
			});
		}

		/// <summary>Key of the row's flag in the image list (added on first use), or null.</summary>
		private string FlagImageKey(LangRow r)
		{
			string strKey = "flag:" + Key(r);
			ImageList il = m_lv.SmallImageList;
			if (il.Images.ContainsKey(strKey)) return strKey;
			using (Image imgFlag = Languages.GetFlag(r.IsEnglish ? null : r.Cat))
			{
				if (imgFlag == null) return null;
				try
				{
				// Flags are 31x21: scaled to the icon width, centered vertically
				Size sz = il.ImageSize;
				Bitmap bmp = new Bitmap(sz.Width, sz.Height);
				using (Graphics g = Graphics.FromImage(bmp))
				{
					g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
					g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
					int h = Math.Max(1, Math.Min(sz.Height, (int)Math.Round(sz.Width * (double)imgFlag.Height / imgFlag.Width)));
					g.DrawImage(imgFlag, new Rectangle(0, (sz.Height - h) / 2, sz.Width, h));
				}
				il.Images.Add(strKey, bmp);
				return strKey;
			}
				catch (Exception) { return null; }
			}
		}

		private void RebuildRows()
		{
			List<CatalogPlugin> lAvail = new List<CatalogPlugin>(m_lAvailable);
			List<InstalledPlugin> lInst = Languages.Scan(lAvail); // adds entries for installed ones not on the page
			List<LangRow> l = new List<LangRow>();
			LangRow rEn = new LangRow();
			rEn.IsEnglish = true;
			l.Add(rEn);
			foreach (CatalogPlugin cp in lAvail)
			{
				LangRow r = new LangRow();
				r.Cat = cp;
				foreach (InstalledPlugin ip in lInst)
				{
					if (ip.Catalog == cp) { r.Inst = ip; break; }
				}
				l.Add(r);
			}
			m_lRows = l;
		}

		private bool IsActiveConfigured(LangRow r)
		{
			return string.Equals(r.FileName, ConfiguredLanguageFile, StringComparison.OrdinalIgnoreCase);
		}

		private bool IsRunning(LangRow r)
		{
			return string.Equals(r.FileName, Running, StringComparison.OrdinalIgnoreCase);
		}

		private string StatusOf(LangRow r)
		{
			PendingChange pc = r.Pending;
			if (pc != null) return PendingStatus(pc);
			if (IsActiveConfigured(r)) return (IsRunning(r) ? KPRes.Active : Str.StPendingActivate);
			if (r.HasUpdate) return Str.StUpdate;
			if (r.IsInstalled) return Str.StInstalled;
			return Str.StNotInstalled;
		}

		private bool Matches(LangRow r, string[] terms, ListFilter f)
		{
			switch (f)
			{
				case ListFilter.Installed: if (!r.IsInstalled) return false; break;
				case ListFilter.Updates: if (!r.HasUpdate) return false; break;
				case ListFilter.NotInstalled: if (r.IsInstalled) return false; break;
				case ListFilter.Pending: if ((r.Pending == null) && !(IsActiveConfigured(r) && LanguageChanged)) return false; break;
			}
			if (terms.Length == 0) return true;
			string hay = (r.Title + " " + r.FileName + " " + AuthorOf(r) +
				" " + ((r.Inst != null) ? (r.Inst.Description + " " + r.Inst.Author) : string.Empty)).ToLowerInvariant();
			return MatchesAll(hay, terms);
		}

		private static string AuthorOf(LangRow r)
		{
			if (r.IsEnglish) return "Dominik Reichl"; // KeePass' own texts
			return ((r.Cat != null) ? string.Join(", ", r.Cat.Authors.ToArray()) : string.Empty);
		}

		private static string Key(LangRow r)
		{
			return (r.IsEnglish ? "en" : r.FileName.ToLowerInvariant());
		}

		protected override void FillList()
		{
			HashSet<string> selKeys = new HashSet<string>();
			foreach (LangRow r in SelectedRows()) selKeys.Add(Key(r));

			string[] terms = SearchTerms();
			ListFilter f = this.CurrentFilter;

			m_lv.BeginUpdate();
			m_lv.Items.Clear();
			foreach (LangRow r in m_lRows.Where(x => Matches(x, terms, f)))
			{
				string strInst = (r.IsEnglish ? KPRes.BuiltInU : ((r.Inst != null) ? (r.Inst.Version ?? "?") : string.Empty));
				string strAvail = ((!r.IsEnglish && (r.Cat != null) && r.Cat.CanDownload) ? r.Cat.Version : string.Empty);
				string strAuthor = AuthorOf(r);
				ListViewItem lvi = new ListViewItem(new string[] { r.Title, strInst, strAvail, strAuthor, StatusOf(r) });
				// ImageIndex, not ImageKey: owner-drawing themes (e.g. KeeTheme) read only the index
				string strFlag = FlagImageKey(r);
				int iFlag = ((strFlag != null) ? m_lv.SmallImageList.Images.IndexOfKey(strFlag) : -1);
				lvi.ImageIndex = ((iFlag >= 0) ? iFlag : (m_bHasKeyboardIcon ? 0 : -1));
				lvi.Tag = r;
				if ((r.Inst != null) && !string.IsNullOrEmpty(r.Inst.Description)) lvi.ToolTipText = r.Inst.Description;
				if (IsActiveConfigured(r)) lvi.Font = StyleFont(1);
				else if (r.Pending != null) lvi.Font = StyleFont(2);
				if (selKeys.Contains(Key(r))) lvi.Selected = true;
				m_lv.Items.Add(lvi);
			}
			m_lv.ListViewItemSorter = CreateComparer();
			m_lv.Sort();
			m_lv.EndUpdate();
			UpdateButtons();
			UpdateStatusText();
		}

		private List<LangRow> SelectedRows()
		{
			return SelectedTags<LangRow>();
		}

		private int CountUpdates()
		{
			return m_lRows.Count(IsUpdatable);
		}

		private static bool IsUpdatable(LangRow r)
		{
			return (r.HasUpdate && (r.Pending == null));
		}

		/// <summary>
		/// Only the buttons that make sense for the selection: not installed:
		/// Install; with an update: only Update; installed: Activate (if not
		/// active) and Uninstall; staged or just activated: Undo. "Update all"
		/// for several updates.
		/// </summary>
		protected override void UpdateButtonsCore()
		{
			List<LangRow> l = SelectedRows();
			bool bAnyPending = false, bAnyUpdate = false, bAnyInstalled = false, bAnyDownload = false;
			foreach (LangRow x in l)
			{
				if (x.Pending != null) bAnyPending = true;
				else if (x.HasUpdate) bAnyUpdate = true;
				else if (x.IsInstalled) { if (!x.IsEnglish) bAnyInstalled = true; }
				else if ((x.Cat != null) && x.Cat.CanDownload) bAnyDownload = true;
			}

			// Activate: one installed language without update that is not active yet
			LangRow r = ((l.Count == 1) ? l[0] : null);
			m_btnActivate.Visible = ((r != null) && r.IsInstalled && (r.Pending == null) && !r.HasUpdate &&
				!IsActiveConfigured(r));

			bool bInstallVisible = true;
			if (bAnyPending) SetInstallMode(InstallMode.Undo);
			else if ((r != null) && IsActivatedOnly(r)) SetInstallMode(InstallMode.UndoActivate);
			else if (bAnyUpdate) bInstallVisible = false; // only "Update"
			else if (bAnyInstalled) SetInstallMode(InstallMode.Uninstall);
			else if (bAnyDownload) SetInstallMode(InstallMode.Install);
			else bInstallVisible = false;
			m_btnInstall.Visible = bInstallVisible;

			bool bUpdateSelected = (bAnyUpdate && !bAnyPending);
			m_btnUpdate.Text = (bUpdateSelected ? Str.BtnUpdate : Str.BtnUpdateAll);
			m_btnUpdate.Tag = bUpdateSelected;
			m_btnUpdate.Visible = (bUpdateSelected || (!bAnyPending && (CountUpdates() >= 2)));

			m_btnActivate.Enabled = m_btnInstall.Enabled = m_btnUpdate.Enabled = !m_bBusy;
			// As in the plugin window: "Apply & Restart" with changes, otherwise "Restart KeePass"
			UpdateApplyButton();
		}

		protected override string StatusText()
		{
			int nAvail = m_lRows.Count(r => !r.IsEnglish && (r.Cat != null) && r.Cat.CanDownload);
			int nInst = m_lRows.Count(r => !r.IsEnglish && (r.Inst != null));
			return StatusSuffix(string.Format(Str.LanguagesStatusFmt, nAvail, nInst, Str.UpdateCount(CountUpdates())),
				Languages.IsFromCache);
		}

		/// <summary>Opened for updates: focus "Update (all)" (one update: select it).</summary>
		private void FocusUpdateIfWanted()
		{
			// After loading (shown early: the cache may be outdated), and only
			// as long as the focus is still untouched in the empty search box
			if (!m_bFocusUpdate || !m_bRevealed || m_bBusy) return;
			m_bFocusUpdate = false;
			if ((this.ActiveControl != m_tbSearch) || (m_tbSearch.TextLength > 0)) return;
			if ((m_lv.SelectedItems.Count == 0) && (CountUpdates() == 1)) SelectFirst<LangRow>(r => r.HasUpdate);
			UpdateButtons();
			if (m_btnUpdate.Visible && m_btnUpdate.Enabled) m_btnUpdate.Focus();
		}

		// ------------------------------------------------------------ actions

		private void OnActivate(object sender, EventArgs e)
		{
			List<LangRow> l = SelectedRows();
			if ((l.Count != 1) || !m_btnActivate.Visible) return;
			ConfiguredLanguageFile = l[0].FileName;
			FillList();
			FocusApply();
		}

		private void OnInstallButton(object sender, EventArgs e)
		{
			if (m_installMode == InstallMode.Undo) UndoSelected();
			else if (m_installMode == InstallMode.UndoActivate) UndoActivate();
			else if (m_installMode == InstallMode.Uninstall) UninstallSelected();
			else
			{
				Stage(SelectedRows().Where(r => !r.IsEnglish && (r.Inst == null) && (r.Pending == null) &&
					(r.Cat != null) && r.Cat.CanDownload).ToList());
			}
		}

		private void OnUpdate(object sender, EventArgs e)
		{
			bool bSelected = ((m_btnUpdate.Tag is bool) && (bool)m_btnUpdate.Tag);
			Stage((bSelected ? SelectedRows() : m_lRows).Where(IsUpdatable).ToList());
		}

		private void UndoSelected()
		{
			foreach (PendingChange pc in SelectedRows().Select(r => r.Pending).Where(x => x != null))
			{
				Installer.Remove(pc);
				KeyValuePair<string, string> kvp;
				if (m_dActiveChange.TryGetValue(pc, out kvp))
				{
					// Only if no other language was chosen since
					if (string.Equals(ConfiguredLanguageFile, kvp.Value, StringComparison.OrdinalIgnoreCase))
						ConfiguredLanguageFile = kvp.Key;
					m_dActiveChange.Remove(pc);
				}
			}
			FillList();
			FocusApply();
		}

		/// <summary>
		/// The language was chosen with "Activate" (takes effect on restart):
		/// not the running one, and not set by a staged change (that one is
		/// undone with its change).
		/// </summary>
		private bool IsActivatedOnly(LangRow r)
		{
			if ((r.Pending != null) || !IsActiveConfigured(r) || !LanguageChanged) return false;
			foreach (KeyValuePair<string, string> kvp in m_dActiveChange.Values)
			{
				if (string.Equals(kvp.Value, ConfiguredLanguageFile, StringComparison.OrdinalIgnoreCase)) return false;
			}
			return true;
		}

		/// <summary>Back to the language KeePass is running with.</summary>
		private void UndoActivate()
		{
			List<LangRow> l = SelectedRows();
			if ((l.Count != 1) || !IsActivatedOnly(l[0])) return;
			ConfiguredLanguageFile = Running;
			FillList();
			FocusApply();
		}

		private void UninstallSelected()
		{
			List<string> errors = new List<string>();
			foreach (LangRow r in SelectedRows().Where(x => !x.IsEnglish && (x.Inst != null) && (x.Pending == null)))
			{
				try
				{
					PendingChange pc = Installer.CreateUninstall(r.Inst);
					Installer.Add(pc);
					// The active language is removed: KeePass starts in English
					if (IsActiveConfigured(r)) SetActive(pc, string.Empty);
				}
				catch (Exception ex) { errors.Add(r.Title + ":\r\n" + ex.Message); }
			}
			FillList();
			ShowErrors(errors);
			FocusApply();
		}

		private void Stage(List<LangRow> l)
		{
			StageInBackground(l, delegate(LangRow r) { return r.Title; },
				delegate(LangRow r) { return Installer.Stage(r.Cat, r.Inst, null, AskOnUiThread); },
				delegate(List<KeyValuePair<PendingChange, LangRow>> lStaged)
				{
					// One installed/updated language becomes the active one (as if
					// "Activate" was clicked); "Update all" keeps the active language, even if only one update succeeded
					if ((l.Count == 1) && (lStaged.Count == 1)) SetActive(lStaged[0].Key, lStaged[0].Value.FileName);
				}, FocusApply);
		}

		/// <summary>Sets the active language because of a staged change (undone with it).</summary>
		private void SetActive(PendingChange pc, string strFile)
		{
			string strBefore = ConfiguredLanguageFile;
			if (string.Equals(strBefore, strFile, StringComparison.OrdinalIgnoreCase)) return;
			m_dActiveChange[pc] = new KeyValuePair<string, string>(strBefore, strFile);
			ConfiguredLanguageFile = strFile;
		}

		private void OnOpenFolder(object sender, EventArgs e)
		{
			string dir = Languages.Directory;
			try { if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir); }
			catch (Exception) { dir = Installed.KeePassDirectory; } // no rights to create it
			OpenFolder(dir);
		}

		protected override void AskOnClose(FormClosingEventArgs e)
		{
			if (AskPendingOnClose(e)) return;
			// Only the language was changed: as in KeePass' own dialog
			if (LanguageChanged && (Installer.PendingCount == 0) && MessageService.AskYesNo(KPRes.LanguageSelected +
				MessageService.NewParagraph + KPRes.RestartKeePassQuestion, KPRes.SelectLanguage))
				m_bRestartRequested = true;
		}
	}
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

using KeePass;
using KeePass.Resources;
using KeePass.UI;
using KeePassLib.Interfaces;
using KeePassLib.Utility;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Install;
using KeeMan.Integration;

namespace KeeMan.UI
{
	/// <summary>
	/// What the plugin window (<see cref="PluginsForm"/>) and the language
	/// window (<see cref="LanguagesForm"/>) share: a searchable, filterable
	/// list with banner, status line and buttons; the startup status dialog
	/// while the window is still invisible; staging in the background;
	/// "Apply &amp; Restart" and the question on closing with pending changes.
	/// The derived window builds its controls with the helpers here and fills
	/// in the hooks.
	/// </summary>
	internal abstract class CatalogListForm : Form
	{
		protected enum ListFilter { All = 0, Installed, Updates, NotInstalled, Pending }

		// Protected (not private): the test harness reads them by reflection
		// on the derived type, which finds only non-private inherited fields.
		protected TextBox m_tbSearch;
		protected ComboBox m_cmbFilter;
		protected ListView m_lv;
		protected Label m_lblStatus;
		protected Button m_btnInstall;
		protected Button m_btnApply;
		protected Button m_btnClose;
		protected PictureBox m_picBanner;
		protected int m_nBannerWidth = 0;
		protected System.Windows.Forms.Timer m_tmrSearch;

		protected bool m_bBusy = false;
		/// <summary>Busy only with loading (closing allowed).</summary>
		protected bool m_bLoading = false;
		protected bool m_bClosed = false;
		protected bool m_bRestartRequested = false;
		protected int m_iSortColumn = 0;
		protected SortOrder m_sortOrder = SortOrder.Ascending;

		/// <summary>Fonts for highlighted (bold) and pending (italic) rows, created once.</summary>
		private Font m_fBold = null, m_fItalic = null;

		/// <summary>True if the user chose "Apply &amp; Restart".</summary>
		public bool RestartRequested
		{
			get { return m_bRestartRequested; }
		}

		// ------------------------------------------------------------ hooks

		/// <summary>Caption of message boxes of this window.</summary>
		protected abstract string DialogCaption { get; }
		protected abstract Image BannerImage { get; }
		protected abstract string BannerTitle { get; }
		protected abstract string BannerDescription { get; }

		/// <summary>Shows the rows that match the search and filter.</summary>
		protected abstract void FillList();
		/// <summary>Sets the buttons for the selection (layout and drawing paused).</summary>
		protected abstract void UpdateButtonsCore();
		protected abstract string StatusText();
		/// <summary>Loads the data (when shown and on F5).</summary>
		protected abstract void ReloadData();

		/// <summary>Compares texts of non-version columns when sorting.</summary>
		protected virtual int CompareText(string a, string b)
		{
			return StrUtil.CompareNaturally(a, b);
		}

		/// <summary>Rows with a lower rank come first in either sort order.</summary>
		protected virtual int SortRank(ListViewItem lvi) { return 0; }

		/// <summary>In Load, after the common setup.</summary>
		protected virtual void OnWindowLoad() { }
		/// <summary>In FormClosed, before the window is unregistered.</summary>
		protected virtual void OnWindowClosed() { }
		/// <summary>The window has just become visible.</summary>
		protected virtual void OnRevealed() { }
		/// <summary>After <see cref="SetBusy"/> changed the busy state.</summary>
		protected virtual void OnBusyChanged(bool bBusy) { }

		/// <summary>Something to apply: "Apply &amp; Restart" instead of "Restart KeePass".</summary>
		protected virtual bool HasChangesToApply
		{
			get { return (Installer.PendingCount > 0); }
		}

		/// <summary>
		/// The user closes the window (no restart requested): asks about
		/// pending changes; may cancel closing.
		/// </summary>
		protected virtual void AskOnClose(FormClosingEventArgs e)
		{
			AskPendingOnClose(e);
		}

		// ------------------------------------------------------------ building

		internal static int Sx(int x) { return DpiUtil.ScaleIntX(x); }
		internal static int Sy(int y) { return DpiUtil.ScaleIntY(y); }

		protected Button MakeButton(string text, EventHandler h)
		{
			Button b = new Button();
			b.Text = text;
			b.AutoSize = true;
			b.AutoSizeMode = AutoSizeMode.GrowOnly;
			b.MinimumSize = new Size(Sx(90), Sy(26));
			b.UseVisualStyleBackColor = true;
			b.Click += h;
			return b;
		}

		/// <summary>
		/// Window properties. It stays invisible (Opacity 0) until the data is
		/// loaded and the list filled, so no half-drawn states show; see Reveal.
		/// </summary>
		protected void InitWindow(string strTitle, Size sz, Size szMin)
		{
			this.Text = strTitle;
			this.StartPosition = FormStartPosition.CenterParent; // PlaceCentered positions it exactly
			this.Opacity = 0;
			this.Size = sz;
			this.MinimumSize = szMin;
			this.ShowInTaskbar = false;
			this.MinimizeBox = false;
			this.KeyPreview = true;
			try { this.Icon = KeePass.App.AppIcons.Default; }
			catch (Exception) { }

			m_picBanner = new PictureBox();
			m_picBanner.Dock = DockStyle.Top;
			m_picBanner.Height = Sy(60);
			m_picBanner.SizeMode = PictureBoxSizeMode.StretchImage;
		}

		/// <summary>
		/// Search row: the search box, <paramref name="vMiddle"/> (e.g. a group
		/// box) and the filter box with the given entry for "all".
		/// </summary>
		protected TableLayoutPanel CreateTopRow(string strFilterAll, ListFilter fInitial, params Control[] vMiddle)
		{
			TableLayoutPanel top = new TableLayoutPanel();
			top.Dock = DockStyle.Top;
			top.AutoSize = true;
			top.ColumnCount = vMiddle.Length + 2;
			top.RowCount = 1;
			top.Padding = new Padding(Sx(10), Sy(8), Sx(10), Sy(2));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			for (int i = 0; i <= vMiddle.Length; ++i) top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

			m_tbSearch = new TextBox();
			m_tbSearch.Dock = DockStyle.Fill;
			m_tbSearch.Margin = new Padding(0, Sy(3), Sx(6), 0);
			m_tbSearch.TextChanged += delegate(object s, EventArgs e) { m_tmrSearch.Stop(); m_tmrSearch.Start(); };
			// A single-line TextBox inserts a control character on Ctrl+Backspace
			// instead of deleting the previous word.
			m_tbSearch.KeyDown += delegate(object s, KeyEventArgs e)
			{
				if ((e.KeyCode == Keys.Back) && e.Control && !e.Alt)
				{
					DeletePreviousWord(m_tbSearch);
					e.Handled = true;
					e.SuppressKeyPress = true;
				}
			};

			m_cmbFilter = new ComboBox();
			m_cmbFilter.DropDownStyle = ComboBoxStyle.DropDownList;
			m_cmbFilter.Width = Sx(160);
			m_cmbFilter.Margin = new Padding(0, Sy(3), 0, 0);
			m_cmbFilter.Items.AddRange(new object[] { strFilterAll, Str.FilterInstalled, Str.FilterUpdates,
				Str.FilterNotInstalled, Str.FilterPending });
			m_cmbFilter.SelectedIndex = (int)fInitial;
			m_cmbFilter.SelectedIndexChanged += delegate(object s, EventArgs e) { FillList(); };

			top.Controls.Add(m_tbSearch, 0, 0);
			for (int i = 0; i < vMiddle.Length; ++i) top.Controls.Add(vMiddle[i], i + 1, 0);
			top.Controls.Add(m_cmbFilter, vMiddle.Length + 1, 0);

			m_tmrSearch = new System.Windows.Forms.Timer();
			m_tmrSearch.Interval = 250;
			m_tmrSearch.Tick += delegate(object s, EventArgs e) { m_tmrSearch.Stop(); FillList(); };
			return top;
		}

		/// <summary>
		/// Double-buffered like KeePass' own lists: owner-drawing themes (e.g.
		/// KeeTheme) would otherwise flicker on hovering and scrolling.
		/// </summary>
		private sealed class BufferedListView : ListView
		{
			public BufferedListView() { this.DoubleBuffered = true; }
		}

		/// <summary>
		/// The list with the columns name, installed, available, author and
		/// status (widths unscaled) and an empty 16x16 image list, inside a
		/// padded panel that is returned.
		/// </summary>
		protected Panel CreateList(string strNameColumn, int[] vWidths)
		{
			ImageList il = new ImageList();
			il.ColorDepth = ColorDepth.Depth32Bit;
			il.ImageSize = new Size(Sx(16), Sy(16));

			m_lv = new BufferedListView();
			m_lv.Dock = DockStyle.Fill;
			m_lv.View = View.Details;
			m_lv.FullRowSelect = true;
			m_lv.HideSelection = false;
			m_lv.MultiSelect = true;
			m_lv.SmallImageList = il;
			m_lv.ShowItemToolTips = true;
			string[] vNames = new string[] { strNameColumn, Str.ColInstalled, Str.ColAvailable, KPRes.Author, Str.ColStatus };
			for (int i = 0; i < vNames.Length; ++i) m_lv.Columns.Add(vNames[i], Sx(vWidths[i]));
			m_lv.ColumnClick += OnColumnClick;

			return Pad(m_lv, DockStyle.Fill, 0, new Padding(Sx(10), Sy(6), Sx(10), Sy(4)));
		}

		/// <summary>A panel docked as given, with <paramref name="c"/> inside (height only if &gt; 0).</summary>
		protected static Panel Pad(Control c, DockStyle dock, int nHeight, Padding p)
		{
			Panel pnl = new Panel();
			pnl.Dock = dock;
			if (nHeight > 0) pnl.Height = nHeight;
			pnl.Padding = p;
			pnl.Controls.Add(c);
			return pnl;
		}

		/// <summary>
		/// Bottom bar: status line, then <paramref name="btnLeft"/> on the left
		/// and <paramref name="vActions"/>, "Apply &amp; Restart" and "Close" on
		/// the right.
		/// </summary>
		protected TableLayoutPanel CreateBottomBar(Button btnLeft, params Button[] vActions)
		{
			m_btnApply = MakeButton(Str.BtnApplyRestart, OnApplyRestart);
			m_btnClose = MakeButton(KPRes.Close, delegate(object s, EventArgs e) { this.Close(); });
			this.CancelButton = m_btnClose;

			List<Button> lRight = new List<Button>(vActions);
			lRight.Add(m_btnApply);
			lRight.Add(m_btnClose);
			int nCols = lRight.Count + 2;

			TableLayoutPanel bottom = new TableLayoutPanel();
			bottom.Dock = DockStyle.Bottom;
			bottom.AutoSize = true;
			bottom.ColumnCount = nCols;
			bottom.RowCount = 2;
			bottom.Padding = new Padding(Sx(10), Sy(6), Sx(10), Sy(8));
			bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			for (int i = 0; i < lRight.Count; ++i) bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

			m_lblStatus = new Label();
			m_lblStatus.AutoSize = false;
			m_lblStatus.Dock = DockStyle.Fill;
			m_lblStatus.Height = Sy(18);
			m_lblStatus.TextAlign = ContentAlignment.MiddleLeft;
			m_lblStatus.AutoEllipsis = true;

			bottom.Controls.Add(m_lblStatus, 0, 0);
			bottom.SetColumnSpan(m_lblStatus, nCols);
			bottom.Controls.Add(btnLeft, 0, 1);
			for (int i = 0; i < lRight.Count; ++i) bottom.Controls.Add(lRight[i], i + 2, 1);
			return bottom;
		}

		/// <summary>
		/// Adds the parts in dock order (the control added last is laid out
		/// first, outermost): list, <paramref name="vAboveBar"/> (bottom up),
		/// separator, bottom bar, search row, banner.
		/// </summary>
		protected void AddLayout(Control listPanel, Control bottom, Control top, params Control[] vAboveBar)
		{
			Label sep = new Label();
			sep.Dock = DockStyle.Bottom;
			sep.Height = 2;
			sep.BorderStyle = BorderStyle.Fixed3D;

			this.Controls.Add(listPanel);
			foreach (Control c in vAboveBar) this.Controls.Add(c);
			this.Controls.Add(sep);
			this.Controls.Add(bottom);
			this.Controls.Add(top);
			this.Controls.Add(m_picBanner);
		}

		/// <summary>Window events (load, show, closing, keys); call once at the end of building.</summary>
		protected void HookWindowEvents()
		{
			this.Load += delegate(object s, EventArgs e)
			{
				// Here (not in the constructor): it creates the text box handle
				try { UIUtil.SetCueBanner(m_tbSearch, KPRes.Search); }
				catch (Exception) { }
				GlobalWindowManager.AddWindow(this);
				UpdateBanner();
				OnWindowLoad();
			};
			this.Shown += delegate(object s, EventArgs e)
			{
				// The invisible window took the focus: give it back to the status
				// dialog (on its own thread, so not disabled by ShowDialog) until Reveal
				if (m_fStartupStatus != null)
				{
					StartupStatus.ActivateForm(m_fStartupStatus);
				}
				// Not Focus(): that would activate the invisible window again
				this.ActiveControl = m_tbSearch;
				// The window stays invisible (behind the status dialog) until the
				// data is loaded, at most StartupWaitMs; then it shows the cached
				// state and keeps loading (status line).
				ReloadData();
				int nWaitMs = RemainingStartupWaitMs(StartupWaitMs, (m_fStartupStatus != null));
				// Building the window took the whole wait: not via the timer, which
				// only fires once no other messages are waiting
				if (nWaitMs <= 1) Reveal();
				if (!m_bRevealed)
				{
					m_tmrReveal = new System.Windows.Forms.Timer();
					m_tmrReveal.Interval = nWaitMs;
					m_tmrReveal.Tick += delegate(object s2, EventArgs e2) { Reveal(); };
					m_tmrReveal.Start();
					WatchStartupCancel();
				}
			};
			// While invisible, the status dialog keeps the focus (anything that
			// activates this window gives it back)
			this.Activated += delegate(object s, EventArgs e)
			{
				if (m_bRevealed || (m_fStartupStatus == null)) return;
				Form fStatus = m_fStartupStatus;
				this.BeginInvoke(new MethodInvoker(delegate
				{
					if (!m_bRevealed) StartupStatus.ActivateForm(fStatus);
				}));
			};
			this.Resize += delegate(object s, EventArgs e) { UpdateBanner(); };
			this.FormClosing += OnFormClosingEx;
			this.FormClosed += delegate(object s, FormClosedEventArgs e)
			{
				m_bClosed = true;
				OnWindowClosed();
				GlobalWindowManager.RemoveWindow(this);
			};
			this.KeyDown += delegate(object s, KeyEventArgs e)
			{
				if ((e.KeyCode == Keys.F) && e.Control) { m_tbSearch.Focus(); m_tbSearch.SelectAll(); e.Handled = true; }
				else if (e.KeyCode == Keys.F5) { ReloadData(); e.Handled = true; }
			};
		}

		private void UpdateBanner()
		{
			try
			{
				BannerFactory.UpdateBanner(this, m_picBanner, BannerImage, BannerTitle, BannerDescription,
					ref m_nBannerWidth);
			}
			catch (Exception) { }
		}

		// ------------------------------------------------------------ startup status

		/// <summary>Longest wait for the data before the window is shown anyway
		/// (with the cached data; loading goes on in the background).</summary>
		private const int StartupWaitMs = 1000;

		private IStatusLogger m_slStartupStatus = null;
		private Form m_fStartupStatus = null;
		/// <summary>The window is visible (written only by <see cref="Reveal"/>).</summary>
		protected bool m_bRevealed = false;
		private System.Windows.Forms.Timer m_tmrReveal = null;
		protected bool m_bStartupCancelled = false;

		/// <summary>For tests: called with the status dialog right after it is shown.</summary>
		internal static Action<Form> TestStatusCreated { get; set; }
		/// <summary>For tests: extra time the background load takes (a slow network).</summary>
		internal static int TestLoadDelayMs { get; set; }

		/// <summary>When the status dialog of <see cref="CreateStartupStatus"/> appeared.</summary>
		private static DateTime g_dtStatusShown = DateTime.MinValue;

		/// <summary>
		/// Time left of the startup wait: it counts from when the status dialog
		/// appeared, so building the window does not make the dialog stay longer.
		/// </summary>
		internal static int RemainingStartupWaitMs(int nWaitMs, bool bHasStatus)
		{
			if (!bHasStatus || (g_dtStatusShown == DateTime.MinValue)) return nWaitMs;
			double d = nWaitMs - (DateTime.UtcNow - g_dtStatusShown).TotalMilliseconds;
			return (int)Math.Max(1, Math.Min(nWaitMs, d));
		}

		/// <summary>
		/// Shows KeePass' status dialog "Checking for updates..." (as in Help ›
		/// Check for Updates) right away, before the window is built, while the
		/// update check runs.
		/// </summary>
		internal static IStatusLogger CreateStartupStatus(IWin32Window owner, out Form fStatus)
		{
			fStatus = null;
			try
			{
				// On its own thread: the progress bar keeps moving while the
				// window is built
				StartupStatus sl = StartupStatus.Start((owner as Form), KPRes.UpdateCheck, KPRes.CheckingForUpd + "...");
				fStatus = sl.Form;
				g_dtStatusShown = DateTime.UtcNow;
				if ((TestStatusCreated != null) && (fStatus != null)) TestStatusCreated(fStatus);
				return sl;
			}
			catch (Exception) { fStatus = null; return null; }
		}

		/// <summary>
		/// Shows the status dialog, builds the window with <paramref name="fCreate"/>
		/// and shows it modally; the window closes the status dialog once it is
		/// loaded. Returns true if KeePass should restart.
		/// </summary>
		internal static bool ShowWithStartupStatus(IWin32Window owner, Func<CatalogListForm> fCreate)
		{
			Form fStatus;
			IStatusLogger slStatus = CreateStartupStatus(owner, out fStatus);
			CatalogListForm f = null;
			try { f = fCreate(); }
			catch (Exception)
			{
				if (slStatus != null) { try { slStatus.EndLogging(); } catch (Exception) { } }
				throw;
			}
			using (f)
			{
				try
				{
					f.AttachStartupStatus(slStatus, fStatus);
					f.PlaceCentered(owner);
					f.ShowDialog(owner);
					return f.RestartRequested;
				}
				finally { f.CloseStartupStatus(); }
			}
		}

		/// <summary>The status dialog from CreateStartupStatus; this window closes it.</summary>
		internal void AttachStartupStatus(IStatusLogger sl, Form fStatus)
		{
			m_slStartupStatus = sl;
			m_fStartupStatus = fStatus;
		}

		internal void CloseStartupStatus()
		{
			IStatusLogger sl = m_slStartupStatus;
			m_slStartupStatus = null;
			m_fStartupStatus = null;
			if (sl != null) { try { sl.EndLogging(); } catch (Exception) { } }
		}

		/// <summary>
		/// "Cancel" in the status dialog while this window is still invisible:
		/// closes it without showing it (loading goes on and is dropped).
		/// </summary>
		private void WatchStartupCancel()
		{
			StartupStatus ss = (m_slStartupStatus as StartupStatus);
			if (ss == null) return;
			Form spf = ss.Form;
			System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
			t.Interval = 100;
			t.Tick += delegate(object s, EventArgs e)
			{
				bool bCancelled = ss.Cancelled;
				if (m_bRevealed || m_bClosed || spf.IsDisposed || bCancelled)
				{
					t.Stop();
					t.Dispose();
				}
				if (!bCancelled || m_bRevealed || m_bClosed) return;
				m_bStartupCancelled = true;
				if (m_tmrReveal != null) { m_tmrReveal.Stop(); m_tmrReveal.Dispose(); m_tmrReveal = null; }
				CloseStartupStatus();
				this.DialogResult = DialogResult.Cancel;
				this.Close();
			};
			t.Start();
		}

		/// <summary>Makes the window visible once the data is loaded.</summary>
		protected void Reveal()
		{
			if (m_bRevealed || m_bStartupCancelled || m_bClosed) return;
			StartupStatus ss = (m_slStartupStatus as StartupStatus);
			if ((ss != null) && ss.Cancelled) return; // WatchStartupCancel closes the window
			m_bRevealed = true;
			if (m_tmrReveal != null) { m_tmrReveal.Stop(); m_tmrReveal.Dispose(); m_tmrReveal = null; }
			this.PerformLayout();
			this.Refresh();
			this.Opacity = 1;
			CloseStartupStatus();
			this.Activate();
			if (!m_tbSearch.Focused && (this.ActiveControl == m_tbSearch)) m_tbSearch.Focus();
			OnRevealed(); // e.g. focus logic that needs the visible window
		}

		// ------------------------------------------------------------ state and threads

		/// <summary>Runs <paramref name="f"/> on the UI thread later, unless the window is closed by then.</summary>
		protected void SafeInvoke(MethodInvoker f)
		{
			try
			{
				if (this.IsDisposed || this.Disposing || m_bClosed) return;
				this.BeginInvoke(new MethodInvoker(delegate
				{
					if (!this.IsDisposed && !m_bClosed) f();
				}));
			}
			catch (Exception) { }
		}

		/// <summary>Asks a Yes/No warning question on the UI thread (from a worker thread).</summary>
		protected bool AskOnUiThread(string strQuestion)
		{
			return (bool)this.Invoke(new Func<bool>(delegate
			{
				return MessageService.AskYesNo(strQuestion, DialogCaption, false, MessageBoxIcon.Warning);
			}));
		}

		protected void SetBusy(bool b, string status)
		{
			m_bBusy = b;
			if (!b) m_bLoading = false;
			// The window can be used while loading: arrow with hourglass, not
			// the hourglass alone
			this.UseWaitCursor = false;
			this.Cursor = (b ? Cursors.AppStarting : Cursors.Default);
			if (status != null) m_lblStatus.Text = status;
			UpdateButtons();
			OnBusyChanged(b);
		}

		protected void UpdateStatusText()
		{
			if (m_bBusy) return;
			m_lblStatus.Text = StatusText();
		}

		protected void UpdateButtons()
		{
			if (m_btnInstall == null) return;
			WithoutFlicker(m_btnInstall.Parent, UpdateButtonsCore);
		}

		/// <summary>What the action button (<see cref="m_btnInstall"/>) does.</summary>
		protected enum InstallMode { Install, Uninstall, Undo, UndoActivate, Website }
		protected InstallMode m_installMode = InstallMode.Install;

		/// <summary>Sets the action of the action button and its text.</summary>
		protected void SetInstallMode(InstallMode m)
		{
			m_installMode = m;
			m_btnInstall.Text = ((m == InstallMode.Install) ? Str.BtnInstall : ((m == InstallMode.Uninstall) ?
				Str.BtnUninstall : ((m == InstallMode.Website) ? Str.BtnWebsite : Str.BtnUndo)));
		}

		/// <summary>"Apply &amp; Restart" with changes, otherwise "Restart KeePass".</summary>
		protected void UpdateApplyButton()
		{
			m_btnApply.Enabled = !m_bBusy;
			m_btnApply.Text = (HasChangesToApply ? Str.BtnApplyRestart : Str.MenuRestart);
		}

		/// <summary>
		/// After an action: if KeePass must now restart to apply it, the next
		/// step is "Apply &amp; Restart" (Enter). Not after an undo that left
		/// nothing to apply.
		/// </summary>
		protected void FocusApply()
		{
			if (HasChangesToApply && m_btnApply.Enabled && m_btnApply.Visible) m_btnApply.Focus();
		}

		private bool m_bSelChangePosted = false;

		/// <summary>
		/// Clicking another row changes the selection in two steps (none
		/// selected, then the new row): runs <paramref name="f"/> once
		/// afterwards, so buttons are not hidden and shown again in between.
		/// </summary>
		protected void PostSelectionChanged(MethodInvoker f)
		{
			if (m_bSelChangePosted) return;
			if (!this.IsHandleCreated) { f(); return; }
			m_bSelChangePosted = true;
			try
			{
				this.BeginInvoke(new MethodInvoker(delegate
				{
					m_bSelChangePosted = false;
					if (!this.IsDisposed) f();
				}));
			}
			catch (Exception) { m_bSelChangePosted = false; f(); }
		}

		/// <summary>Tags of the selected list items that are of type T.</summary>
		protected List<T> SelectedTags<T>() where T : class
		{
			if (m_lv == null) return new List<T>();
			return m_lv.SelectedItems.Cast<ListViewItem>().Select(lvi => lvi.Tag as T).Where(r => r != null).ToList();
		}

		/// <summary>First list item whose tag is a T that matches <paramref name="f"/>, or null.</summary>
		protected ListViewItem FindItem<T>(Func<T, bool> f) where T : class
		{
			return m_lv.Items.Cast<ListViewItem>().FirstOrDefault(lvi => (lvi.Tag is T) && f((T)lvi.Tag));
		}

		/// <summary>Selects and focuses the first item of type T matching <paramref name="f"/>, if any.</summary>
		protected void SelectFirst<T>(Func<T, bool> f) where T : class
		{
			ListViewItem lvi = FindItem(f);
			if (lvi == null) return;
			lvi.Selected = true;
			lvi.Focused = true;
		}

		/// <summary>Lower-case words of the search box.</summary>
		protected string[] SearchTerms()
		{
			return m_tbSearch.Text.Trim().ToLowerInvariant().Split(new char[] { ' ', '\t' },
				StringSplitOptions.RemoveEmptyEntries);
		}

		protected ListFilter CurrentFilter
		{
			get { return (ListFilter)Math.Max(0, m_cmbFilter.SelectedIndex); }
		}

		/// <summary>True if <paramref name="hay"/> (lower case) contains every search term.</summary>
		internal static bool MatchesAll(string hay, string[] terms)
		{
			return ((terms == null) || terms.All(t => hay.IndexOf(t, StringComparison.Ordinal) >= 0));
		}

		/// <summary>Status text with "(offline)" (not while busy) and the pending count appended.</summary>
		protected string StatusSuffix(string s, bool bFromCache)
		{
			if (bFromCache && !m_bBusy) s += " (" + Str.CatalogOffline + ")";
			int nPend = Installer.PendingCount;
			if (nPend > 0) s += " - " + Str.Pending(nPend);
			return s;
		}

		/// <summary>While loading: the known state (if any) and what is loading.</summary>
		protected void ShowBusyStatus(bool bHasData, string strLoading)
		{
			m_lblStatus.Text = (bHasData ? (StatusText() + " · " + strLoading) : strLoading);
		}

		/// <summary>Status column text of a staged change.</summary>
		internal static string PendingStatus(PendingChange pc)
		{
			if (pc.Kind == ChangeKind.Install) return Str.StPendingInstall;
			return ((pc.Kind == ChangeKind.Update) ? Str.StPendingUpdate : Str.StPendingUninstall);
		}

		protected static void OpenFolder(string strDir)
		{
			try
			{
				string strExplorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
				System.Diagnostics.Process.Start(strExplorer, "\"" + strDir + "\"");
			}
			catch (Exception ex) { MessageService.ShowWarning(ex.Message); }
		}

		/// <summary>Font for a list row: 0 normal, 1 bold (highlighted), 2 italic (pending).</summary>
		protected Font StyleFont(int iStyle)
		{
			if (m_fBold == null) m_fBold = new Font(m_lv.Font, FontStyle.Bold);
			if (m_fItalic == null) m_fItalic = new Font(m_lv.Font, FontStyle.Italic);
			return ((iStyle == 1) ? m_fBold : ((iStyle == 2) ? m_fItalic : m_lv.Font));
		}

		protected override void Dispose(bool disposing)
		{
			base.Dispose(disposing);
			if (disposing)
			{
				// List items only reference these fonts: free them after the list is gone
				if (m_fBold != null) { m_fBold.Dispose(); m_fBold = null; }
				if (m_fItalic != null) { m_fItalic.Dispose(); m_fItalic = null; }
			}
		}

		protected static void ShowErrors(List<string> errors)
		{
			if (errors.Count > 0) MessageService.ShowWarning(string.Join("\r\n\r\n", errors.ToArray()));
		}

		// ------------------------------------------------------------ actions

		/// <summary>
		/// Downloads and stages the items one after another in the background,
		/// with the progress in the status line. On the UI thread afterwards:
		/// <paramref name="fStaged"/> with what was staged, then the list is
		/// refilled, errors are shown and <paramref name="fDone"/> runs.
		/// <paramref name="fStage"/> runs on the worker thread; it may throw
		/// OperationCanceledException when the user declined.
		/// </summary>
		protected void StageInBackground<T>(List<T> l, Func<T, string> fTitle, Func<T, PendingChange> fStage,
			Action<List<KeyValuePair<PendingChange, T>>> fStaged, Action fDone)
		{
			if ((l.Count == 0) || m_bBusy) return;
			SetBusy(true, string.Format(Str.DownloadingFmt, fTitle(l[0])));
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				List<string> errors = new List<string>();
				List<KeyValuePair<PendingChange, T>> lStaged = new List<KeyValuePair<PendingChange, T>>();
				foreach (T r in l)
				{
					T rCur = r;
					SafeInvoke(delegate { m_lblStatus.Text = string.Format(Str.DownloadingFmt, fTitle(rCur)); });
					try
					{
						PendingChange pc = fStage(r);
						Installer.Add(pc);
						lStaged.Add(new KeyValuePair<PendingChange, T>(pc, r));
					}
					catch (OperationCanceledException) { } // the user chose not to continue
					catch (Exception ex) { errors.Add(string.Format(Str.StageFailedFmt, fTitle(r)) + "\r\n" + ex.Message); }
				}
				SafeInvoke(delegate
				{
					if (fStaged != null) fStaged(lStaged);
					SetBusy(false, null);
					FillList();
					ShowErrors(errors);
					if (fDone != null) fDone();
				});
			});
		}

		protected void OnApplyRestart(object sender, EventArgs e)
		{
			if (m_bBusy) return;

			// The helper starts now and shows its status window; KeePass
			// closes only once it is visible (see Restarter.PrepareRestart)
			SetBusy(true, Str.HelperClosing);
			if (!Restarter.PrepareRestart())
			{
				SetBusy(false, null);
				UpdateStatusText();
				return;
			}
			m_bBusy = false; // allows closing; the buttons stay disabled
			m_bRestartRequested = true;
			this.DialogResult = DialogResult.OK;
			this.Close();
		}

		private void OnFormClosingEx(object sender, FormClosingEventArgs e)
		{
			// Cancelled before it was shown: nothing to ask about
			if (m_bStartupCancelled) return;
			// Downloads and the restart must finish; loading (update check)
			// does not prevent closing, its results are then dropped
			if (m_bBusy && !m_bLoading && (e.CloseReason == CloseReason.UserClosing))
			{
				e.Cancel = true;
				return;
			}
			if (m_bRestartRequested) return;
			if ((e.CloseReason != CloseReason.UserClosing) && (e.CloseReason != CloseReason.None)) return;
			AskOnClose(e);
		}

		/// <summary>
		/// Pending changes and they are not applied on exit yet: asks whether
		/// to restart now (Yes), apply on exit (No) or stay (Cancel). Returns
		/// true if it asked.
		/// </summary>
		protected bool AskPendingOnClose(FormClosingEventArgs e)
		{
			if ((Installer.PendingCount == 0) || Restarter.ApplyOnExit) return false;
			DialogResult dr = MessageBox.Show(this, Str.ClosePendingQuestion, DialogCaption,
				MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
			if (dr == DialogResult.Yes) m_bRestartRequested = true;
			else if (dr == DialogResult.No) Restarter.ApplyOnExit = true;
			else e.Cancel = true;
			return true;
		}

		// ------------------------------------------------------------ sorting

		private void OnColumnClick(object sender, ColumnClickEventArgs e)
		{
			if (e.Column == m_iSortColumn)
				m_sortOrder = ((m_sortOrder == SortOrder.Ascending) ? SortOrder.Descending : SortOrder.Ascending);
			else
			{
				m_iSortColumn = e.Column;
				m_sortOrder = SortOrder.Ascending;
			}
			m_lv.ListViewItemSorter = CreateComparer();
			m_lv.Sort();
		}

		/// <summary>Comparer for the current sort column and order.</summary>
		protected IComparer CreateComparer()
		{
			return new ItemComparer(this, m_iSortColumn, m_sortOrder);
		}

		private sealed class ItemComparer : IComparer
		{
			private readonly CatalogListForm m_f;
			private readonly int m_iCol;
			private readonly SortOrder m_order;

			public ItemComparer(CatalogListForm f, int iCol, SortOrder order)
			{
				m_f = f;
				m_iCol = iCol;
				m_order = order;
			}

			public int Compare(object x, object y)
			{
				ListViewItem a = (ListViewItem)x, b = (ListViewItem)y;
				int r = m_f.SortRank(a).CompareTo(m_f.SortRank(b));
				if (r != 0) return r;
				string sa = ((m_iCol < a.SubItems.Count) ? a.SubItems[m_iCol].Text : string.Empty);
				string sb = ((m_iCol < b.SubItems.Count) ? b.SubItems[m_iCol].Text : string.Empty);
				// Columns 1 and 2 hold versions: "10.0" comes after "9.0"
				int c = (((m_iCol == 1) || (m_iCol == 2)) ? VersionUtil.Compare(sa, sb) : m_f.CompareText(sa, sb));
				if (c == 0) c = m_f.CompareText(a.Text, b.Text);
				return ((m_order == SortOrder.Descending) ? -c : c);
			}
		}

		// ------------------------------------------------------------ static helpers

		/// <summary>Image from KeePass' internal resources (by name), or null.</summary>
		internal static Image KpImage(string strName)
		{
			return KpReflection.GetResourceImage(strName);
		}

		/// <summary>Ctrl+Backspace: deletes the selection or the word before the caret.</summary>
		internal static void DeletePreviousWord(TextBox tb)
		{
			string t = tb.Text;
			if (tb.SelectionLength > 0)
			{
				int s0 = tb.SelectionStart;
				tb.Text = t.Remove(s0, tb.SelectionLength);
				tb.SelectionStart = s0;
				return;
			}
			int end = tb.SelectionStart, i = end;
			while ((i > 0) && char.IsWhiteSpace(t[i - 1])) --i;
			while ((i > 0) && !char.IsWhiteSpace(t[i - 1])) --i;
			if (i == end) return;
			tb.Text = t.Remove(i, end - i);
			tb.SelectionStart = i;
		}

		/// <summary>
		/// Places the window before it is shown: centered on the owner window
		/// if it is visible, otherwise on the screen under the mouse.
		/// </summary>
		internal void PlaceCentered(IWin32Window owner)
		{
			Rectangle rcRef = CenterRect(owner as Form);
			Rectangle rcWork = Screen.FromRectangle(rcRef).WorkingArea;
			int w = Math.Min(this.Width, rcWork.Width), h = Math.Min(this.Height, rcWork.Height);
			int x = rcRef.Left + (rcRef.Width - w) / 2, y = rcRef.Top + (rcRef.Height - h) / 2;
			x = Math.Max(rcWork.Left, Math.Min(x, rcWork.Right - w));
			y = Math.Max(rcWork.Top, Math.Min(y, rcWork.Bottom - h));

			this.StartPosition = FormStartPosition.Manual;
			this.Bounds = new Rectangle(x, y, w, h);
		}

		/// <summary>Area to center a window in: the owner window if it is visible, otherwise the screen under the mouse.</summary>
		internal static Rectangle CenterRect(Form fOwner)
		{
			if ((fOwner != null) && fOwner.Visible && (fOwner.WindowState != FormWindowState.Minimized))
				return fOwner.Bounds;
			return Screen.FromPoint(Cursor.Position).WorkingArea;
		}

		[System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessage")]
		private static extern IntPtr SendMessagePtr(IntPtr hWnd, int nMsg, IntPtr wParam, IntPtr lParam);
		[System.Runtime.InteropServices.DllImport("user32.dll")]
		private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

		/// <summary>
		/// Runs f with layout and drawing of c paused, then lays out and draws
		/// c once: e.g. one button hidden and another shown appear together,
		/// without the steps in between flickering.
		/// </summary>
		internal static void WithoutFlicker(Control c, MethodInvoker f)
		{
			if ((c == null) || !c.IsHandleCreated || !c.Visible) { f(); return; }
			const int WM_SETREDRAW = 0x000B;
			const uint RDW_INVALIDATE = 0x1, RDW_ERASE = 0x4, RDW_ALLCHILDREN = 0x80, RDW_UPDATENOW = 0x100, RDW_FRAME = 0x400;
			c.SuspendLayout();
			SendMessagePtr(c.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
			try { f(); }
			finally
			{
				c.ResumeLayout(true);
				SendMessagePtr(c.Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
				RedrawWindow(c.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW | RDW_FRAME);
			}
		}
	}
}

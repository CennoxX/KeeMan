using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

using KeePass.Forms;
using KeePassLib.Interfaces;

namespace KeeMan.UI
{
	/// <summary>
	/// KeePass' status dialog ("Checking for updates...") on a UI thread of
	/// its own, so its progress bar keeps moving while the plugin or language
	/// window is built on KeePass' thread (creating that window blocks the
	/// thread for a few hundred milliseconds). Does what StatusProgressForm.
	/// ConstructEx does, centered over the owner window instead of owned by it
	/// (an owner on another thread would tie both threads' input together).
	/// </summary>
	internal sealed class StartupStatus : IStatusLogger
	{
		private StatusProgressForm m_f = null;
		private bool m_bEnded = false;

		/// <summary>The dialog (it lives on the status thread).</summary>
		public Form Form
		{
			get { return m_f; }
		}

		public static StartupStatus Start(Form fOwner, string strTitle, string strOp)
		{
			Rectangle rCenter = CatalogListForm.CenterRect(fOwner);

			StartupStatus s = new StartupStatus();
			Exception exStart = null;
			using (ManualResetEvent evShown = new ManualResetEvent(false))
			{
				Thread th = new Thread(delegate()
				{
					StatusProgressForm f = null;
					try
					{
						f = new StatusProgressForm();
						f.InitEx(strTitle, true, true, null);
						f.StartPosition = FormStartPosition.Manual;
						// In Load: the size is scaled for the DPI by then
						f.Load += delegate(object sender, EventArgs e)
						{
							f.Location = new Point(rCenter.Left + ((rCenter.Width - f.Width) / 2),
								rCenter.Top + ((rCenter.Height - f.Height) / 2));
						};
						f.Show();
						f.Activate();
						f.StartLogging(strOp, false);
						s.m_f = f;
					}
					catch (Exception ex)
					{
						exStart = ex;
						if (f != null) { try { f.Dispose(); } catch (Exception) { } }
					}
					try { evShown.Set(); }
					catch (Exception) { }
					if (s.m_f == null) return;
					try { Application.Run(); }
					catch (Exception) { }
				});
				th.Name = "KeeMan status";
				th.IsBackground = true;
				th.SetApartmentState(ApartmentState.STA);
				th.Start();
				if (!evShown.WaitOne(10000)) throw new TimeoutException();
			}
			if (s.m_f == null) throw (exStart ?? new InvalidOperationException());
			return s;
		}

		/// <summary>"Cancel" was clicked in the dialog.</summary>
		public bool Cancelled
		{
			get
			{
				StatusProgressForm f = m_f;
				try { return ((f != null) && !f.IsDisposed && f.UserCancelled); }
				catch (Exception) { return false; }
			}
		}

		/// <summary>Brings a form to the front from any thread.</summary>
		internal static void ActivateForm(Form f)
		{
			if ((f == null) || f.IsDisposed) return;
			try
			{
				if (f.InvokeRequired)
					f.BeginInvoke(new MethodInvoker(delegate { if (!f.IsDisposed) f.Activate(); }));
				else f.Activate();
			}
			catch (Exception) { }
		}

		private void OnStatusThread(MethodInvoker fn)
		{
			StatusProgressForm f = m_f;
			if ((f == null) || m_bEnded) return;
			try { if (!f.IsDisposed) f.BeginInvoke(fn); }
			catch (Exception) { }
		}

		public void StartLogging(string strOperation, bool bWriteOperationToLog)
		{
			OnStatusThread(delegate { m_f.StartLogging(strOperation, bWriteOperationToLog); });
		}

		/// <summary>Closes the dialog and ends its thread.</summary>
		public void EndLogging()
		{
			StatusProgressForm f = m_f;
			if ((f == null) || m_bEnded) return;
			m_bEnded = true;
			try
			{
				if (!f.IsDisposed)
					f.BeginInvoke(new MethodInvoker(delegate
					{
						try { StatusProgressForm.DestroyEx(f); }
						catch (Exception) { }
						Application.ExitThread();
					}));
			}
			catch (Exception) { }
		}

		public bool SetProgress(uint uPercent)
		{
			OnStatusThread(delegate { m_f.SetProgress(uPercent); });
			return !this.Cancelled;
		}

		public bool SetText(string strNewText, LogStatusType lsType)
		{
			OnStatusThread(delegate { m_f.SetText(strNewText, lsType); });
			return !this.Cancelled;
		}

		public bool ContinueWork()
		{
			return !this.Cancelled;
		}
	}
}

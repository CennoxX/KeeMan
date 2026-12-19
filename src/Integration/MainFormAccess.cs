using System;

using KeePass;
using KeePass.UI;
using KeePassLib;
using KeePassLib.Serialization;

namespace KeeMan.Integration
{
	/// <summary>Small wrapper around MainForm document access.</summary>
	internal sealed class MainFormAccess
	{
		public PwDatabase ActiveDatabase
		{
			get
			{
				try { return Program.MainForm.ActiveDatabase; }
				catch (Exception) { return null; }
			}
		}

		public IOConnectionInfo ActiveIoc
		{
			get
			{
				try
				{
					PwDocument doc = Program.MainForm.DocumentManager.ActiveDocument;
					if (doc == null) return null;
					if ((doc.Database != null) && doc.Database.IsOpen) return doc.Database.IOConnectionInfo;
					return doc.LockedIoc;
				}
				catch (Exception) { return null; }
			}
		}
	}
}

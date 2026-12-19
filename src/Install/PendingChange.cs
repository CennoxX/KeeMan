using System;
using System.Collections.Generic;

using KeeMan.Core;
using KeeMan.Infrastructure;

namespace KeeMan.Install
{
	internal enum ChangeKind
	{
		Install,
		Update,
		Uninstall
	}

	/// <summary>
	/// A staged change. Files are copied/deleted by the helper script after
	/// KeePass has exited (loaded plugin DLLs are locked and the Plugins
	/// folder usually needs administrator rights). A change either copies and
	/// deletes files (a plugin, a translation, or with KeePassFiles the files
	/// of a portable KeePass) or runs a KeePass setup (Setup).
	/// </summary>
	internal sealed class PendingChange
	{
		public ChangeKind Kind { get; set; }
		public CatalogPlugin Catalog { get; set; }
		public InstalledPlugin Installed { get; set; }
		public string Version;
		public HashResult Hash;
		public string SourceUrl;

		/// <summary>(staged source file, target path)</summary>
		public readonly List<KeyValuePair<string, string>> Copies = new List<KeyValuePair<string, string>>();
		/// <summary>SHA-256 of each staged source file (key: source path), computed from
		/// the downloaded bytes before they were written; checked again right before copying.</summary>
		public readonly Dictionary<string, string> CopyHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		public readonly List<string> DeleteFiles = new List<string>();
		public readonly List<string> DeleteDirs = new List<string>();
		/// <summary>KeePass update of a portable copy: Copies go into the KeePass
		/// folder (never Plugins, Languages or the configuration).</summary>
		public bool KeePassFiles;

		/// <summary>KeePass update of an installed KeePass (see KeePassUpdater);
		/// then the only operation of this change.</summary>
		public SetupRun Setup;

		public PendingChange() { }

		public PendingChange(ChangeKind k, CatalogPlugin cp, InstalledPlugin ip)
		{
			this.Kind = k;
			this.Catalog = cp;
			this.Installed = ip;
		}

		/// <summary>Copies a staged file (with the SHA-256 of its bytes) to its target.</summary>
		public void AddCopy(string strSource, string strTarget, string strHash)
		{
			this.Copies.Add(new KeyValuePair<string, string>(strSource, strTarget));
			this.CopyHashes[strSource] = strHash;
		}

		public string DisplayName
		{
			get
			{
				if (this.Catalog != null) return this.Catalog.Title;
				return ((this.Installed != null) ? this.Installed.Name : "?");
			}
		}

		/// <summary>
		/// Compares by stable keys (catalog id, installed file path), since
		/// catalog and installed objects are re-created on every refresh.
		/// </summary>
		public bool Concerns(CatalogPlugin cp, InstalledPlugin ip)
		{
			if ((cp != null) && (this.Catalog != null) && !string.IsNullOrEmpty(cp.Id) &&
				string.Equals(cp.Id, this.Catalog.Id, StringComparison.OrdinalIgnoreCase)) return true;
			if ((ip != null) && (this.Installed != null) && !string.IsNullOrEmpty(ip.FilePath) &&
				!string.IsNullOrEmpty(this.Installed.FilePath))
			{
				try { if (InstalledPlugin.PathEquals(ip.FilePath, this.Installed.FilePath)) return true; }
				catch (Exception) { }
			}
			return false;
		}
	}
}

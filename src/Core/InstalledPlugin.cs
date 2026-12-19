using System;
using System.IO;

namespace KeeMan.Core
{
	internal sealed class InstalledPlugin
	{
		public string Name;
		public string Version;
		public string FilePath;   // .plgx or .dll that KeePass loaded
		public string Author;
		public string Description;
		public string UpdateUrl;
		public CatalogPlugin Catalog;
		public bool IsSelf;
		public System.Drawing.Image SmallIcon;
		/// <summary>Version from the plugin's own update URL (for plugins not in the catalog).</summary>
		public string LiveVersion;

		public string Directory
		{
			get { return Path.GetDirectoryName(this.FilePath); }
		}

		/// <summary>
		/// The plugin lives in its own sub-folder of the Plugins folder.
		/// </summary>
		public bool InSubFolder
		{
			get
			{
				string dir = this.Directory;
				return ((dir != null) && !PathEquals(dir, Installed.PluginsDirectory) &&
					IsBelow(dir, Installed.PluginsDirectory));
			}
		}

		/// <summary>
		/// The plugin was set up by its own installer (an uninstaller lies
		/// next to it). KeeMan must not delete such files.
		/// </summary>
		public bool IsInstallerManaged
		{
			get
			{
				try
				{
					string dir = this.Directory;
					if (!this.InSubFolder || !System.IO.Directory.Exists(dir)) return false;
					return (System.IO.Directory.GetFiles(dir, "unins*.exe").Length > 0);
				}
				catch (Exception) { return false; }
			}
		}

		/// <summary>
		/// Available version of an installed plugin: from its version file
		/// (update URL), like KeePass' update check; the catalog version only
		/// if there is no readable version file.
		/// </summary>
		public string AvailableVersion
		{
			get
			{
				if (!string.IsNullOrEmpty(this.LiveVersion)) return this.LiveVersion;
				return ((this.Catalog != null) ? this.Catalog.Version : null);
			}
		}

		/// <summary>A newer version is known (from the version file or the catalog).</summary>
		public bool HasUpdate
		{
			get { return VersionUtil.IsUpdate(this.Version, this.AvailableVersion); }
		}

		/// <summary>
		/// A newer version is known and KeeMan can download it. This is what
		/// counts as "update" wherever KeeMan offers or counts updates.
		/// </summary>
		public bool CanUpdate
		{
			get { return (this.HasUpdate && (this.Catalog != null) && this.Catalog.CanDownload); }
		}

		internal static bool PathEquals(string a, string b)
		{
			return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'),
				StringComparison.OrdinalIgnoreCase);
		}

		internal static bool IsBelow(string path, string dir)
		{
			string p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
			string d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
			return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
		}
	}
}

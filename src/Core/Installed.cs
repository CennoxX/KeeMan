using System;
using System.Collections.Generic;
using System.IO;

using KeePass.Util;

using KeeMan.Integration;

namespace KeeMan.Core
{
	internal static class Installed
	{
		public static string KeePassDirectory
		{
			get { return Path.GetDirectoryName(WinUtil.GetExecutable()); }
		}

		public static string PluginsDirectory
		{
			get { return Path.Combine(KeePassDirectory, "Plugins"); }
		}

		/// <summary>Plugins currently loaded by KeePass, matched against the catalog.</summary>
		public static List<InstalledPlugin> Scan(List<CatalogPlugin> lCatalog)
		{
			List<InstalledPlugin> l = new List<InstalledPlugin>();
			foreach (LoadedPlugin pi in KpReflection.GetLoadedPlugins())
			{
				InstalledPlugin ip = new InstalledPlugin();
				ip.Name = pi.Name;
				ip.Version = pi.FileVersion;
				ip.Author = pi.Author;
				ip.Description = pi.Description;

				// For PLGX plugins FilePath points to the compiled cache;
				// DisplayFilePath is the .plgx in the Plugins folder.
				string disp = pi.DisplayFilePath;
				ip.FilePath = ((!string.IsNullOrEmpty(disp) && File.Exists(disp)) ? disp : pi.FilePath);

				try
				{
					if (pi.Interface != null)
					{
						ip.UpdateUrl = pi.Interface.UpdateUrl;
						ip.SmallIcon = pi.Interface.SmallIcon;
						ip.IsSelf = (pi.Interface is KeeManExt);
					}
				}
				catch (Exception) { }

				if (string.IsNullOrEmpty(ip.Name))
					ip.Name = Path.GetFileNameWithoutExtension(ip.FilePath ?? "?");
				l.Add(ip);
			}

			Matcher.MatchAll(l, lCatalog);
			foreach (InstalledPlugin ip in l)
			{
				ip.LiveVersion = Catalog.GetCachedLiveVersion(ip);
			}
			return l;
		}
	}
}

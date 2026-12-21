using System;
using System.Collections.Generic;

using KeeMan.Infrastructure;
using KeeMan.Install;

namespace KeeMan.Core
{
	internal sealed class CatalogPlugin
	{
		public string Id;
		public string Title;
		public string ShortDesc;
		public string Description;
		public string Note;
		public string Group;
		public string SourceCode;
		public string Download;
		public string Website;
		public string UpdateUrl;
		public string Version;
		/// <summary>Name KeePass reports for the installed plugin (assembly title).</summary>
		public string PluginName;
		/// <summary>SHA-256 of the file behind the download URL for <see cref="Version"/>.</summary>
		public string Sha256;
		/// <summary>Publication date of the download for <see cref="Version"/>, or null.</summary>
		public DateTime? Released;
		/// <summary>The plugin is no longer developed.</summary>
		public bool Discontinued;
		/// <summary>URL of the plugin's PNG icon (32x32), or null.</summary>
		public string IconUrl;
		/// <summary>SHA-256 (lower-case hex) of the icon file.</summary>
		public string IconSha256;
		public List<string> Authors = new List<string>();
		public List<string> Languages = new List<string>();
		public List<string> Similar = new List<string>();

		/// <summary>Version reported by the plugin's update URL (live check).</summary>
		public string LiveVersion;

		/// <summary>
		/// The version file (update URL) is authoritative; the catalog version
		/// is only the fallback when no version file could be read.
		/// </summary>
		public string LatestVersion
		{
			get { return (!string.IsNullOrEmpty(this.LiveVersion) ? this.LiveVersion : this.Version); }
		}

		/// <summary>Download URL with version placeholders filled in, or null.</summary>
		public string ResolvedDownloadUrl
		{
			get
			{
				if (string.IsNullOrEmpty(this.Download)) return null;
				// Use the catalog version for the URL; the live version may
				// not be published under the same file name yet.
				return VersionUtil.FillTemplate(this.Download, this.Version);
			}
		}

		public bool CanDownload
		{
			get { return !string.IsNullOrEmpty(this.ResolvedDownloadUrl); }
		}

		/// <summary>Line breaks and other control characters become spaces (null stays null).</summary>
		private static string SingleLine(string s)
		{
			return ((s != null) ? OpsFile.OneLine(s) : null);
		}

		public static CatalogPlugin FromJson(Dictionary<string, object> d)
		{
			CatalogPlugin p = new CatalogPlugin();
			p.Id = Json.GetString(d, "id");
			// One line: a title with line breaks could fake text in the warnings
			p.Title = SingleLine(Json.GetString(d, "title"));
			p.ShortDesc = Json.GetString(d, "shortdesc");
			p.Description = Json.GetString(d, "description");
			p.Note = Json.GetString(d, "note");
			p.Group = Json.GetString(d, "group");
			p.SourceCode = Json.GetString(d, "sourceCode");
			p.Download = Json.GetString(d, "download");
			p.Website = Json.GetString(d, "website");
			// No website of its own (e.g. KeeOldFormatExport): its entry on keepass.info
			if (string.IsNullOrEmpty(p.Website) && !string.IsNullOrEmpty(p.Id)) p.Website = Catalog.PluginPageUrl(p.Id);
			p.UpdateUrl = Json.GetString(d, "updateUrl");
			p.Version = Json.GetString(d, "version");
			p.PluginName = SingleLine(Json.GetString(d, "pluginName"));
			p.Sha256 = Json.GetString(d, "sha256");
			p.Authors = Catalog.SplitLines(Json.GetStringList(d, "authors"));
			p.Languages = Json.GetStringList(d, "language");
			p.Similar = Json.GetStringList(d, "similar");
			DateTime dtReleased;
			if (DateTime.TryParseExact(Json.GetString(d, "released"), "yyyy-MM-dd",
				System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dtReleased))
				p.Released = dtReleased;
			object oDiscontinued;
			p.Discontinued = (d.TryGetValue("discontinued", out oDiscontinued) && (oDiscontinued is bool) && (bool)oDiscontinued);
			// Icon: only an https URL with a well-formed SHA-256 (the hash comes
			// from the attested index and is checked against the downloaded file)
			Dictionary<string, object> dIcon;
			object oIcon;
			if (d.TryGetValue("icon", out oIcon) && ((dIcon = (oIcon as Dictionary<string, object>)) != null))
			{
				string strFile = Json.GetString(dIcon, "file"), strSha = Json.GetString(dIcon, "sha256");
				if (!string.IsNullOrEmpty(strFile) && strFile.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
					(strSha != null) && System.Text.RegularExpressions.Regex.IsMatch(strSha, "^[0-9a-fA-F]{64}$"))
				{
					p.IconUrl = strFile;
					p.IconSha256 = strSha.ToLowerInvariant();
				}
			}
			if (string.IsNullOrEmpty(p.Title)) p.Title = (p.Id ?? "?");
			if (string.IsNullOrEmpty(p.Group)) p.Group = "Other";
			return p;
		}
	}
}

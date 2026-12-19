using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Integration;

namespace KeeMan.Install
{
	/// <summary>
	/// The operations file: the list of changes that KeeMan writes and the
	/// apply step (src\Install\Scripts\Apply.ps1) carries out after KeePass has exited.
	/// This class is the one definition of its format and of the names both
	/// sides share; Restarter.BuildApplyScript passes those to the script.
	///
	/// UTF-8 with BOM, lines end with CRLF, fields are separated by tabs.
	/// Its SHA-256 is on the apply step's command line, which refuses a
	/// changed file. The first line is Header; the apply step refuses a file
	/// without it (or with another version). Then a line starting with "#"
	/// begins the group of one change; each group is applied completely or
	/// rolled back:
	///   # Kind Title Version        Kind is a ChangeKind name (see
	///                               Restarter.FormatChange)
	///   DEL      path               delete a file below Plugins or a .lngx
	///                               in Languages
	///   RMDIR    path               delete a folder below Plugins
	///   COPY     source target sha  copy a staged file below Plugins/Languages
	///   KPFILE   source target sha  copy a staged file into a portable
	///                               KeePass folder (never Plugins, Languages
	///                               or its configuration)
	///   RUNSETUP setup sha signer   run the KeePass setup; alone in its group
	/// Sources lie in the staging folder; sha is the SHA-256 (hex) of the
	/// downloaded bytes, checked again right before they are written.
	/// </summary>
	internal static class OpsFile
	{
		/// <summary>First line: format and its version.</summary>
		public const string Header = "KEEMAN-OPS\t1";

		public const string Del = "DEL";
		public const string RmDir = "RMDIR";
		public const string Copy = "COPY";
		public const string KpFile = "KPFILE";
		public const string RunSetup = "RUNSETUP";

		/// <summary>Name of the staging folder in KeeMan's work folder.</summary>
		public const string StagingDirName = "staging";

		/// <summary>Suffix of files that the apply step moved aside in place
		/// because they were still in use ("x.dll.keeman-old", "x.dll.keeman-old1").</summary>
		public const string OldSuffix = ".keeman-old";

		/// <summary>KeePass' configuration files (wildcard), never replaced by a KeePass update.</summary>
		public const string KeePassConfigPattern = "KeePass.config*.xml";

		/// <summary>File name of the official KeePass setup (regular expression).</summary>
		public const string SetupNamePattern = @"^KeePass-2(\.\d+)+-Setup\.exe$";

		public static bool IsKeePassConfig(string strFileName)
		{
			return (!string.IsNullOrEmpty(strFileName) &&
				strFileName.StartsWith("KeePass.config", StringComparison.OrdinalIgnoreCase) &&
				strFileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>
		/// Writes the operations file of the changes (KeePass itself first,
		/// then plugins and translations) to the work folder and returns its
		/// path; strHash is the SHA-256 of the file as written.
		/// </summary>
		public static string Write(List<PendingChange> l, string strFileName, out string strHash)
		{
			List<PendingChange> lOrdered = new List<PendingChange>();
			foreach (PendingChange pc in l) { if (KeePassUpdater.IsKeePassUpdate(pc)) lOrdered.Add(pc); }
			foreach (PendingChange pc in l) { if (!KeePassUpdater.IsKeePassUpdate(pc)) lOrdered.Add(pc); }

			StringBuilder sb = new StringBuilder();
			sb.Append(Header + "\r\n");
			foreach (PendingChange pc in lOrdered)
			{
				// Title and version come from the catalog/GitHub: no line breaks or
				// tabs, so they cannot add operation lines
				sb.Append("# " + OneLine(pc.Kind + " " + pc.DisplayName + " " + (pc.Version ?? string.Empty)) + "\r\n");
				if (pc.Setup != null)
				{
					Line(sb, RunSetup, Path(pc.Setup.File), OneLine(pc.Setup.Hash), OneLine(pc.Setup.Signer));
					continue; // the setup is the only operation of its group
				}
				string strCopyOp = (pc.KeePassFiles ? KpFile : Copy);
				foreach (string f in pc.DeleteFiles) Line(sb, Del, Path(f));
				foreach (string d in pc.DeleteDirs) Line(sb, RmDir, Path(d));
				foreach (KeyValuePair<string, string> kvp in pc.Copies)
				{
					string h;
					if (!pc.CopyHashes.TryGetValue(kvp.Key, out h)) h = string.Empty; // no hash: refused when applying
					Line(sb, strCopyOp, Path(kvp.Key), Path(kvp.Value), OneLine(h));
				}
			}

			Directory.CreateDirectory(Settings.WorkDirectory);
			string p = System.IO.Path.Combine(Settings.WorkDirectory, strFileName);
			byte[] pbAll = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
			File.WriteAllBytes(p, pbAll);
			strHash = Integrity.Sha256Hex(pbAll);
			return p;
		}

		private static void Line(StringBuilder sb, string strOp, params string[] vFields)
		{
			sb.Append(strOp);
			foreach (string s in vFields) sb.Append('\t').Append(s);
			sb.Append("\r\n");
		}

		/// <summary>Text without control characters (line breaks, tabs, ...).</summary>
		internal static string OneLine(string s)
		{
			if (string.IsNullOrEmpty(s)) return string.Empty;
			StringBuilder sb = new StringBuilder(s.Length);
			foreach (char ch in s)
				sb.Append((char.IsControl(ch) || (ch == '\u2028') || (ch == '\u2029')) ? ' ' : ch);
			return sb.ToString().Trim();
		}

		/// <summary>A path for the operations file; a path with control
		/// characters would change the file's structure and is refused.</summary>
		private static string Path(string p)
		{
			if (string.IsNullOrEmpty(p)) throw new InvalidOperationException("Empty path in plugin changes.");
			if (p.Any(char.IsControl)) throw new InvalidOperationException("Invalid path in plugin changes: " + OneLine(p));
			return p;
		}
	}
}

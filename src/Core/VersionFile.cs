using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace KeeMan.Core
{
	/// <summary>
	/// A KeePass version information file (a plugin's update URL):
	/// <code>
	/// :&lt;optional Base64 signature&gt;
	/// PluginName:1.2.3
	/// :
	/// </code>
	/// The first character of the header line is the separator; the footer
	/// starts with it as well. Pure parsing, no I/O.
	/// </summary>
	internal sealed class VersionFile
	{
		/// <summary>Separator character, taken from the header line.</summary>
		public char Separator;

		/// <summary>Signature from the header (Base64), null if there is none.</summary>
		public string Signature;

		/// <summary>True if the file ends with a footer line.</summary>
		public bool HasFooter;

		/// <summary>Name/version entries in file order.</summary>
		public readonly List<KeyValuePair<string, string>> Entries = new List<KeyValuePair<string, string>>();

		/// <summary>
		/// Data covered by the signature, as KeePass signs it: the trimmed
		/// non-empty lines between header and footer, each followed by "\n".
		/// </summary>
		public string SignedData = string.Empty;

		/// <summary>
		/// Parses a version file. A file that starts directly with an entry
		/// (no header line) is read with ':' as separator. Null for empty text.
		/// </summary>
		public static VersionFile Parse(string text)
		{
			if (string.IsNullOrEmpty(text)) return null;
			VersionFile vf = new VersionFile();
			StringBuilder sbSigned = new StringBuilder();
			bool bHeader = false;
			foreach (string line in text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n')
				.Select(s => s.Trim()).Where(s => s.Length > 0))
			{
				if (!bHeader)
				{
					bHeader = true;
					if (!char.IsLetterOrDigit(line[0]))
					{
						vf.Separator = line[0];
						string[] vHdr = line.Split(vf.Separator);
						if ((vHdr.Length >= 2) && (vHdr[1].Length > 0)) vf.Signature = vHdr[1];
						continue;
					}
					vf.Separator = ':'; // no header line
				}
				if (line[0] == vf.Separator) { vf.HasFooter = true; break; }
				sbSigned.Append(line).Append('\n');

				int i = line.LastIndexOf(vf.Separator);
				if (i <= 0) continue;
				string name = line.Substring(0, i).Trim();
				string ver = line.Substring(i + 1).Trim();
				vf.Entries.Add(new KeyValuePair<string, string>(name, ver));
			}
			vf.SignedData = sbSigned.ToString();
			return vf;
		}
	}
}

using System;
using System.IO;

using KeeMan.Infrastructure;

namespace KeeMan.Install
{
	/// <summary>
	/// A fresh folder below the staging folder for the files of one change.
	/// Files are written from the downloaded bytes, and their SHA-256 is
	/// computed from the same bytes: the apply step checks it again.
	/// </summary>
	internal sealed class StagingArea
	{
		private readonly string m_strDir;

		public string Directory
		{
			get { return m_strDir; }
		}

		private StagingArea(string strDir)
		{
			m_strDir = strDir;
		}

		/// <summary>Creates (or empties) the folder strName below the staging folder.</summary>
		public static StagingArea Create(string strName)
		{
			string p = Path.Combine(Installer.StagingRoot, strName);
			if (System.IO.Directory.Exists(p)) System.IO.Directory.Delete(p, true);
			System.IO.Directory.CreateDirectory(p);
			return new StagingArea(p);
		}

		/// <summary>
		/// Writes the bytes to strRel (relative path) and returns the file's full
		/// path, or null if strRel would leave the folder.
		/// </summary>
		public string Write(string strRel, byte[] pb, out string strHash)
		{
			strHash = null;
			string strRoot = Path.GetFullPath(m_strDir).TrimEnd('\\') + "\\";
			string p = Path.GetFullPath(Path.Combine(strRoot, strRel));
			if (!p.StartsWith(strRoot, StringComparison.OrdinalIgnoreCase) || (p.Length == strRoot.Length)) return null;
			System.IO.Directory.CreateDirectory(Path.GetDirectoryName(p));
			File.WriteAllBytes(p, pb);
			strHash = Integrity.Sha256Hex(pb);
			return p;
		}
	}
}

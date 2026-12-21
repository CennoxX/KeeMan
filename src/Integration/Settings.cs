using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using KeePass.App.Configuration;

namespace KeeMan.Integration
{
	/// <summary>Options stored in KeePass' configuration file (CustomConfig).</summary>
	internal static class Settings
	{
		private const string Prefix = "KeeMan.";

		public static string DataDirectory
		{
			get
			{
				string s = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
				return Path.Combine(Path.Combine(s, "KeePass"), "KeeMan");
			}
		}

		public static string WorkDirectory
		{
			get { return Path.Combine(Path.GetTempPath(), "KeeMan"); }
		}

		/// <summary>Writes a cache file in DataDirectory (UTF-8 without BOM); false on errors.</summary>
		internal static bool TryWriteCache(string strFile, string strText)
		{
			return TryWriteCache(strFile, new UTF8Encoding(false).GetBytes(strText));
		}

		/// <summary>Writes a cache file in DataDirectory; false on errors.</summary>
		internal static bool TryWriteCache(string strFile, byte[] pb)
		{
			try
			{
				Directory.CreateDirectory(DataDirectory);
				File.WriteAllBytes(strFile, pb);
				return true;
			}
			catch (Exception) { return false; }
		}

		/// <summary>
		/// Writes a cache file together with the server's ETag of its content
		/// (kept next to it as "&lt;file&gt;.etag"; none if strETag is null).
		/// The old ETag is removed first, so it never belongs to other content.
		/// </summary>
		internal static void TryWriteCache(string strFile, string strText, string strETag)
		{
			TryWriteCache(strFile, new UTF8Encoding(false).GetBytes(strText), strETag);
		}

		internal static void TryWriteCache(string strFile, byte[] pb, string strETag)
		{
			string strETagFile = strFile + ".etag";
			try { if (File.Exists(strETagFile)) File.Delete(strETagFile); }
			catch (Exception) { return; }
			if (TryWriteCache(strFile, pb) && !string.IsNullOrEmpty(strETag)) TryWriteCache(strETagFile, strETag);
		}

		/// <summary>ETag of a cache file's content (see the overload of TryWriteCache
		/// with an ETag); null if there is none.</summary>
		internal static string TryReadCacheETag(string strFile)
		{
			if (!File.Exists(strFile)) return null;
			string s = TryReadCache(strFile + ".etag");
			return (string.IsNullOrEmpty(s) ? null : s.Trim());
		}

		/// <summary>Text of a cache file; null if it does not exist or cannot be read.</summary>
		internal static string TryReadCache(string strFile)
		{
			try { return (File.Exists(strFile) ? File.ReadAllText(strFile, Encoding.UTF8) : null); }
			catch (Exception) { return null; }
		}

		private static AceCustomConfig Cfg
		{
			get
			{
				try
				{
					if (KeePass.Program.Config != null) return KeePass.Program.Config.CustomConfig;
				}
				catch (Exception) { }
				return null;
			}
		}

		private static string GetString(string key, string def)
		{
			AceCustomConfig c = Cfg;
			if (c == null) return def;
			string s = c.GetString(Prefix + key, null);
			return ((s != null) ? s : def);
		}

		private static void SetString(string key, string value)
		{
			AceCustomConfig c = Cfg;
			if (c != null) c.SetString(Prefix + key, value);
		}

		/// <summary>
		/// Removes all of KeeMan's entries from KeePass' configuration and saves
		/// it (used when KeeMan uninstalls itself). Saving here does not depend
		/// on whether KeePass saves its configuration before or after unloading
		/// the plugins; a later save by KeePass writes the same state.
		/// </summary>
		public static void RemoveAll()
		{
			AceCustomConfig c = Cfg;
			if (c == null) return;

			List<string> lKeys = new List<string>();
			lKeys.Add(Prefix + "LastNotified");
			try
			{
				// All keys: also catches keys of older versions
				lKeys.AddRange(KpReflection.GetCustomConfigKeys(c).Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)));
			}
			catch (Exception) { }

			foreach (string k in lKeys.Distinct())
			{
				try { c.SetString(k, null); }
				catch (Exception) { }
			}

			try { AppConfigSerializer.Save(KeePass.Program.Config); }
			catch (Exception) { }
		}

		private static bool g_bPwHintShown = false;

		/// <summary>The notice about KeePass' "Remember master password" option
		/// was shown (reset as soon as that option is on again). Only kept in
		/// memory; at startup, any entry in LastNotified means it was shown.</summary>
		public static bool RememberPwHintShown
		{
			get { return g_bPwHintShown; }
			set
			{
				g_bPwHintShown = value;
				if (value && (LastNotified.Length == 0)) LastNotified = "pwhint";
			}
		}

		/// <summary>Signature of the update set the user was last notified about
		/// ("pwhint" if only the master password notice was shown so far).</summary>
		public static string LastNotified
		{
			get { return GetString("LastNotified", string.Empty); }
			set { SetString("LastNotified", value); }
		}
	}
}

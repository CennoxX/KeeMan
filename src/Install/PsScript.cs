using System;
using System.Collections.Generic;
using System.Text;

namespace KeeMan.Install
{
	/// <summary>
	/// One of the scripts in src\Install\Scripts with its parameters set in front of
	/// it ("$Name = value" lines). Each script names its parameters in a
	/// "# Params:" line; building fails if a parameter is missing or unknown,
	/// so C# and the script cannot drift apart unnoticed.
	/// </summary>
	internal sealed class PsScript
	{
		private readonly string m_strScript;
		private readonly StringBuilder m_sb = new StringBuilder();
		private readonly List<string> m_lNames = new List<string>();

		public PsScript(string strScript)
		{
			m_strScript = strScript;
		}

		/// <summary>A string, embedded Base64-encoded (see Restarter.PsB64).</summary>
		public PsScript Set(string strName, string strValue)
		{
			return SetRaw(strName, Restarter.PsB64(strValue));
		}

		public PsScript Set(string strName, int nValue)
		{
			return SetRaw(strName, nValue.ToString());
		}

		/// <summary>1 or 0, as the scripts compare them.</summary>
		public PsScript Set(string strName, bool bValue)
		{
			return SetRaw(strName, (bValue ? "1" : "0"));
		}

		/// <summary>A PowerShell expression as it is.</summary>
		public PsScript SetRaw(string strName, string strExpression)
		{
			m_lNames.Add(strName);
			m_sb.Append("$" + strName + " = " + strExpression + "\n");
			return this;
		}

		public override string ToString()
		{
			List<string> lDeclared = DeclaredParams(m_strScript);
			List<string> lMissing = lDeclared.FindAll(delegate(string s) { return !m_lNames.Contains(s); });
			List<string> lUnknown = m_lNames.FindAll(delegate(string s) { return !lDeclared.Contains(s); });
			if ((lMissing.Count > 0) || (lUnknown.Count > 0))
				throw new InvalidOperationException("Script parameters do not match. Missing: " +
					string.Join(", ", lMissing.ToArray()) + "; unknown: " + string.Join(", ", lUnknown.ToArray()));
			return m_sb.ToString() + m_strScript;
		}

		/// <summary>The names in the script's "# Params:" lines.</summary>
		internal static List<string> DeclaredParams(string strScript)
		{
			List<string> l = new List<string>();
			foreach (string strLine in strScript.Replace("\r\n", "\n").Split('\n'))
			{
				string t = strLine.Trim();
				if (!t.StartsWith("# Params:", StringComparison.Ordinal)) continue;
				foreach (string s in t.Substring(9).Split(new char[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
					l.Add(s.TrimStart('$'));
			}
			return l;
		}
	}
}

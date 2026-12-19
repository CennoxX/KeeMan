using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace KeeMan.Infrastructure
{
	/// <summary>
	/// Minimal JSON reader (objects become Dictionary&lt;string, object&gt;,
	/// arrays List&lt;object&gt;, numbers double). Avoids extra assembly
	/// references, which keeps PLGX compilation simple.
	/// </summary>
	internal static class Json
	{
		/// <summary>Maximum nesting of objects and arrays. Real data needs 3-4 levels;
		/// the limit keeps deeply nested input from overflowing the stack (which
		/// would end the KeePass process).</summary>
		private const int MaxDepth = 32;

		public static object Parse(string s)
		{
			if (s == null) throw new ArgumentNullException("s");
			int i = 0;
			object v = ParseValue(s, ref i, 0);
			SkipWs(s, ref i);
			if (i != s.Length) throw new FormatException("Unexpected data after JSON value at " + i + ".");
			return v;
		}

		private static void SkipWs(string s, ref int i)
		{
			while (i < s.Length && char.IsWhiteSpace(s[i])) ++i;
		}

		private static object ParseValue(string s, ref int i, int depth)
		{
			SkipWs(s, ref i);
			if (i >= s.Length) throw new FormatException("Unexpected end of JSON.");
			char c = s[i];
			if ((c == '{') || (c == '['))
			{
				if (depth >= MaxDepth) throw new FormatException("JSON nested too deeply at " + i + ".");
				if (c == '{') return ParseObject(s, ref i, depth + 1);
				return ParseArray(s, ref i, depth + 1);
			}
			if (c == '"') return ParseString(s, ref i);
			if (Match(s, ref i, "true")) return true;
			if (Match(s, ref i, "false")) return false;
			if (Match(s, ref i, "null")) return null;
			return ParseNumber(s, ref i);
		}

		private static bool Match(string s, ref int i, string lit)
		{
			if (string.CompareOrdinal(s, i, lit, 0, lit.Length) == 0)
			{
				i += lit.Length;
				return true;
			}
			return false;
		}

		private static Dictionary<string, object> ParseObject(string s, ref int i, int depth)
		{
			Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
			++i; // {
			SkipWs(s, ref i);
			if (i < s.Length && s[i] == '}') { ++i; return d; }
			while (true)
			{
				SkipWs(s, ref i);
				if (i >= s.Length || s[i] != '"') throw new FormatException("Expected property name at " + i + ".");
				string k = ParseString(s, ref i);
				SkipWs(s, ref i);
				if (i >= s.Length || s[i] != ':') throw new FormatException("Expected ':' at " + i + ".");
				++i;
				d[k] = ParseValue(s, ref i, depth);
				SkipWs(s, ref i);
				if (i >= s.Length) throw new FormatException("Unexpected end of JSON object.");
				if (s[i] == ',') { ++i; continue; }
				if (s[i] == '}') { ++i; return d; }
				throw new FormatException("Expected ',' or '}' at " + i + ".");
			}
		}

		private static List<object> ParseArray(string s, ref int i, int depth)
		{
			List<object> l = new List<object>();
			++i; // [
			SkipWs(s, ref i);
			if (i < s.Length && s[i] == ']') { ++i; return l; }
			while (true)
			{
				l.Add(ParseValue(s, ref i, depth));
				SkipWs(s, ref i);
				if (i >= s.Length) throw new FormatException("Unexpected end of JSON array.");
				if (s[i] == ',') { ++i; continue; }
				if (s[i] == ']') { ++i; return l; }
				throw new FormatException("Expected ',' or ']' at " + i + ".");
			}
		}

		private static string ParseString(string s, ref int i)
		{
			++i; // "
			StringBuilder sb = new StringBuilder();
			while (i < s.Length)
			{
				char c = s[i++];
				if (c == '"') return sb.ToString();
				if (c != '\\') { sb.Append(c); continue; }
				if (i >= s.Length) break;
				char e = s[i++];
				switch (e)
				{
					case '"': sb.Append('"'); break;
					case '\\': sb.Append('\\'); break;
					case '/': sb.Append('/'); break;
					case 'b': sb.Append('\b'); break;
					case 'f': sb.Append('\f'); break;
					case 'n': sb.Append('\n'); break;
					case 'r': sb.Append('\r'); break;
					case 't': sb.Append('\t'); break;
					case 'u':
						if (i + 4 > s.Length) throw new FormatException("Invalid \\u escape.");
						sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber,
							CultureInfo.InvariantCulture));
						i += 4;
						break;
					default: throw new FormatException("Invalid escape '\\" + e + "'.");
				}
			}
			throw new FormatException("Unterminated JSON string.");
		}

		private static object ParseNumber(string s, ref int i)
		{
			int start = i;
			while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) ++i;
			if (i == start) throw new FormatException("Unexpected character '" + s[i] + "' at " + i + ".");
			return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
		}

		// ---- helpers for reading parsed values ----

		public static string GetString(Dictionary<string, object> d, string key)
		{
			object o;
			if (d == null || !d.TryGetValue(key, out o) || o == null) return null;
			string str = o as string;
			if (str != null) return str;
			if (o is double) return ((double)o).ToString(CultureInfo.InvariantCulture);
			return o.ToString();
		}

		public static List<string> GetStringList(Dictionary<string, object> d, string key)
		{
			List<string> r = new List<string>();
			object o;
			if (d == null || !d.TryGetValue(key, out o) || o == null) return r;
			List<object> l = o as List<object>;
			if (l == null)
			{
				string str = o as string;
				if (!string.IsNullOrEmpty(str)) r.Add(str);
				return r;
			}
			r.AddRange(l.Where(x => x != null).Select(x => x.ToString()));
			return r;
		}
	}
}

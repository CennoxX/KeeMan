using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace KeeMan.Integration
{
	/// <summary>
	/// All access to KeePass internals (non-public members, internal types,
	/// names of its controls), so a change in KeePass shows up in one place.
	/// Every accessor returns null/false if a member is missing; debug builds
	/// then write a trace line.
	/// </summary>
	internal static class KpReflection
	{
		private const BindingFlags Bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
		private const BindingFlags BfStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

		// Internal KeePass types, compared by identity (not by name)
		private static readonly Type TypePluginManager = typeof(KeePass.Program).Assembly.GetType("KeePass.Plugins.PluginManager");
		private static readonly Type TypePluginInfo = typeof(KeePass.Program).Assembly.GetType("KeePass.Plugins.PluginInfo");

		/// <summary>Names of controls in KeePass' plugins dialog (KeePass.Forms.PluginsForm).</summary>
		internal static class PluginsForm
		{
			public const string TypeName = "KeePass.Forms.PluginsForm";
			public const string List = "m_lvPlugins";
			public const string BtnMore = "m_btnMore";
			public const string BtnOpenFolder = "m_btnOpenFolder";
			public const string BtnClose = "m_btnClose";
			public const string GrpCache = "m_grpCache";
			public const string LblCacheSize = "m_lblCacheSize";
			public const string BtnClearCache = "m_btnClearCache";
			public const string CbCacheDeleteOld = "m_cbCacheDeleteOld";
		}

		private const string UpdateCheckFormType = "KeePass.Forms.UpdateCheckForm";

		private static void Miss(string strMember)
		{
			if (BuildInfo.Debug) System.Diagnostics.Trace.WriteLine("KeeMan: KeePass member not found: " + strMember);
		}

		private static T Field<T>(object o, string strName) where T : class
		{
			if (o == null) return null;
			FieldInfo fi = o.GetType().GetField(strName, Bf);
			if (fi == null) { Miss(o.GetType().Name + "." + strName); return null; }
			return (fi.GetValue(o) as T);
		}

		/// <summary>An (object, EventArgs) method of o as event handler, or null.</summary>
		private static EventHandler Handler(object o, string strName)
		{
			if (o == null) return null;
			MethodInfo mi = o.GetType().GetMethod(strName, Bf, null,
				new Type[] { typeof(object), typeof(EventArgs) }, null);
			if (mi == null) { Miss(o.GetType().Name + "." + strName); return null; }
			return (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), o, mi);
		}

		// ---- Main window ----

		/// <summary>Tools > Plugins and KeePass' own handler of it.</summary>
		public static bool GetToolsPluginsMenu(Form mf, out ToolStripMenuItem tsmi, out EventHandler eh)
		{
			return GetMenu(mf, "m_menuToolsPlugins", "OnToolsPlugins", out tsmi, out eh);
		}

		/// <summary>View > Change Language and KeePass' own handler of it.</summary>
		public static bool GetChangeLanguageMenu(Form mf, out ToolStripMenuItem tsmi, out EventHandler eh)
		{
			return GetMenu(mf, "m_menuChangeLanguage", "OnMenuChangeLanguage", out tsmi, out eh);
		}

		private static bool GetMenu(Form mf, string strField, string strHandler, out ToolStripMenuItem tsmi,
			out EventHandler eh)
		{
			tsmi = Field<ToolStripMenuItem>(mf, strField);
			eh = Handler(mf, strHandler);
			return ((tsmi != null) && (eh != null));
		}

		/// <summary>Does the item still have a Click handler with the method of eh
		/// (by name: also another delegate of it)?</summary>
		public static bool HasClickHandler(ToolStripItem tsi, EventHandler eh)
		{
			try
			{
				PropertyInfo piEvents = typeof(System.ComponentModel.Component).GetProperty("Events", Bf);
				FieldInfo fiKey = typeof(ToolStripItem).GetField("EventClick", BfStatic);
				System.ComponentModel.EventHandlerList ehl = (piEvents.GetValue(tsi, null) as
					System.ComponentModel.EventHandlerList);
				if (ehl == null) return false;
				Delegate d = ehl[fiKey.GetValue(null)];
				if (d == null) return false;
				foreach (Delegate x in d.GetInvocationList())
				{
					if (x.Method.Name == eh.Method.Name) return true;
				}
			}
			catch (Exception) { }
			return false;
		}

		/// <summary>Closes KeePass like File > Exit (the tray's Exit if that is
		/// missing); false if neither exists.</summary>
		public static bool InvokeFileExit(Form mf)
		{
			MethodInfo mi = new string[] { "OnFileExit", "OnTrayExit" }.Select(n => mf.GetType().GetMethod(n, Bf, null,
				new Type[] { typeof(object), typeof(EventArgs) }, null)).FirstOrDefault(m => m != null);
			if (mi != null)
			{
				mi.Invoke(mf, new object[] { mf, EventArgs.Empty });
				return true;
			}
			Miss("MainForm.OnFileExit");
			return false;
		}

		// ---- Update check dialog ----

		public static bool IsUpdateCheckForm(Form f)
		{
			return ((f != null) && (f.GetType().FullName == UpdateCheckFormType));
		}

		/// <summary>The components the dialog lists.</summary>
		public static List<KeePass.Util.UpdateComponentInfo> GetUpdateCheckInfo(Form f)
		{
			return Field<List<KeePass.Util.UpdateComponentInfo>>(f, "m_lInfo");
		}

		/// <summary>The dialog's list and its own double-click handler.</summary>
		public static bool GetUpdateCheckList(Form f, out ListView lv, out EventHandler ehActivate)
		{
			lv = Field<ListView>(f, "m_lvInfo");
			ehActivate = Handler(f, "OnInfoItemActivate");
			return ((lv != null) && (ehActivate != null));
		}

		/// <summary>KeePass' table of version-file signature keys (key: lowercased URL).</summary>
		public static Dictionary<string, string> GetFileSigKeys()
		{
			FieldInfo fi = typeof(KeePass.Util.UpdateCheckEx).GetField("g_dFileSigKeys", BfStatic);
			if (fi == null) { Miss("UpdateCheckEx.g_dFileSigKeys"); return null; }
			return (fi.GetValue(null) as Dictionary<string, string>);
		}

		// ---- Plugins dialog ----

		public static bool IsPluginsForm(Form f)
		{
			return ((f != null) && (f.GetType().FullName == PluginsForm.TypeName));
		}

		/// <summary>A control of KeePass' plugins dialog (see PluginsForm), or null.</summary>
		public static Control FindControl(Form f, string strName)
		{
			Control[] a = f.Controls.Find(strName, true);
			if (a.Length == 0) { Miss(f.GetType().Name + "." + strName); return null; }
			return a[0];
		}

		/// <summary>Texts of the controls of KeePass' plugins dialog (translated), by field name.</summary>
		public static Dictionary<string, string> GetPluginsFormTexts()
		{
			Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
			using (KeePass.Forms.PluginsForm f = new KeePass.Forms.PluginsForm())
			{
				try { KeePass.Program.Translation.ApplyTo(f); }
				catch (Exception) { }
				foreach (FieldInfo fi in typeof(KeePass.Forms.PluginsForm).GetFields(
					BindingFlags.Instance | BindingFlags.NonPublic))
				{
					Control c = (fi.GetValue(f) as Control);
					if ((c != null) && !string.IsNullOrEmpty(c.Text)) d[fi.Name] = c.Text;
				}
			}
			return d;
		}

		// ---- Others ----

		/// <summary>
		/// The proxy from KeePass' options, with credentials (KeePassLib's
		/// internal IOConnection.GetWebProxy). True: use prx (null: no proxy);
		/// false: KeePass sets none (then the system default applies).
		/// </summary>
		public static bool GetWebProxy(out System.Net.IWebProxy prx)
		{
			prx = null;
			MethodInfo mi = typeof(KeePassLib.Serialization.IOConnection).GetMethod("GetWebProxy", BfStatic, null,
				new Type[] { typeof(System.Net.IWebProxy).MakeByRefType() }, null);
			if ((mi == null) || (mi.ReturnType != typeof(bool))) { Miss("IOConnection.GetWebProxy"); return false; }
			object[] v = new object[] { null };
			bool b = (bool)mi.Invoke(null, v);
			prx = (v[0] as System.Net.IWebProxy);
			return b;
		}

		/// <summary>Image from KeePass' internal resources (by name), or null.</summary>
		public static Image GetResourceImage(string strName)
		{
			try
			{
				Type t = typeof(KeePass.Program).Assembly.GetType("KeePass.Properties.Resources");
				PropertyInfo pi = ((t != null) ? t.GetProperty(strName, BfStatic) : null);
				if (pi == null) { Miss("Resources." + strName); return null; }
				return (pi.GetValue(null, null) as Image);
			}
			catch (Exception) { return null; }
		}

		/// <summary>Keys of all custom configuration items (Serialize() is internal).</summary>
		public static List<string> GetCustomConfigKeys(KeePass.App.Configuration.AceCustomConfig c)
		{
			List<string> l = new List<string>();
			MethodInfo mi = typeof(KeePass.App.Configuration.AceCustomConfig).GetMethod("Serialize", Bf);
			if (mi == null) { Miss("AceCustomConfig.Serialize"); return l; }
			Array a = (mi.Invoke(c, null) as Array);
			if (a == null) return l;
			foreach (object o in a)
			{
				if (o == null) continue;
				PropertyInfo pi = o.GetType().GetProperty("Key");
				string k = ((pi != null) ? (pi.GetValue(o, null) as string) : null);
				if (k != null) l.Add(k);
			}
			return l;
		}

		private static object GetPluginManager()
		{
			object mf = KeePass.Program.MainForm;
			if (mf == null) return null;
			Type t = mf.GetType();

			PropertyInfo pi = t.GetProperty("PluginManager", Bf);
			if (pi != null) return pi.GetValue(mf, null);

			foreach (FieldInfo fi in t.GetFields(Bf))
			{
				if ((TypePluginManager != null) && (fi.FieldType == TypePluginManager)) return fi.GetValue(mf);
			}
			return null;
		}

		private static T Get<T>(object o, string strProp) where T : class
		{
			if (o == null) return null;
			PropertyInfo pi = o.GetType().GetProperty(strProp, Bf);
			if (pi == null) return null;
			try { return (pi.GetValue(o, null) as T); }
			catch (Exception) { return null; }
		}

		public static LoadedPlugin FromPluginInfo(object o)
		{
			if (o == null) return null;
			LoadedPlugin lp = new LoadedPlugin();
			lp.Name = Get<string>(o, "Name");
			lp.FileVersion = Get<string>(o, "FileVersion");
			lp.FilePath = Get<string>(o, "FilePath");
			lp.DisplayFilePath = Get<string>(o, "DisplayFilePath");
			lp.Author = Get<string>(o, "Author");
			lp.Description = Get<string>(o, "Description");
			lp.Interface = Get<KeePass.Plugins.Plugin>(o, "Interface");
			return lp;
		}

		public static List<LoadedPlugin> GetLoadedPlugins()
		{
			List<LoadedPlugin> l = new List<LoadedPlugin>();
			try
			{
				IEnumerable e = (GetPluginManager() as IEnumerable);
				if (e == null) return l;
				foreach (object o in e)
				{
					LoadedPlugin lp = FromPluginInfo(o);
					if (lp != null) l.Add(lp);
				}
			}
			catch (Exception) { }
			return l;
		}

		public static bool IsPluginInfo(object o)
		{
			return ((o != null) && (TypePluginInfo != null) && (o.GetType() == TypePluginInfo));
		}
	}
}

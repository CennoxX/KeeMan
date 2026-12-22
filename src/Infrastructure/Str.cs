using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Resources;

using KeePass.Resources;

using KeeMan.Integration;

namespace KeeMan.Infrastructure
{
	/// <summary>
	/// UI strings from the embedded resources Resources\Strings.resx (English,
	/// default) and Resources\Strings_xx.resx (one per language, e.g. _de).
	/// The language follows KeePass' UI language, not Windows'. A text missing
	/// in a language file falls back to English.
	/// </summary>
	internal static class Str
	{
		private static Dictionary<string, string> g_dDefault = null;
		private static Dictionary<string, string> g_dLang = null;
		private static readonly object g_oSync = new object();

		private static string R(string strKey)
		{
			EnsureLoaded();
			string s;
			if ((g_dLang != null) && g_dLang.TryGetValue(strKey, out s) && !string.IsNullOrEmpty(s)) return s;
			if ((g_dDefault != null) && g_dDefault.TryGetValue(strKey, out s)) return s;
			// Missing text: show the key, marked (never used as a format string by intent)
			return "[" + strKey + "]";
		}

		private static Dictionary<string, string> g_dPluginsForm = null;

		/// <summary>
		/// Text of a control in KeePass' plugins dialog (translated), e.g. the
		/// plugin cache group: KeeMan shows the same controls and reuses
		/// KeePass' texts instead of keeping its own copies.
		/// </summary>
		private static string PluginsFormText(string strControl)
		{
			lock (g_oSync)
			{
				if (g_dPluginsForm == null)
				{
					try { g_dPluginsForm = KpReflection.GetPluginsFormTexts(); }
					catch (Exception) { g_dPluginsForm = new Dictionary<string, string>(StringComparer.Ordinal); }
				}
				string s;
				return (g_dPluginsForm.TryGetValue(strControl, out s) ? s : strControl);
			}
		}

		/// <summary>
		/// Formats a count with the singular (key + "1") or plural text
		/// (key + "N"), e.g. "1 Plugin-Update" / "2 Plugin-Updates".
		/// </summary>
		private static string Count(string strKey, long n)
		{
			return string.Format(R(strKey + ((n == 1) ? "1" : "N")), n);
		}

		private static void EnsureLoaded()
		{
			lock (g_oSync)
			{
				if (g_dDefault != null) return;

				string strIso = null;
				try { strIso = KeePass.Program.Translation.Properties.Iso6391Code; }
				catch (Exception) { }

				// Found by name ending, independent of the namespace prefix
				// (DLL build and KeePass' PLGX compiler may differ there).
				Assembly asm = typeof(Str).Assembly;
				string strDefault = null, strLang = null;
				foreach (string n in asm.GetManifestResourceNames())
				{
					if (n.EndsWith(".Strings.resources", StringComparison.OrdinalIgnoreCase)) strDefault = n;
					else if (!string.IsNullOrEmpty(strIso) && n.EndsWith(".Strings_" + strIso + ".resources",
						StringComparison.OrdinalIgnoreCase)) strLang = n;
				}
				g_dLang = ReadResources(asm, strLang);
				g_dDefault = (ReadResources(asm, strDefault) ?? new Dictionary<string, string>());
			}
		}

		private static Dictionary<string, string> ReadResources(Assembly asm, string strName)
		{
			if (strName == null) return null;
			try
			{
				Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
				using (Stream st = asm.GetManifestResourceStream(strName))
				{
					if (st == null) return null;
					using (ResourceReader rr = new ResourceReader(st))
					{
						foreach (DictionaryEntry de in rr)
						{
							string v = (de.Value as string);
							if (v != null) d[(string)de.Key] = v;
						}
					}
				}
				return d;
			}
			catch (Exception) { return null; }
		}

		// Menu / general
		public static string UpdateManager { get { return R("UpdateManager"); } }
		public static string MenuOpen { get { return R("MenuOpen"); } }
		public static string MenuRestart { get { return R("MenuRestart"); } }
		public static string ButtonInPluginsForm { get { return R("ButtonInPluginsForm"); } }
		public static string UpdatesAvailable(long n) { return Count("UpdatesAvailableFmt", n); }
		public static string AskOpenManager { get { return R("AskOpenManager"); } }
		public static string NoUpdates { get { return R("NoUpdates"); } }

		// List / filter
		public static string ColInstalled { get { return KPRes.Installed; } }
		public static string ColAvailable { get { return KPRes.Available; } }
		public static string ColStatus { get { return KPRes.Status; } }
		public static string ColUpdate { get { return R("ColUpdate"); } }
		public static string AllCategories { get { return R("AllCategories"); } }
		public static string FilterAll { get { return R("FilterAll"); } }
		public static string FilterInstalled { get { return KPRes.Installed; } }
		public static string FilterUpdates { get { return R("FilterUpdates"); } }
		public static string FilterNotInstalled { get { return KPRes.NotInstalled; } }
		public static string FilterPending { get { return R("FilterPending"); } }

		// Status values
		public static string StInstalled { get { return KPRes.Installed; } }
		public static string StUpdate { get { return R("StUpdate"); } }
		public static string StNotInstalled { get { return KPRes.NotInstalled; } }
		public static string StNoDownload { get { return R("StNoDownload"); } }
		public static string StNotInCatalog { get { return R("StNotInCatalog"); } }
		public static string StPendingInstall { get { return R("StPendingInstall"); } }
		public static string StPendingUpdate { get { return R("StPendingUpdate"); } }
		public static string StPendingUninstall { get { return R("StPendingUninstall"); } }
		public static string StPendingActivate { get { return R("StPendingActivate"); } }
		public static string UpToDate { get { return KPRes.UpToDate; } }

		// Buttons
		public static string BtnInstall { get { return R("BtnInstall"); } }
		public static string BtnUpdate { get { return R("BtnUpdate"); } }
		public static string BtnUninstall { get { return R("BtnUninstall"); } }
		public static string BtnUndo { get { return R("BtnUndo"); } }
		public static string BtnWebsite { get { return R("BtnWebsite"); } }
		public static string BtnUpdateAll { get { return R("BtnUpdateAll"); } }
		public static string BtnApplyRestart { get { return R("BtnApplyRestart"); } }
		public static string BtnOpenFolder { get { return PluginsFormText(KpReflection.PluginsForm.BtnOpenFolder); } }

		// Plugins dialog
		public static string BannerDesc { get { return R("BannerDesc"); } }
		public static string PluginCache { get { return PluginsFormText(KpReflection.PluginsForm.GrpCache); } }
		public static string PluginCacheSize { get { return PluginsFormText(KpReflection.PluginsForm.LblCacheSize); } }
		public static string PluginCacheClear { get { return PluginsFormText(KpReflection.PluginsForm.BtnClearCache); } }
		public static string PluginCacheDeleteOld { get { return PluginsFormText(KpReflection.PluginsForm.CbCacheDeleteOld); } }

		// Details
		public static string Note { get { return R("Note"); } }
		public static string Similar { get { return R("Similar"); } }
		public static string Website { get { return R("Website"); } }
		public static string LastChanged { get { return R("LastChanged"); } }
		public static string Discontinued { get { return R("Discontinued"); } }
		public static string SourceCode { get { return R("SourceCode"); } }
		public static string InstalledFile { get { return R("InstalledFile"); } }
		public static string IntegrityLabel { get { return R("IntegrityLabel"); } }

		// Status bar
		public static string LoadingCatalog { get { return R("LoadingCatalog"); } }
		public static string CheckingVersions { get { return R("CheckingVersions"); } }
		public static string CatalogFmt { get { return R("CatalogFmt"); } }
		public static string PluginsAvailable(long n) { return Count("PluginsAvailableFmt", n); }
		public static string UpdateCount(long n) { return Count("UpdateCountFmt", n); }
		public static string CatalogOffline { get { return R("CatalogOffline"); } }
		public static string DownloadingFmt { get { return R("DownloadingFmt"); } }
		public static string Pending(long n) { return Count("PendingFmt", n); }
		public static string CatalogLoadFailed { get { return R("CatalogLoadFailed"); } }
		public static string CatalogNotAttestedFmt { get { return R("CatalogNotAttestedFmt"); } }

		// Installer
		public static string NoDownload { get { return R("NoDownload"); } }
		public static string EmptyDownload { get { return R("EmptyDownload"); } }
		public static string HtmlInsteadOfFile { get { return R("HtmlInsteadOfFile"); } }
		public static string UnknownFileType { get { return R("UnknownFileType"); } }
		public static string NoPluginInArchive { get { return R("NoPluginInArchive"); } }
		public static string HashVerified { get { return R("HashVerified"); } }
		public static string HashMismatch { get { return R("HashMismatch"); } }
		public static string HashMismatchCancelled { get { return R("HashMismatchCancelled"); } }
		public static string MismatchIntroFmt { get { return R("MismatchIntroFmt"); } }
		public static string MismatchCatalogCauses { get { return R("MismatchCatalogCauses"); } }
		public static string MismatchPublisherCauses { get { return R("MismatchPublisherCauses"); } }
		public static string MismatchAsk { get { return R("MismatchAsk"); } }
		public static string InsecureIntroFmt { get { return R("InsecureIntroFmt"); } }
		public static string InsecureRisk { get { return R("InsecureRisk"); } }
		public static string InsecureHashOkFmt { get { return R("InsecureHashOkFmt"); } }
		public static string InsecureNoHash { get { return R("InsecureNoHash"); } }
		public static string InsecureCancelled { get { return R("InsecureCancelled"); } }
		public static string HashNotAvailable { get { return R("HashNotAvailable"); } }
		public static string HashUncheckedFmt { get { return R("HashUncheckedFmt"); } }
		public static string UncheckedIntroFmt { get { return R("UncheckedIntroFmt"); } }
		public static string UncheckedCauses { get { return R("UncheckedCauses"); } }
		public static string UncheckedCancelled { get { return R("UncheckedCancelled"); } }
		public static string HashLookupFailedFmt { get { return R("HashLookupFailedFmt"); } }
		public static string LookupFailedIntroFmt { get { return R("LookupFailedIntroFmt"); } }
		public static string LookupFailedCauses { get { return R("LookupFailedCauses"); } }
		public static string OriginUnlistedFmt { get { return R("OriginUnlistedFmt"); } }
		public static string OriginUnlistedCauses { get { return R("OriginUnlistedCauses"); } }
		public static string OriginLookupFailedFmt { get { return R("OriginLookupFailedFmt"); } }
		public static string OriginLookupFailedHint { get { return R("OriginLookupFailedHint"); } }
		public static string OriginCancelled { get { return R("OriginCancelled"); } }
		public static string Expected { get { return R("Expected"); } }
		public static string Actual { get { return R("Actual"); } }
		public static string LanguageNoHash { get { return R("LanguageNoHash"); } }
		public static string LanguagesCategory { get { return R("LanguagesCategory"); } }
		public static string KpUpdateTitle { get { return R("KpUpdateTitle"); } }
		public static string KpUpdateAskFmt { get { return R("KpUpdateAskFmt"); } }
		public static string KpUpdateHowSetup { get { return R("KpUpdateHowSetup"); } }
		public static string KpUpdateHowPortable { get { return R("KpUpdateHowPortable"); } }
		public static string KpUpdateMsi { get { return R("KpUpdateMsi"); } }
		public static string KpUpdateMsiAskFmt { get { return R("KpUpdateMsiAskFmt"); } }
		public static string KpUpdateNotNewerFmt { get { return R("KpUpdateNotNewerFmt"); } }
		public static string KpUpdateDownloadingFmt { get { return R("KpUpdateDownloadingFmt"); } }
		public static string KpUpdateVerifying { get { return R("KpUpdateVerifying"); } }
		public static string KpUpdateNoHashFmt { get { return R("KpUpdateNoHashFmt"); } }
		public static string KpUpdateInsecure { get { return R("KpUpdateInsecure"); } }
		public static string KpUpdateHashMismatchFmt { get { return R("KpUpdateHashMismatchFmt"); } }
		public static string KpUpdateBadSignatureFmt { get { return R("KpUpdateBadSignatureFmt"); } }
		public static string KpUpdateVersionMismatchFmt { get { return R("KpUpdateVersionMismatchFmt"); } }
		public static string KpUpdateFailedFmt { get { return R("KpUpdateFailedFmt"); } }
		public static string KpUpdateBusy { get { return R("KpUpdateBusy"); } }
		public static string KpUpToDateFmt { get { return R("KpUpToDateFmt"); } }
		public static string UcTipKpUpdateFmt { get { return R("UcTipKpUpdateFmt"); } }
		public static string UcTipKpDownloadPage { get { return R("UcTipKpDownloadPage"); } }
		public static string UcTipKpUpToDateFmt { get { return R("UcTipKpUpToDateFmt"); } }
		public static string UcTipPluginUpdate { get { return R("UcTipPluginUpdate"); } }
		public static string UcTipPlugins { get { return R("UcTipPlugins"); } }
		public static string UcTipLanguageUpdate { get { return R("UcTipLanguageUpdate"); } }
		public static string UcTipLanguages { get { return R("UcTipLanguages"); } }
		public static string KpUpdateNotAppliedFmt { get { return R("KpUpdateNotAppliedFmt"); } }
		public static string HelperUpdatingKeePassFmt { get { return R("HelperUpdatingKeePassFmt"); } }
		public static string NotifyAppliedLanguages { get { return R("NotifyAppliedLanguages"); } }
		public static string FilterAllLanguages { get { return R("FilterAllLanguages"); } }
		public static string ColLanguage { get { return R("ColLanguage"); } }
		public static string BtnActivate { get { return R("BtnActivate"); } }
		public static string LanguagesStatusFmt { get { return R("LanguagesStatusFmt"); } }
		public static string LoadingLanguages { get { return R("LoadingLanguages"); } }
		public static string LanguageNotInArchiveFmt { get { return R("LanguageNotInArchiveFmt"); } }
		public static string InstallerManaged { get { return R("InstallerManaged"); } }
		public static string InstallerManagedUpdate { get { return R("InstallerManagedUpdate"); } }
		public static string OutsidePluginsFolder { get { return R("OutsidePluginsFolder"); } }
		public static string ConfirmUninstallSelf { get { return R("ConfirmUninstallSelf"); } }
		public static string StageFailedFmt { get { return R("StageFailedFmt"); } }

		// Restart
		public static string RestartFailed { get { return R("RestartFailed"); } }
		public static string HelperFailed { get { return R("HelperFailed"); } }
		public static string HelperClosing { get { return R("HelperClosing"); } }
		public static string HelperApplying { get { return R("HelperApplying"); } }
		public static string HelperApplyingAdmin { get { return R("HelperApplyingAdmin"); } }
		public static string HelperStarting { get { return R("HelperStarting"); } }
		public static string HelperApplied { get { return R("HelperApplied"); } }
		public static string HelperRestarted { get { return R("HelperRestarted"); } }
		public static string ClosePendingQuestion { get { return R("ClosePendingQuestion"); } }
		public static string ResultTitle { get { return R("ResultTitle"); } }
		public static string NotifyApplied { get { return R("NotifyApplied"); } }
		public static string NotifyAppliedNotes { get { return R("NotifyAppliedNotes"); } }
		public static string AskOpenReleaseNotes { get { return R("AskOpenReleaseNotes"); } }
		public static string NotifyAppliedErrors { get { return R("NotifyAppliedErrors"); } }
		public static string NotifyUpdates { get { return R("NotifyUpdates"); } }
		public static string ChangeRolledBackFmt { get { return R("ChangeRolledBackFmt"); } }
		public static string ChangeInstalled { get { return R("ChangeInstalled"); } }
		public static string ChangeUpdated { get { return R("ChangeUpdated"); } }
		public static string ChangeRemoved { get { return R("ChangeRemoved"); } }
		public static string ResultErrorsTitle { get { return R("ResultErrorsTitle"); } }

		// Options
		public static string RememberPwHintFmt { get { return R("RememberPwHintFmt"); } }
		public static string HashSourceIndex { get { return R("HashSourceIndex"); } }
	}
}

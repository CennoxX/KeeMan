namespace KeeMan.Integration
{
	/// <summary>A plugin loaded by KeePass (copied from KeePass' internal PluginInfo).</summary>
	internal sealed class LoadedPlugin
	{
		public string Name;
		public string FileVersion;
		public string FilePath;
		public string DisplayFilePath;
		public string Author;
		public string Description;
		public KeePass.Plugins.Plugin Interface;
	}
}

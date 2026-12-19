namespace KeeMan
{
	internal static class BuildInfo
	{
		/// <summary>
		/// Debug build (dotnet build -c Debug or build.ps1 -DebugBuild): writes
		/// diagnostic logs to %TEMP%\KeeMan. Release builds and the PLGX, which
		/// KeePass compiles without DEBUG, write none.
		/// </summary>
#if DEBUG
		internal static readonly bool Debug = true;
#else
		internal static readonly bool Debug = false;
#endif
	}
}

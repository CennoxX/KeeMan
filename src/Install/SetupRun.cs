namespace KeeMan.Install
{
	/// <summary>The staged, verified KeePass setup, its SHA-256 and the
	/// subject of its (checked) Authenticode signer.</summary>
	internal sealed class SetupRun
	{
		public readonly string File;
		public readonly string Hash;
		public readonly string Signer;
		/// <summary>Run the setup as administrator (KeePass installed for all users).</summary>
		public bool Elevate;

		public SetupRun(string strFile, string strHash, string strSigner)
		{
			this.File = strFile;
			this.Hash = strHash;
			this.Signer = strSigner;
		}
	}
}

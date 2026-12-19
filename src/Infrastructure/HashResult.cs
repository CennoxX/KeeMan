namespace KeeMan.Infrastructure
{
	internal enum HashState
	{
		NotAvailable = 0,
		Verified,
		Mismatch
	}

	internal sealed class HashResult
	{
		public HashState State;
		public string Actual;   // SHA-256 of the downloaded file (hex)
		public string Expected; // published SHA-256 (hex), if any
		public string Source;   // where the expected hash came from
		public bool FromCatalog; // Mismatch: the differing hash is the catalog's
		// NotAvailable: the catalog (this source) has a hash, but only for its
		// older version, so a check was expected and could not be done
		public string UncheckedCatalogSource;
		// NotAvailable: a source that would have been asked could not be
		// reached ("GitHub: <error>"), so a published hash may exist
		public string LookupFailed;
		public string Algorithm = "SHA-256"; // MD5 only for KeePass translations (see Languages)

		public override string ToString()
		{
			switch (this.State)
			{
				case HashState.Verified:
				case HashState.Mismatch:
					return ((this.State == HashState.Verified) ? Str.HashVerified : Str.HashMismatch).Replace(
						"SHA-256", this.Algorithm) + " (" + this.Source + ")";
				default:
					if (this.UncheckedCatalogSource != null)
						return string.Format(Str.HashUncheckedFmt, this.UncheckedCatalogSource);
					if (this.LookupFailed != null)
						return string.Format(Str.HashLookupFailedFmt, this.LookupFailed);
					return Str.HashNotAvailable;
			}
		}
	}
}

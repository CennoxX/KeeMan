using System;

namespace KeeMan.Infrastructure
{
	/// <summary>A download has no valid attestation (see <see cref="Attestation"/>).</summary>
	internal sealed class AttestationException : Exception
	{
		public AttestationException(string strMessage) : base(strMessage) { }
	}
}

using System;
using System.Collections.Generic;

namespace KeeMan.Infrastructure
{
	internal sealed class DownloadResult
	{
		public byte[] Data;
		public Uri FinalUri;
		public string FileName;
		public string ContentType;
		/// <summary>Addresses (incl. redirects) that were fetched without
		/// encryption (http://).</summary>
		public readonly List<Uri> InsecureUris = new List<Uri>();

		public bool IsInsecure { get { return (this.InsecureUris.Count > 0); } }
	}
}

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
		/// <summary>The server's ETag of the content, or null.</summary>
		public string ETag;
		/// <summary>The server answered 304: the content matches the ETag that
		/// was sent; <see cref="Data"/> is null.</summary>
		public bool NotModified;
		/// <summary>Addresses (incl. redirects) that were fetched without
		/// encryption (http://).</summary>
		public readonly List<Uri> InsecureUris = new List<Uri>();

		public bool IsInsecure { get { return (this.InsecureUris.Count > 0); } }
	}
}

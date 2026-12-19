using System;

using KeeMan.Core;
using KeeMan.Infrastructure;
using KeeMan.Install;

namespace KeeMan.UI
{
	/// <summary>One line in the plugin list: a catalog entry and/or an installed plugin.</summary>
	internal sealed class PluginRow
	{
		public CatalogPlugin Cat;
		public InstalledPlugin Inst;

		public string Title
		{
			get { return ((this.Cat != null) ? this.Cat.Title : this.Inst.Name); }
		}

		public string Group
		{
			get { return ((this.Cat != null) ? this.Cat.Group : string.Empty); }
		}

		public string InstalledVersion
		{
			get { return ((this.Inst != null) ? (this.Inst.Version ?? "?") : string.Empty); }
		}

		public string AvailableVersion
		{
			get
			{
				if (this.Inst != null) return (this.Inst.AvailableVersion ?? string.Empty);
				return ((this.Cat != null) ? (this.Cat.LatestVersion ?? string.Empty) : string.Empty);
			}
		}

		/// <summary>A newer version is known (shown in the status column).</summary>
		public bool HasUpdate
		{
			get { return ((this.Inst != null) && this.Inst.HasUpdate); }
		}

		/// <summary>A newer version is known and can be downloaded (see <see cref="InstalledPlugin.CanUpdate"/>).</summary>
		public bool CanUpdate
		{
			get { return ((this.Inst != null) && this.Inst.CanUpdate); }
		}

		public string Author
		{
			get
			{
				if ((this.Inst != null) && !string.IsNullOrEmpty(this.Inst.Author)) return this.Inst.Author;
				return ((this.Cat != null) ? string.Join(", ", this.Cat.Authors.ToArray()) : string.Empty);
			}
		}

		public string ShortDescription
		{
			get
			{
				if ((this.Cat != null) && !string.IsNullOrEmpty(this.Cat.ShortDesc)) return this.Cat.ShortDesc;
				if ((this.Inst != null) && !string.IsNullOrEmpty(this.Inst.Description)) return this.Inst.Description;
				return ((this.Cat != null) ? (this.Cat.Description ?? string.Empty) : string.Empty);
			}
		}

		public bool CanDownload
		{
			get { return ((this.Cat != null) && this.Cat.CanDownload); }
		}

		public PendingChange Pending
		{
			get { return Installer.FindPending(this.Cat, this.Inst); }
		}

		public string Status
		{
			get
			{
				PendingChange pc = this.Pending;
				if (pc != null) return CatalogListForm.PendingStatus(pc);
				if (this.Inst != null)
				{
					if (this.Cat == null) return Str.StNotInCatalog;
					return (this.HasUpdate ? Str.StUpdate : Str.StInstalled);
				}
				return (this.CanDownload ? Str.StNotInstalled : Str.StNoDownload);
			}
		}

		public bool Matches(string[] terms)
		{
			if ((terms == null) || (terms.Length == 0)) return true;
			string hay = (this.Title + " " + (this.Cat != null ? (this.Cat.Id + " " + this.Cat.ShortDesc + " " +
				this.Cat.Description + " " + this.Cat.Group + " " + string.Join(" ", this.Cat.Authors.ToArray()) +
				" " + string.Join(" ", this.Cat.Languages.ToArray())) : string.Empty) + " " +
				(this.Inst != null ? (this.Inst.Name + " " + this.Inst.Description + " " + this.Inst.Author) :
				string.Empty)).ToLowerInvariant();
			return CatalogListForm.MatchesAll(hay, terms);
		}
	}
}

# KeeMan – KeePass Update Manager

KeeMan keeps KeePass up to date: plugins, translations and KeePass itself. Find, install, update and remove them right inside KeePass, then restart without re-entering the master password.

Plugins come from the [KeePass Plugin Index](https://github.com/CennoxX/KeePass-Plugin-Index), which is built from the KeePass website. Translations and KeePass updates come from the KeePass website as well.

![Plugin dialog](docs/screenshot-plugins.png)

## Features

- **Plugins**: KeePass' plugin dialog (*Tools › Plugins…*) is extended. Besides the installed plugins it lists all available ones: search and filter them, see details like authors and website, and install, update or uninstall them, including *Update all*.
- **Translations**: KeePass' language dialog (*View › Change Language…*) is extended. It lists all translations of KeePass: install, update, remove and activate them.
- **KeePass itself**: in *Help › Check for Updates*, a click on KeePass updates it if a newer version exists. An installed KeePass is updated by its setup; for a portable copy the files are replaced, plugins, translations and settings stay.
- **Update check**: at startup (if KeePass checks for updates at startup), a notification shows available updates; a click opens them. *Help › Check for Updates* also lists plugins and translations, a click on them opens the plugin or language dialog.
- **Restart without re-entering the master password**: after changes, KeePass restarts and opens the database again. A notification then lists what changed. The master password is only kept for the restart if *Tools › Options › Security › "Remember master password (in encrypted form) of a database while it is open"* is turned on; otherwise KeePass asks as usual.

## Screenshots

| | Before | After |
| --- | --- | --- |
| **Plugins** | ![Plugin dialog without KeeMan](docs/screenshot-plugins-old.png) | ![Plugin dialog with KeeMan](docs/screenshot-plugins.png) |
| **Translations** | ![Language dialog without KeeMan](docs/screenshot-languages-old.png) | ![Language dialog with KeeMan](docs/screenshot-languages.png) |
| **Update check** | ![Update check without KeeMan](docs/screenshot-updates-old.png) | ![Update check with KeeMan](docs/screenshot-updates.png) |

## Security

- **Plugins have full access to KeePass and its databases.** KeeMan checks that a download is the file the author published, not whether the plugin itself is trustworthy. Only install plugins you trust.
- **Downloads are checked**: plugins against the checksums published on the KeePass website, in GitHub releases or by the plugin itself, translations against the checksum published by SourceForge. If a checksum doesn't match, KeeMan warns and installs only after confirmation.
- **The plugin index** (`plugins.json` with its checksums) is only used if its [GitHub attestation](https://github.com/CennoxX/KeePass-Plugin-Index#authenticity) shows that the index' update workflow built exactly this file. Checked are the Sigstore signature, certificate and transparency log entry.
- **KeePass updates** are only installed if the checksum published on the KeePass website matches and the file is signed by the same publisher as KeePass.
- **The download's origin** (e.g. the GitHub repository) must be named in the plugin's entry on the [KeePass website](https://keepass.info/plugins.html). Otherwise KeeMan warns and installs only after confirmation, so a manipulated plugin index cannot silently redirect to another place.
- **Unencrypted downloads** (`http://`) are only installed after a warning.
- **Changes**: only KeePass' folder is changed, a plugin completely or not at all. Admin rights are only requested if really needed.
- **Restart**: KeePass exits normally, then a helper applies the changes and starts KeePass again. The master password is kept only encrypted for the current Windows user and deleted before KeePass starts.

## Installation

Download `KeeMan.plgx` from the [releases](https://github.com/CennoxX/KeeMan/releases), copy it into KeePass' `Plugins` folder and restart KeePass. Requires KeePass 2.41+, .NET Framework 4.5+ and Windows PowerShell 5.1.

## Building

```powershell
.\build.ps1                       # → dist\KeeMan.dll, dist\KeeMan.plgx
.\build.ps1 -KeePassDir 'D:\KeePass'
.\build.ps1 -DebugBuild              # with diagnostic logs in %TEMP%\KeeMan
```

Needs the .NET SDK and a local KeePass installation. The version is set in `src/Properties/AssemblyInfo.cs` and `version.txt` (both must match). Sources are limited to **C# 5**, because KeePass compiles PLGX files with the .NET Framework compiler.

## Files

| Path | Purpose |
| --- | --- |
| `%APPDATA%\KeePass\KeeMan\` | cached plugin index, KeePass translations with their flags and keepass.info hash list |
| `%TEMP%\KeeMan\` | staged downloads and changes |
| `KeePass.config.xml` › `KeeMan.*` | settings |

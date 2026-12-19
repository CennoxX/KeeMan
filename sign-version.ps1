<#
.SYNOPSIS
  Signs version.txt for KeePass' update check (RSA, SHA-512).

.DESCRIPTION
  KeePass accepts KeeMan's version file only with a valid signature
  (https://keepass.info/help/v2_dev/plg_index.html#upd). The signature covers
  all trimmed non-empty lines between header and footer, each terminated by
  "\n" (UTF-8); it is appended Base64-encoded to the header line.
  Run this after changing the version, then commit version.txt.

.PARAMETER KeyFile
  Private key (RSACryptoServiceProvider XML). Never commit it.
#>
param(
	[string]$KeyFile = (Join-Path $env:USERPROFILE '.keeman\version-signing-key.xml')
)
$ErrorActionPreference = 'Stop'
$file = Join-Path $PSScriptRoot 'version.txt'
if (-not (Test-Path -LiteralPath $KeyFile)) { throw "Private key not found: $KeyFile" }

$lines = [IO.File]::ReadAllText($file) -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ }
$sep = $lines[0][0]
$body = @()
for ($i = 1; $i -lt $lines.Count -and $lines[$i][0] -ne $sep; $i++) { $body += $lines[$i] }
if ($i -ge $lines.Count) { throw 'version.txt has no footer line.' }
$data = [Text.Encoding]::UTF8.GetBytes((($body | ForEach-Object { $_ + "`n" }) -join ''))

$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider
$sha = New-Object Security.Cryptography.SHA512Managed
try {
	$rsa.PersistKeyInCsp = $false
	$rsa.FromXmlString([IO.File]::ReadAllText($KeyFile))
	$sig = [Convert]::ToBase64String($rsa.SignData($data, $sha))
}
finally { $rsa.Dispose(); $sha.Dispose() }

$out = "$sep$sig`n" + (($body | ForEach-Object { $_ + "`n" }) -join '') + "$sep`n"
[IO.File]::WriteAllText($file, $out, (New-Object Text.UTF8Encoding($false)))
"version.txt signed ($($body -join ', '))"

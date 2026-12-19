# Params: OpsFile OpsHash PipeName PluginsDir LanguagesDir KeePassDir TrashDir TrashDirAdmin StagingDir
# Params: OpsHeader OldSuffix KpConfigPattern SetupPattern KnownSigner
# (set before this script by Restarter.BuildApplyScript; the operations file
# and the shared names are defined in OpsFile.cs)
# KeeMan: applies staged plugin changes listed in the operations file.
# Each plugin (a "#" line starts one) is changed completely or not at all:
# existing files are moved to a folder in %TEMP% (this also works for programs
# that are still running, e.g. a browser helper; if that is not possible, they
# are renamed to *$OldSuffix in place), the new files are copied, and on any
# failure everything of that plugin is rolled back.
$ErrorActionPreference = 'Stop'
$script:lastErr = ''
# Results are collected and sent to the helper through a named pipe: this
# step (possibly elevated) never writes into user-writable places
# such as %TEMP%, which any program of the user could redirect.
$script:out = New-Object System.Collections.ArrayList
function Log([string]$s) { [void]$script:out.Add(($s -replace "[`r`n]", ' ')) }
function Send {
	try {
		# Identification only: the pipe's owner cannot act with our rights
		$c = New-Object IO.Pipes.NamedPipeClientStream('.', $PipeName, [IO.Pipes.PipeDirection]::Out,
			[IO.Pipes.PipeOptions]::None, [Security.Principal.TokenImpersonationLevel]::Identification)
		$c.Connect(5000)
		$b = [Text.Encoding]::UTF8.GetBytes((($script:out.ToArray()) -join "`r`n") + "`r`n")
		$c.Write($b, 0, $b.Length)
		$c.Flush()
		$c.Dispose()
	} catch { }
}
trap { Log ("ERROR`t" + $_.Exception.Message); Send; exit }
function Retry([scriptblock]$sb, [int]$n) {
	for ($i = 0; $i -lt $n; $i++) {
		try { & $sb; return $true } catch { $script:lastErr = $_.Exception.Message; Start-Sleep -Milliseconds 300 }
	}
	return $false
}
# Folder for the old files of this run, below $TrashDir. When elevated, only
# administrators and SYSTEM may access it: otherwise any program of the user
# could swap an old file that a rollback puts back into the Plugins folder.
$script:runDir = $null
$script:runN = 0
$script:trashIsAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$script:trashRoot = ''
# Elevated: a folder next to the Plugins folder that only administrators can
# change. It must be ours: no link, owned by Administrators (a folder that
# someone else created beforehand is not used).
# Permissions for a folder only administrators and SYSTEM may access
function AdminAcl {
	$acl = New-Object Security.AccessControl.DirectorySecurity
	$acl.SetAccessRuleProtection($true, $false)
	foreach ($sid in @('S-1-5-32-544', 'S-1-5-18')) {
		$acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier($sid)),
			'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
	}
	return $acl
}
function AdminTrashRoot {
	if (-not $TrashDirAdmin) { return '' }
	$adm = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')
	if (-not (Test-Path -LiteralPath $TrashDirAdmin)) {
		$acl = AdminAcl
		$acl.SetOwner($adm)
		[void][IO.Directory]::CreateDirectory($TrashDirAdmin, $acl)
	}
	$at = [IO.File]::GetAttributes($TrashDirAdmin)
	if (($at -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return '' }
	$own = (Get-Acl -LiteralPath $TrashDirAdmin).GetOwner([Security.Principal.SecurityIdentifier])
	if ($own -ne $adm) { return '' }
	return $TrashDirAdmin
}
function RunDir {
	if ($script:runDir -ne $null) { return $script:runDir }
	$script:runDir = ''
	try {
		if ($script:trashIsAdmin) { $root = AdminTrashRoot }
		else {
			$root = $TrashDir
			if ($root -and -not (Test-Path -LiteralPath $root)) { [void][IO.Directory]::CreateDirectory($root) }
		}
		if (-not $root) { return '' }
		# No junctions/links: the folder must really be where it says
		$a = [IO.File]::GetAttributes($root)
		if (($a -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return '' }
		$script:trashRoot = $root
		$d = Join-Path $root ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
		if (Test-Path -LiteralPath $d) { return '' }
		$admin = $script:trashIsAdmin
		if ($admin) { [void][IO.Directory]::CreateDirectory($d, (AdminAcl)) }
		else { [void][IO.Directory]::CreateDirectory($d) }
		$script:runDir = $d
	} catch { $script:runDir = '' }
	return $script:runDir
}
# Moves a file/folder out of the Plugins folder; returns the new path
function MoveAside([string]$p, [int]$n) {
	if (-not (LinkFree $p)) { $script:lastErr = 'Link in the path'; return $null }
	$rd = RunDir
	if ($rd) {
		$script:runN++
		$sub = Join-Path $rd ([string]$script:runN)
		try {
			[void](New-Item -ItemType Directory -Path $sub -Force -ErrorAction Stop)
			$o = Join-Path $sub (Split-Path -Leaf $p)
			if (Retry { Move-Item -LiteralPath $p -Destination $o -Force -ErrorAction Stop } $n) { return $o }
		} catch { }
	}
	# Fallback (e.g. different drive and file in use): rename in place
	$o = OldName $p
	if (Retry { Move-Item -LiteralPath $p -Destination $o -Force -ErrorAction Stop } $n) { return $o }
	return $null
}
function OldName([string]$p) {
	$i = 0
	do { $c = $p + $OldSuffix + $(if ($i -gt 0) { [string]$i } else { '' }); $i++ } while (Test-Path -LiteralPath $c)
	return $c
}
# Leftovers of earlier runs that were still in use then
function Remove-Leftovers([string]$dir) {
	if (-not $dir -or -not (LinkFree $dir) -or -not (Test-Path -LiteralPath $dir)) { return }
	Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -like ('*' + $OldSuffix + '*') } |
		ForEach-Object { try { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction Stop } catch { } }
}

function Sha256Hex([byte[]]$b) {
	$h = [Security.Cryptography.SHA256]::Create()
	try { return ([BitConverter]::ToString($h.ComputeHash($b))).Replace('-', '') } finally { $h.Dispose() }
}
# Signer of a validly signed file: subject and thumbprint of the root of its
# chain (built with the certificates in the signature; expired ones are fine,
# the signature's timestamp counts), or $null. Same rule as
# KeePassUpdater.IsTrustedSigner.
function SignerId([string]$p) {
	try {
		$s = Get-AuthenticodeSignature -LiteralPath $p -ErrorAction Stop
		if (($s.Status -ne 'Valid') -or ($s.SignerCertificate -eq $null)) { return $null }
		$col = New-Object Security.Cryptography.X509Certificates.X509Certificate2Collection
		$col.Import($p)
		$ch = New-Object Security.Cryptography.X509Certificates.X509Chain
		$ch.ChainPolicy.RevocationMode = [Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
		$ch.ChainPolicy.VerificationFlags = [Security.Cryptography.X509Certificates.X509VerificationFlags]'IgnoreNotTimeValid, IgnoreCtlNotTimeValid'
		[void]$ch.ChainPolicy.ExtraStore.AddRange($col)
		if (-not $ch.Build($s.SignerCertificate)) { return $null }
		$r = $ch.ChainElements[$ch.ChainElements.Count - 1].Certificate
		if ($r.Subject -ne $r.Issuer) { return $null }
		return ($s.SignerCertificate.Subject + "`t" + $r.Thumbprint.ToUpperInvariant())
	} catch { return $null }
}
# The signer a KeePass setup must have: the one of the installed KeePass.exe
# (read here, not taken from the operations file); if that is not validly
# signed, the publisher of KeePass ($KnownSigner: KeePassUpdater.KnownSigner,
# tab, KnownSignerRoot)
function KeePassSignerId {
	$id = $null
	if ($KeePassDir) { $id = SignerId (Join-Path $KeePassDir 'KeePass.exe') }
	if (-not $id) { $id = $KnownSigner }
	return $id
}
# Is $p a plain path below $base? No streams (x.dll:s), no wildcards or
# other invalid characters, no '..' tricks (compared as full path).
function InsideDir([string]$p, [string]$base) {
	try {
		if (-not $p -or -not $base) { return $false }
		if ($p.IndexOfAny([char[]]'*?"<>|') -ge 0) { return $false }
		if ($p.IndexOf(':', 2) -ge 0) { return $false }
		if (($p.ToCharArray() | Where-Object { [char]::IsControl($_) }).Count -gt 0) { return $false }
		$baseDir = [IO.Path]::GetFullPath($base).TrimEnd('\') + '\'
		$fp = [IO.Path]::GetFullPath($p)
		# The folder itself ("Plugins\", "Plugins\.") is not below it
		if ($fp.TrimEnd('\') -ieq $baseDir.TrimEnd('\')) { return $false }
		return $fp.StartsWith($baseDir, [StringComparison]::OrdinalIgnoreCase)
	} catch { return $false }
}
# Folder a target belongs to (Plugins, Languages, else the KeePass folder)
function BaseOf([string]$p) {
	foreach ($b in @($PluginsDir, $LanguagesDir, $KeePassDir)) { if ($b -and (InsideDir $p $b)) { return $b } }
	return ''
}
# Elevated, a link (junction, symbolic link) below the target folder could
# redirect a move, delete or write to any place. Each existing part of the
# path below its folder must be a plain file or folder; checked right before
# each change. Unelevated, a link gains nothing: no check.
function NoLinks([string]$p, [string]$base) {
	try {
		$b = [IO.Path]::GetFullPath($base).TrimEnd('\')
		$cur = [IO.Path]::GetFullPath($p).TrimEnd('\')
		while ($cur -and ($cur -ine $b)) {
			$a = $null
			try { $a = [IO.File]::GetAttributes($cur) } catch [IO.FileNotFoundException] { } catch [IO.DirectoryNotFoundException] { }
			if (($a -ne $null) -and (($a -band [IO.FileAttributes]::ReparsePoint) -ne 0)) { return $false }
			$cur = [IO.Path]::GetDirectoryName($cur)
		}
		return ($cur -ieq $b)
	} catch { return $false }
}
function LinkFree([string]$p) {
	if (-not $script:trashIsAdmin) { return $true }
	$b = BaseOf $p
	if (-not $b) { return $true } # e.g. the protected folder of this run
	return (NoLinks $p $b)
}
# Elevated, only folders that no one else can change are changed: others
# could otherwise swap a part of the path for a link while this step runs.
# Trusted: administrators, SYSTEM, TrustedInstaller (with UAC off also the
# user, whose programs then all run with full rights anyway).
$script:trusted = @('S-1-5-32-544', 'S-1-5-18', 'S-1-3-0', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
try {
	if ((Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name EnableLUA -ErrorAction Stop).EnableLUA -eq 0) {
		$script:trusted += [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
	}
} catch { }
# Rights others have on a folder (-1: owned by someone else, who can change its permissions)
function OthersRights([string]$p) {
	$acl = Get-Acl -LiteralPath $p
	if ($script:trusted -notcontains $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value) { return -1 }
	$m = 0
	foreach ($r in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
		if ($r.AccessControlType -ne 'Allow') { continue }
		if (($r.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -ne 0) { continue }
		if ($script:trusted -contains $r.IdentityReference.Value) { continue }
		$m = $m -bor [int]$r.FileSystemRights
	}
	return $m
}
# The folder (or the part of its path that exists) that others can change, or ''
$script:unsafe = @{}
function UnsafeFolder([string]$dir) {
	$k = $dir.ToLowerInvariant()
	if ($script:unsafe.ContainsKey($k)) { return $script:unsafe[$k] }
	$res = ''
	try {
		$cur = [IO.Path]::GetFullPath($dir).TrimEnd('\')
		while ($cur -and -not [IO.Directory]::Exists($cur)) { $cur = [IO.Path]::GetDirectoryName($cur) }
		# The folder: create files/folders, delete, change permissions or owner
		$mask = 0x2 -bor 0x4 -bor 0x40 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x10000000 -bor 0x40000000
		while ($cur) {
			$par = [IO.Path]::GetDirectoryName($cur)
			if (-not $par) { $mask = $mask -band (-bnot 0x10000) } # a drive cannot be deleted
			if (((OthersRights $cur) -band $mask) -ne 0) { $res = $cur; break }
			# Its parents: only what lets others rename or replace it (creating
			# other folders there, as in C:\, does not)
			$mask = 0x40 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x10000000
			$cur = $par
		}
	} catch { $res = $dir }
	$script:unsafe[$k] = $res
	return $res
}
function FolderError($ops) {
	if (-not $script:trashIsAdmin) { return '' }
	foreach ($f in $ops) {
		if ($f[0] -eq 'RUNSETUP') { continue }
		$b = BaseOf (TargetOf $f)
		if (-not $b) { continue }
		$u = UnsafeFolder $b
		if ($u) { return ('Other users can change ' + $u + '; it is not changed with administrator rights') }
	}
	return ''
}
# Only files below the Plugins folder may be changed, and KeePass
# translations: *.lngx directly in its Languages folder
function IsLanguageFile([string]$p) {
	try {
		if (-not $LanguagesDir -or -not $p.EndsWith('.lngx', [StringComparison]::OrdinalIgnoreCase)) { return $false }
		if (-not (InsideDir $p $LanguagesDir)) { return $false }
		$par = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($p)).TrimEnd('\')
		return ($par -ieq [IO.Path]::GetFullPath($LanguagesDir).TrimEnd('\'))
	} catch { return $false }
}
function Inside([string]$p) { return ((InsideDir $p $PluginsDir) -or (IsLanguageFile $p)) }
# Update of a portable KeePass (KPFILE): files in the KeePass folder, but never
# in Plugins or Languages, and never its configuration
function IsKeePassFile([string]$p) {
	try {
		if (-not $KeePassDir -or -not (InsideDir $p $KeePassDir)) { return $false }
		if ((InsideDir $p $PluginsDir) -or ($LanguagesDir -and (InsideDir $p $LanguagesDir))) { return $false }
		$fp = [IO.Path]::GetFullPath($p).TrimEnd('\')
		foreach ($d in @($PluginsDir, $LanguagesDir)) { if ($d -and ($fp -ieq [IO.Path]::GetFullPath($d).TrimEnd('\'))) { return $false } }
		$leaf = [IO.Path]::GetFileName($p)
		if ($leaf -like $KpConfigPattern) { return $false }
		return $true
	} catch { return $false }
}
# Where an operation writes, and whether it may
function TargetOf($f) { if (($f[0] -eq 'COPY') -or ($f[0] -eq 'KPFILE')) { return $f[2] }; return $f[1] }
function TargetOk($f) {
	switch ($f[0]) {
		'KPFILE'   { return (IsKeePassFile $f[2]) }
		'RUNSETUP' { return $true }
		default    { return (Inside (TargetOf $f)) }
	}
}

# Checks every operation of a plugin before anything is changed; returns the
# reason if one is not allowed (then nothing of that plugin is applied)
function OpsError($ops) {
	foreach ($f in $ops) {
		switch ($f[0]) {
			{ ($_ -eq 'DEL') -or ($_ -eq 'RMDIR') } {
				if ($f.Count -ne 2) { return 'Invalid operation' }
				if (-not (Inside $f[1])) { return ('Outside the Plugins folder: ' + $f[1]) }
			}
			{ ($_ -eq 'COPY') -or ($_ -eq 'KPFILE') } {
				if ($f.Count -ne 4) { return 'Invalid operation' }
				if ($f[3] -notmatch '^[0-9A-Fa-f]{64}$') { return ('File was modified after the download check: ' + $f[1]) }
				if ($f[0] -eq 'KPFILE') { if (-not (IsKeePassFile $f[2])) { return ('Not a KeePass program file: ' + $f[2]) } }
				elseif (-not (Inside $f[2])) { return ('Outside the Plugins folder: ' + $f[2]) }
				if (-not (InsideDir $f[1] $StagingDir)) { return ('Source outside the download folder: ' + $f[1]) }
			}
			'RUNSETUP' {
				# Only the official KeePass setup, alone in its group, with its signer
				if (($f.Count -ne 4) -or ($ops.Count -ne 1)) { return 'Invalid operation' }
				if ($f[2] -notmatch '^[0-9A-Fa-f]{64}$') { return ('File was modified after the download check: ' + $f[1]) }
				if (-not (InsideDir $f[1] $StagingDir)) { return ('Source outside the download folder: ' + $f[1]) }
				if ([IO.Path]::GetFileName($f[1]) -notmatch $SetupPattern) { return ('Not a KeePass setup: ' + $f[1]) }
				if (-not $f[3]) { return ('No signer for ' + $f[1]) }
			}
			default { return ('Invalid operation: ' + $f[0]) }
		}
	}
	return ''
}

# The operations file must be exactly the one KeeMan wrote (hash on the command line)
$opsBytes = [IO.File]::ReadAllBytes($OpsFile)
if ((Sha256Hex $opsBytes) -ne $OpsHash) {
	Log ("ERROR`tThe list of plugin changes was modified after KeeMan wrote it; nothing was applied.")
	Send
	exit
}
$opsText = [Text.Encoding]::UTF8.GetString($opsBytes).TrimStart([char]0xFEFF)
$opsLines = @($opsText -split "`r?`n")
# First line: format and version (OpsFile.Header), else nothing is applied
if ($opsLines[0] -cne $OpsHeader) {
	Log ("ERROR`tThe list of plugin changes has an unknown format; nothing was applied.")
	Send
	exit
}

# Read the operations, grouped by plugin
$groups = New-Object System.Collections.ArrayList
$cur = $null
foreach ($line in ($opsLines | Select-Object -Skip 1)) {
	if (-not $line) { continue }
	if ($line.StartsWith('#')) {
		$cur = @{ Title = $line.Substring(1).Trim(); Ops = New-Object System.Collections.ArrayList }
		[void]$groups.Add($cur)
		continue
	}
	if ($cur -eq $null) {
		$cur = @{ Title = ''; Ops = New-Object System.Collections.ArrayList }
		[void]$groups.Add($cur)
	}
	[void]$cur.Ops.Add($line.Split("`t"))
}
foreach ($g in $groups) {
	$g.Err = (OpsError $g.Ops)
	if (-not $g.Err) { $g.Err = (FolderError $g.Ops) }
}

# Clean up leftovers in all folders touched by this run
$dirs = @{}
foreach ($g in $groups) {
	if ($g.Err) { continue }
	foreach ($f in $g.Ops) {
		if ($f[0] -eq 'RUNSETUP') { continue }
		$t = TargetOf $f
		if ($f[0] -eq 'KPFILE') { if (IsKeePassFile $t) { $dirs[(Split-Path -Parent $t)] = $true }; continue }
		if (-not (Inside $t)) { continue }
		$p = Split-Path -Parent $t
		if ($p -and ((Inside $p) -or ($p.TrimEnd('\') -eq $PluginsDir.TrimEnd('\')) -or
			($LanguagesDir -and ($p.TrimEnd('\') -eq $LanguagesDir.TrimEnd('\'))))) { $dirs[$p] = $true }
		if ($f[0] -eq 'RMDIR') { $dirs[$t] = $true }
	}
}
foreach ($d in $dirs.Keys) { Remove-Leftovers $d }
# Old files of earlier runs that were still in use then. Elevated: only the
# protected folder next to Plugins, never %TEMP%.
$oldRoot = $(if ($script:trashIsAdmin) { AdminTrashRoot } else { $TrashDir })
if ($oldRoot -and (Test-Path -LiteralPath $oldRoot) -and
	(([IO.File]::GetAttributes($oldRoot) -band [IO.FileAttributes]::ReparsePoint) -eq 0)) {
	Get-ChildItem -LiteralPath $oldRoot -Directory -Force -ErrorAction SilentlyContinue |
		Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 } |
		ForEach-Object { try { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction Stop } catch { } }
}

foreach ($g in $groups) {
	if ($g.Err) { Log ("ERROR`t" + $g.Title + "`t" + $g.Err); continue }
	$moved = New-Object System.Collections.ArrayList    # (original path, renamed path)
	$created = New-Object System.Collections.ArrayList  # new files
	$newDirs = New-Object System.Collections.ArrayList  # created folders
	$ok = $true
	$err = ''
	foreach ($f in $g.Ops) {
		$target = TargetOf $f
		if (-not (TargetOk $f)) { $ok = $false; $err = 'Outside the Plugins folder: ' + $target; break }
		if (($f[0] -ne 'RUNSETUP') -and -not (LinkFree $target)) { $ok = $false; $err = 'Link in the path: ' + $target; break }
		if ($f[0] -eq 'DEL') {
			if (Test-Path -LiteralPath $f[1]) {
				$o = MoveAside $f[1] 10
				if ($o) { [void]$moved.Add(@($f[1], $o)) }
				else { $ok = $false; $err = 'Delete ' + $f[1] + ': ' + $script:lastErr }
			}
		}
		elseif ($f[0] -eq 'RMDIR') {
			if (Test-Path -LiteralPath $f[1]) {
				$o = MoveAside $f[1] 3
				if ($o) { [void]$moved.Add(@($f[1], $o)) }
				else {
					# A program in the folder is still running: move its files aside one by one
					foreach ($file in @(Get-ChildItem -LiteralPath $f[1] -Recurse -File -Force)) {
						if ($file.Name -like ('*' + $OldSuffix + '*')) { continue }
						$o = MoveAside $file.FullName 10
						if ($o) { [void]$moved.Add(@($file.FullName, $o)) }
						else { $ok = $false; $err = 'Delete ' + $file.FullName + ': ' + $script:lastErr; break }
					}
				}
			}
		}
		elseif ($f[0] -eq 'RUNSETUP') {
			# Read once, check the hash, write into a fresh folder of this run
			# (elevated: administrators only), check the signature there and
			# run it from there: never from a folder the user can change
			$bytes = $null
			try { $bytes = [IO.File]::ReadAllBytes($f[1]) } catch { $ok = $false; $err = 'Read ' + $f[1] + ': ' + $_.Exception.Message }
			if ($ok -and ((Sha256Hex $bytes) -ne $f[2])) { $ok = $false; $err = 'File was modified after the download check: ' + $f[1] }
			$exe = $null; $sd = $null
			if ($ok) {
				$rd = RunDir
				if (-not $rd) { $ok = $false; $err = 'No safe folder for the setup' }
				else {
					try {
						$sd = Join-Path $rd 'setup'
						[void][IO.Directory]::CreateDirectory($sd)
						$exe = Join-Path $sd ([IO.Path]::GetFileName($f[1]))
						[IO.File]::WriteAllBytes($exe, $bytes)
					} catch { $ok = $false; $err = 'Copy setup: ' + $_.Exception.Message }
				}
			}
			if ($ok -and ((Sha256Hex ([IO.File]::ReadAllBytes($exe))) -ne $f[2])) { $ok = $false; $err = 'File was modified after the download check: ' + $exe }
			if ($ok) {
				# Same subject and root as the installed KeePass.exe (and the
				# subject that KeePass checked when staging)
				$sid = SignerId $exe
				$kid = KeePassSignerId
				if ((-not $sid) -or ($sid -cne $kid) -or (($sid -split "`t")[0] -cne $f[3])) {
					$ok = $false; $err = 'The setup is not signed by the publisher of the installed KeePass (' + (($kid -split "`t")[0]) + ')'
				}
			}
			if ($ok) {
				try {
					# Silent, no restart of Windows, no closing of other programs
					# (KeePass has exited already), no cancel button
					$sp = Start-Process -FilePath $exe -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /SP- /NOCLOSEAPPLICATIONS' -WorkingDirectory $sd -PassThru -ErrorAction Stop
					$sp.WaitForExit()
					$code = $sp.ExitCode
					if ($code -ne 0) {
						$ok = $false
						$why = ''
						# Inno Setup exit codes; the KeePass setup stops before installing
						# while another KeePass runs (AppMutex), e.g. in another session
						if (($code -eq 1) -or ($code -eq 2)) { $why = ' (stopped before installing; is KeePass running elsewhere, e.g. in another user session?)' }
						elseif ($code -eq 5) { $why = ' (cancelled)' }
						elseif ($code -eq 7) { $why = ' (preparing the installation failed, e.g. files in use)' }
						elseif ($code -eq 8) { $why = ' (a restart of Windows is needed to finish)' }
						$err = 'The KeePass setup ended with code ' + $code + $why
					}
				} catch { $ok = $false; $err = 'Run setup: ' + $_.Exception.Message }
			}
		}
		elseif (($f[0] -eq 'COPY') -or ($f[0] -eq 'KPFILE')) {
			$d = Split-Path -Parent $f[2]
			if (-not (Test-Path -LiteralPath $d)) {
				[void](New-Item -ItemType Directory -Path $d -Force)
				[void]$newDirs.Add($d)
			}
			if (Test-Path -LiteralPath $f[2]) {
				$o = MoveAside $f[2] 10
				if ($o) { [void]$moved.Add(@($f[2], $o)) }
				else { $ok = $false; $err = 'Replace ' + $f[2] + ': ' + $script:lastErr }
			}
			if ($ok) {
				# Read once, check the hash recorded at download time, write exactly these bytes
				$bytes = $null
				try { $bytes = [IO.File]::ReadAllBytes($f[1]) } catch { $ok = $false; $err = 'Read ' + $f[1] + ': ' + $_.Exception.Message }
				if ($ok -and (($f.Count -lt 4) -or ((Sha256Hex $bytes) -ne $f[3]))) {
					$ok = $false; $err = 'File was modified after the download check: ' + $f[1]
				}
				if ($ok -and -not (LinkFree $f[2])) { $ok = $false; $err = 'Link in the path: ' + $f[2] }
				if ($ok) {
					if (Retry { [IO.File]::WriteAllBytes($f[2], $bytes) } 10) { [void]$created.Add($f[2]) }
					else { $ok = $false; $err = 'Copy to ' + $f[2] + ': ' + $script:lastErr }
				}
			}
		}
		if (-not $ok) { break }
	}

	if ($ok) {
		Log ("INFO`t" + $g.Title)
		# Remove what was moved aside; files still in use stay until a later run
		foreach ($m in $moved) { if (LinkFree $m[1]) { try { Remove-Item -LiteralPath $m[1] -Recurse -Force -ErrorAction Stop } catch { } } }
	}
	else {
		# Roll back: remove the new files, put the old ones back
		foreach ($c in $created) { if (LinkFree $c) { try { Remove-Item -LiteralPath $c -Force -ErrorAction Stop } catch { } } }
		for ($i = $moved.Count - 1; $i -ge 0; $i--) {
			$m = $moved[$i]
			if ((LinkFree $m[0]) -and (LinkFree $m[1])) { try { Move-Item -LiteralPath $m[1] -Destination $m[0] -Force -ErrorAction Stop } catch { } }
		}
		for ($i = $newDirs.Count - 1; $i -ge 0; $i--) { if (LinkFree $newDirs[$i]) { try { Remove-Item -LiteralPath $newDirs[$i] -Force -ErrorAction Stop } catch { } } }
		Log ("ERROR`t" + $g.Title + "`t" + $err)
	}
}
if ($script:runDir) { try { Remove-Item -LiteralPath $script:runDir -Recurse -Force -ErrorAction Stop } catch { } }
if ($script:trashRoot -and $script:trashIsAdmin) {
	# Remove the protected folder when empty (files still in use stay until a later run)
	try { if (-not (Get-ChildItem -LiteralPath $script:trashRoot -Force)) { Remove-Item -LiteralPath $script:trashRoot -Force } } catch { }
}
Send

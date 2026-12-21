# Params: KpPid KpExe OpsFile ResultFile ElevatePrompt Relaunch PwFile PwEntropy KpArgs logFile
# Params: ApplyFile ApplyHash ShowUi UiEvent AbortEvent
# Params: TxtClosing TxtApplying TxtApplyingAdmin TxtStarting TxtApplied TxtRestarted
# (set before this script by Restarter.BuildWaiterScript; $UiTheme is an optional test override)
# KeeMan helper: waits for KeePass to exit, applies plugin changes, restarts KeePass.
$ErrorActionPreference = 'Continue'
function WLog([string]$s) { if ($logFile -eq 'none') { return }; try { Add-Content -LiteralPath $logFile -Encoding UTF8 -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff') + ' ' + $s) } catch { } }
WLog "start pid=$PID keepass=$KpPid relaunch=$Relaunch ops=$OpsFile"

# Small status window (bottom right, like a notification). Waits pump its
# messages, so it stays responsive.
$ui = $null
function UiPump { if ($ui -ne $null) { try { [Windows.Forms.Application]::DoEvents() } catch { } } }
# Each status stays at least 1.2 s, so it can be read
$uiSince = [Diagnostics.Stopwatch]::StartNew()
function UiHold([int]$ms) { if ($ui -ne $null) { while ($uiSince.ElapsedMilliseconds -lt $ms) { Start-Sleep -Milliseconds 50; UiPump } } }
function UiText([string]$t) {
	if ($ui -eq $null) { return }
	UiHold 1200
	try { $script:uiText.Text = $t; $uiSince.Restart(); UiPump } catch { }
}
function UiClose { if ($ui -ne $null) { try { $ui.Close(); $ui.Dispose() } catch { } }; $script:ui = $null }
function UiWaitExit($pr, [int]$ms) {
	$sw = [Diagnostics.Stopwatch]::StartNew()
	while (-not $pr.WaitForExit(100)) { UiPump; if ($sw.ElapsedMilliseconds -ge $ms) { return $false } }
	return $true
}
# Set by KeePass if its closing was cancelled: then nothing is done. Opened
# before the window is reported, while KeePass surely holds the event.
$abortEv = $null
if ($AbortEvent -ne 'none') { try { $abortEv = [Threading.EventWaitHandle]::OpenExisting($AbortEvent) } catch { } }
if ($ShowUi -eq 1) {
	try {
		Add-Type -AssemblyName System.Windows.Forms, System.Drawing
		[Windows.Forms.Application]::EnableVisualStyles()
		# Colours follow the Windows app theme (light/dark)
		$light = $true
		try { $light = ((Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -Name AppsUseLightTheme -ErrorAction Stop).AppsUseLightTheme -ne 0) } catch { }
		if ($UiTheme) { $light = ($UiTheme -eq 'light') } # test override
		if ($light) {
			$cBack = [Drawing.Color]::FromArgb(249, 249, 249); $cTitle = [Drawing.Color]::FromArgb(26, 26, 26)
			$cText = [Drawing.Color]::FromArgb(68, 68, 68); $cBorder = [Drawing.Color]::FromArgb(200, 200, 200)
		} else {
			$cBack = [Drawing.Color]::FromArgb(43, 43, 43); $cTitle = [Drawing.Color]::FromArgb(255, 255, 255)
			$cText = [Drawing.Color]::FromArgb(214, 214, 214); $cBorder = [Drawing.Color]::FromArgb(70, 70, 70)
		}
		$script:uiBorder = New-Object Drawing.Pen($cBorder)
		# Sizes in 96-dpi units, scaled to the screen's DPI like the fonts
		# (which scale by themselves), so the texts fit at any scaling
		$dpi = 1.0
		try { $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dpi = $g.DpiX / 96.0; $g.Dispose() } catch { }
		function S([int]$v) { return [int][Math]::Round($v * $dpi) }
		$f = New-Object Windows.Forms.Form
		$f.FormBorderStyle = 'None'; $f.ShowInTaskbar = $false; $f.TopMost = $true
		$f.StartPosition = 'Manual'; $f.ClientSize = New-Object Drawing.Size((S 400), (S 92))
		$f.BackColor = $cBack; $f.Text = 'KeeMan'
		$f.add_Paint({ param($o, $e) $e.Graphics.DrawRectangle($uiBorder, 0, 0, $o.ClientSize.Width - 1, $o.ClientSize.Height - 1) })
		$pb = New-Object Windows.Forms.PictureBox
		$pb.SetBounds((S 16), (S 16), (S 32), (S 32)); $pb.SizeMode = 'StretchImage'; $pb.BackColor = $cBack
		try { $kpIcon = [Drawing.Icon]::ExtractAssociatedIcon($KpExe); $f.Icon = $kpIcon; $pb.Image = $kpIcon.ToBitmap() } catch { }
		$lt = New-Object Windows.Forms.Label
		$lt.SetBounds((S 62), (S 12), (S 324), (S 22)); $lt.Text = 'KeeMan'
		$lt.Font = New-Object Drawing.Font('Segoe UI', 10, [Drawing.FontStyle]::Bold)
		$lt.ForeColor = $cTitle; $lt.BackColor = $cBack
		# Two lines, wrapped: long (German) texts stay readable
		$script:uiText = New-Object Windows.Forms.Label
		$uiText.SetBounds((S 62), (S 36), (S 324), (S 44)); $uiText.Font = New-Object Drawing.Font('Segoe UI', 9.75)
		$uiText.ForeColor = $cText; $uiText.BackColor = $cBack
		$f.Controls.AddRange(@($pb, $lt, $uiText))
		$wa = [Windows.Forms.Screen]::FromPoint([Windows.Forms.Cursor]::Position).WorkingArea
		$f.Location = New-Object Drawing.Point(($wa.Right - $f.Width - (S 16)), ($wa.Bottom - $f.Height - (S 16)))
		$uiText.Text = $TxtClosing
		$f.Show()
		$f.Refresh()
		$ui = $f
		$uiSince.Restart()
		UiPump
		# KeePass shows the same window until this one is visible
		if ($UiEvent -ne 'none') { try { $ev = [Threading.EventWaitHandle]::OpenExisting($UiEvent); [void]$ev.Set(); $ev.Close() } catch { } }
	} catch { WLog ("status window failed: " + $_.Exception.Message); $ui = $null }
}

# The password stays DPAPI-encrypted in $PwFile until right before KeePass is
# started again; it is never kept as a (non-erasable) string.
function RemovePwFile { if ($PwFile -and ($PwFile -ne 'none')) { Remove-Item -LiteralPath $PwFile -Force -ErrorAction SilentlyContinue } }
# Decrypts and deletes $PwFile; returns the bytes for -pw-stdin (ANSI code
# page plus line break, as KeePass reads them) or $null.
function ReadPwBytes {
	if (-not $PwFile -or ($PwFile -eq 'none') -or -not (Test-Path -LiteralPath $PwFile)) { return $null }
	if ($null -eq $PwEntropy) { WLog 'password entropy missing'; RemovePwFile; return $null }
	$raw = $null; $ansi = $null
	try {
		Add-Type -AssemblyName System.Security
		$enc = [IO.File]::ReadAllBytes($PwFile)
		$raw = [Security.Cryptography.ProtectedData]::Unprotect($enc, $PwEntropy, 'CurrentUser')
		$ansi = [Text.Encoding]::Convert([Text.Encoding]::UTF8, [Text.Encoding]::Default, $raw)
		$b = New-Object byte[] ($ansi.Length + 2)
		[Array]::Copy($ansi, $b, $ansi.Length)
		$b[$ansi.Length] = 13; $b[$ansi.Length + 1] = 10
		WLog 'password loaded'
		return ,$b
	} catch { WLog ("password could not be read: " + $_.Exception.Message); return $null }
	finally {
		if ($raw -ne $null) { [Array]::Clear($raw, 0, $raw.Length) }
		if ($ansi -ne $null) { [Array]::Clear($ansi, 0, $ansi.Length) }
		RemovePwFile
	}
}
# Whatever goes wrong: the password file does not stay behind
trap { WLog ("error: " + $_.Exception.Message); RemovePwFile; continue }

try {
	$p = Get-Process -Id $KpPid -ErrorAction Stop
	WLog 'waiting for KeePass to exit'
	$swKp = [Diagnostics.Stopwatch]::StartNew()
	while (-not $p.WaitForExit(100)) {
		UiPump
		if (($abortEv -ne $null) -and $abortEv.WaitOne(0)) { WLog 'restart cancelled'; RemovePwFile; UiClose; exit }
		if ($swKp.ElapsedMilliseconds -ge 900000) { break }
	}
} catch { }
WLog 'KeePass has exited'
for ($i = 0; $i -lt 2; $i++) { Start-Sleep -Milliseconds 100; UiPump }

if ($OpsFile -and ($OpsFile -ne 'none') -and (Test-Path -LiteralPath $OpsFile)) {
	# Command line of the apply step: read once, check its SHA-256 (from this
	# helper's own command line), then use exactly the checked bytes
	$a = $null
	try {
		$ab = [IO.File]::ReadAllBytes($ApplyFile)
		$sha = [Security.Cryptography.SHA256]::Create()
		$ah = ([BitConverter]::ToString($sha.ComputeHash($ab))).Replace('-', '')
		if ($ah -eq $ApplyHash) { $a = [Text.Encoding]::UTF8.GetString($ab) }
	} catch { }
	Remove-Item -LiteralPath $ApplyFile -Force -ErrorAction SilentlyContinue
	$sysDir = [Environment]::SystemDirectory
	$psExe = Join-Path $sysDir 'WindowsPowerShell\v1.0\powershell.exe'
	# One line per apply step: elevated (1/0), result pipe, operations file,
	# script file, powershell.exe arguments. Changes in folders the user can
	# write to are never applied elevated (links there could redirect an
	# elevated step); only the others are.
	if ($a -eq $null) {
		Add-Content -LiteralPath $ResultFile -Encoding UTF8 -Value "ERROR`tThe apply step was modified after KeeMan wrote it; nothing was applied."
		$a = ''
	}
	foreach ($l in ($a -split "`n")) {
		$st = $l.Split("`t")
		if ($st.Count -ne 5) { continue }
		# The apply step reports through this pipe; it never writes into %TEMP%
		$pipe = $null; $pipeAr = $null
		try {
			$pipe = New-Object IO.Pipes.NamedPipeServerStream($st[1], [IO.Pipes.PipeDirection]::In, 1,
				[IO.Pipes.PipeTransmissionMode]::Byte, [IO.Pipes.PipeOptions]::Asynchronous, 1048576, 0)
			$pipeAr = $pipe.BeginWaitForConnection($null, $null)
		} catch { WLog ("result pipe failed: " + $_.Exception.Message); $pipe = $null }
		try {
			$spa = @{ FilePath = $psExe; ArgumentList = $st[4]; PassThru = $true; WindowStyle = 'Hidden'; WorkingDirectory = $sysDir; ErrorAction = 'Stop' }
			if ($st[0] -eq '1') { $spa.Verb = 'RunAs' }
			if (($st[0] -eq '1') -and ($ElevatePrompt -eq 1)) { UiText $TxtApplyingAdmin } else { UiText $TxtApplying }
			$ap = Start-Process @spa
			# Up to 30 min: a KeePass setup (with native image generation) takes long
			[void](UiWaitExit $ap 1800000)
			WLog 'changes applied'
			$res = $null
			if (($pipe -ne $null) -and $pipeAr.AsyncWaitHandle.WaitOne(2000)) {
				try {
					$pipe.EndWaitForConnection($pipeAr)
					$sr = New-Object IO.StreamReader($pipe, [Text.Encoding]::UTF8)
					$res = $sr.ReadToEnd()
				} catch { }
			}
			if ($res) { Add-Content -LiteralPath $ResultFile -Encoding UTF8 -Value $res.TrimEnd() }
			else { Add-Content -LiteralPath $ResultFile -Encoding UTF8 -Value "ERROR`tThe apply step did not report a result; plugin changes may not have been applied." }
		} catch {
			Add-Content -LiteralPath $ResultFile -Encoding UTF8 -Value ("ERROR`tAdministrator rights were not granted, plugin changes were not applied (" + $_.Exception.Message + ")")
		}
		if ($pipe -ne $null) { try { $pipe.Dispose() } catch { } }
		Remove-Item -LiteralPath $st[2], $st[3] -Force -ErrorAction SilentlyContinue
	}
}

if ($Relaunch -eq 1) {
	UiText $TxtStarting
	$psi = New-Object Diagnostics.ProcessStartInfo
	$psi.FileName = $KpExe
	$psi.Arguments = $KpArgs
	$psi.WorkingDirectory = Split-Path -Parent $KpExe
	$psi.UseShellExecute = $false
	# Decrypted only now, right before KeePass starts
	$pwBytes = ReadPwBytes
	if ($pwBytes -ne $null) { $psi.RedirectStandardInput = $true }
	try {
		$proc = [Diagnostics.Process]::Start($psi)
		WLog ("KeePass started, pid " + $proc.Id)
	} catch { WLog ("KeePass could not be started: " + $_.Exception.Message); $proc = $null }
	if ($pwBytes -ne $null) {
		try {
			if ($proc -ne $null) {
				# KeePass reads -pw-stdin with Console.ReadLine(); as a GUI process
				# without console this uses the ANSI code page. Raw bytes, no BOM.
				$proc.StandardInput.BaseStream.Write($pwBytes, 0, $pwBytes.Length)
				$proc.StandardInput.BaseStream.Flush()
				$proc.StandardInput.BaseStream.Close()
			}
		} catch { WLog ("password could not be passed: " + $_.Exception.Message) }
		finally { [Array]::Clear($pwBytes, 0, $pwBytes.Length); $pwBytes = $null }
	}
	# Keep the status window until KeePass shows its window
	if (($ui -ne $null) -and ($proc -ne $null)) {
		$sw = [Diagnostics.Stopwatch]::StartNew()
		while ($sw.ElapsedMilliseconds -lt 30000) {
			UiPump
			Start-Sleep -Milliseconds 100
			try { $proc.Refresh(); if ($proc.HasExited -or ($proc.MainWindowHandle -ne [IntPtr]::Zero)) { break } } catch { break }
		}
		UiText $TxtRestarted
		UiHold 2500
	}
} elseif ($ui -ne $null) {
	UiText $TxtApplied
	UiHold 3000
}
UiClose
RemovePwFile

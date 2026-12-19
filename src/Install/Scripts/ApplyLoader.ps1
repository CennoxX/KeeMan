# Params: p h
# Loader of the apply step (ApplyLaunchArgs): $p is the script file, $h its SHA-256.
# It does not delete the file: possibly elevated, a delete in %TEMP% could be
# redirected by a link to any file. The (unelevated) helper deletes it.
$b = $null
try { $b = [IO.File]::ReadAllBytes($p) } catch { exit 3 }
$sha = [Security.Cryptography.SHA256]::Create()
$x = -join ($sha.ComputeHash($b) | ForEach-Object { $_.ToString('X2') })
if ($x -ne $h) { exit 3 }
$b = [Text.Encoding]::UTF8.GetString($b)
. ([ScriptBlock]::Create($b))

# Install from the project or published DeskShell folder. Keep the pairing key out of source control.
param([switch]$NoRestart)
$ErrorActionPreference = 'Stop'
$spice = Join-Path $env:LOCALAPPDATA 'spicetify\spicetify.exe'
if (!(Test-Path -LiteralPath $spice)) { $spice = (Get-Command spicetify.exe).Source }
$config = & $spice -c
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $config)) { throw 'Spicetify is not configured.' }
$dest = Join-Path (Split-Path -Parent $config) 'Extensions'
$profileDir = Join-Path $env:APPDATA 'DeskShell'
New-Item -ItemType Directory -Path $profileDir,$dest -Force | Out-Null
$path = Join-Path $profileDir 'spicetify.key'
if (!(Test-Path -LiteralPath $path)) {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    [IO.File]::WriteAllText($path, [Convert]::ToBase64String($bytes))
}
$key = [IO.File]::ReadAllText($path)
if ($key -cnotmatch '^[A-Za-z0-9+/]{43}=$') { throw 'Invalid DeskShell pairing key.' }
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'deskshell.js'))
[IO.File]::WriteAllText((Join-Path $dest 'deskshell.js'), $source.Replace('__DESKSHELL_PAIRING_KEY__', $key))
& $spice config extensions deskshell.js
if ($LASTEXITCODE -ne 0) { throw 'Could not enable the extension.' }
if ($NoRestart) { & $spice apply --no-restart } else { & $spice apply }
if ($LASTEXITCODE -ne 0) { throw 'Could not apply the extension.' }

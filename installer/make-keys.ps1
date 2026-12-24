<#
PKG-05: makes the vendor's three key pairs, once. Run it yourself, in a terminal window:

  powershell -ExecutionPolicy Bypass -File installer\make-keys.ps1 -PrivateFolder <a folder outside the source code>

  update       signs updates. Asks you for a password; without the file AND the password nobody can make an update.
  licence      signs licences. The licence server opens it by itself, so it has no password: only you and the server may have the file.
  cloudBackup  lets you help a shop that lost its recovery code. Keep it offline (tools\BackupEscrowRecovery).

The private keys go to -PrivateFolder and are never shown. The public keys are added to installer\vendor-keys.json, which is built into Matjar
and belongs in the source code. A key that is there already is left alone, so running this again only makes what is missing.
#>
param(
    [Parameter(Mandatory)][string]$PrivateFolder,
    [ValidatePattern('^[A-Za-z0-9._-]{1,40}$')][string]$Name = (Get-Date -Format 'yyyy'),
    [string]$VendorKeys
)
$ErrorActionPreference = 'Stop'
# Set here and not in param(): there, Windows PowerShell can still have the folder of the user's profile script in $PSScriptRoot.
if (-not $VendorKeys) { $VendorKeys = Join-Path $PSScriptRoot 'vendor-keys.json' }
$VendorKeys = (Resolve-Path $VendorKeys).Path
$tools = Join-Path (Split-Path $PSScriptRoot -Parent) 'tools'
foreach ($tool in 'VendorKeys', 'BackupEscrowRecovery') {
    dotnet build (Join-Path $tools $tool) -c Release -nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$tool could not be built." }
}
$keys = Join-Path $tools 'VendorKeys\bin\Release\net10.0\VendorKeys.exe'
$escrow = Join-Path $tools 'BackupEscrowRecovery\bin\Release\net10.0\BackupEscrowRecovery.exe'
# Only you may read what is in the folder (the tools make the update and licence keys that way themselves).
function Protect($path, $rights) {
    icacls $path /inheritance:r /grant:r "*$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value):$rights" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$path could not be protected from other Windows users." }
}
function Has($id) { [IO.File]::ReadAllText($VendorKeys).Contains("`"$id`"") }

$PrivateFolder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PrivateFolder)
foreach ($purpose in 'update', 'licence') {
    if (Has "$purpose-$Name") { Write-Host "$purpose-$Name is there already."; continue }
    & $keys new $purpose "$purpose-$Name" $PrivateFolder $VendorKeys
    if ($LASTEXITCODE -ne 0) { throw 'Stopped. Run this again after putting it right.' }
}
if (Has "backup-$Name") { Write-Host "backup-$Name is there already." }
else {
    $said = & $escrow new-key "backup-$Name" $PrivateFolder
    if ($LASTEXITCODE -ne 0) { throw 'The cloud backup key was not made.' }
    Protect (Join-Path $PrivateFolder "backup-$Name.escrow-key.pem") 'F'
    $public = ($said | Select-String 'PublicKey = (\S+)').Matches[0].Groups[1].Value
    & $keys add cloudBackup "backup-$Name" $public $VendorKeys
    if ($LASTEXITCODE -ne 0) { throw 'The public key of the cloud backup key could not be added.' }
}
& $keys check $VendorKeys
if ($LASTEXITCODE -ne 0) { throw 'The keys file is not complete.' }
Write-Host "`nDone. Now copy $PrivateFolder to two safe places that are not on this computer (for example two USB sticks)."
Write-Host 'If the private keys are lost, no new licence or update can be made for the shops that have this Matjar.'

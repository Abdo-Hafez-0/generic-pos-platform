<#
PKG-03b: builds the setup program of Matjar (one .exe: install, upgrade, remove; English and Arabic).

  powershell -File installer\build.ps1 -Version 1.0.0

Needs the .NET SDK and Inno Setup 7 (https://jrsoftware.org; -InnoSetup says where it is). Everything is made in -Output, nothing in the
repository. A shop needs nothing else: the application is packed with its own .NET.
-Test <name> builds a copy for checking on a developer's computer: its own name, its own data folder C:\ProgramData\<name>, installed for one
Windows user without the administrator password. It can never touch an installed Matjar or its shop.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Output,
    [string]$InnoSetup = 'C:\Program Files\Inno Setup 7',
    [string]$VendorKeys,
    [ValidatePattern('^[A-Za-z0-9]*$')][string]$Test = ''
)
$ErrorActionPreference = 'Stop'
# Set here and not in param(): there, Windows PowerShell can still have the folder of the user's profile script in $PSScriptRoot.
if (-not $VendorKeys) { $VendorKeys = Join-Path $PSScriptRoot 'vendor-keys.json' }
if (-not $Output) { $Output = Join-Path $PSScriptRoot '..\artifacts\installer' }
$repo = Split-Path $PSScriptRoot -Parent
$iscc = Join-Path $InnoSetup 'ISCC.exe'
if (-not (Test-Path $iscc)) { throw "Inno Setup was not found in '$InnoSetup' (-InnoSetup <folder>)." }
$VendorKeys = (Resolve-Path $VendorKeys).Path

# The vendor's public keys, built into the application and the launcher (PKG-05). Without them no licence and no update is accepted.
dotnet run --project "$repo\tools\VendorKeys" -c Release -- check $VendorKeys | Out-Host
if ($LASTEXITCODE -ne 0) {
    if (-not $Test) { throw "The vendor's keys are not complete ($VendorKeys). Make them first: installer\make-keys.ps1" }
    Write-Warning 'This test copy has no complete vendor keys: it refuses licences and updates.'
}

$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$files = Join-Path $Output "files-$Version"
if (Test-Path $files) { throw "$files is already there. Remove it first: old files must not get into a new setup program." }
New-Item -ItemType Directory -Force $files | Out-Null

# The launcher shares no project with the application, so both can be packed at the same time.
function Publish($project, $folder, $more) {
    $arguments = @('publish', "`"$repo\src\Client\$project`"", '-c', 'Release', '-r', 'win-x64', '--self-contained', "-p:Version=$Version", "`"-p:VendorKeysFile=$VendorKeys`"",
        '-p:SatelliteResourceLanguages=ar', '-o', "`"$files\$folder`"", '-nologo', '-v', 'q') + $more
    $process = Start-Process dotnet -ArgumentList $arguments -NoNewWindow -PassThru -RedirectStandardOutput "$Output\$project.log"
    [void]$process.Handle   # keeps the exit code readable
    $process
}
$packing = @((Publish 'Client.Desktop' 'app' @()), (Publish 'Client.Launcher' 'launcher' @('-p:PublishSingleFile=true', '-p:DebugType=none')))
$packing | ForEach-Object { $_.WaitForExit() }
if ($packing | Where-Object { $_.ExitCode -ne 0 }) { Get-Content "$Output\Client.*.log"; throw 'The application could not be packed.' }

# The version the updater compares updates with, and (for a test copy) its own data folder.
$settingsFile = "$files\app\appsettings.json"
$settings = [IO.File]::ReadAllText($settingsFile)
function Set-Setting($text, $name, $value) {
    $pattern = "(`"$name`"\s*:\s*`")[^`"]*(`")"
    if ([regex]::Matches($text, $pattern).Count -ne 1) { throw "appsettings.json does not have one '$name'." }
    [regex]::Replace($text, $pattern, "`${1}$value`${2}")
}
$settings = Set-Setting $settings 'BaselineHostVersion' $Version
if ($Test) { $settings = Set-Setting $settings 'ApplicationSubDirectory' $Test }
[IO.File]::WriteAllText($settingsFile, $settings)

# The module versions this application contains, for the launcher.
# (with a data folder of its own, so that this computer's shop is not touched)
$env:GENERICPOS_Database__DatabaseFolder = 'Custom'; $env:GENERICPOS_Database__CustomFolderPath = Join-Path $files 'no-shop'
try { $process = Start-Process "$files\app\Client.Desktop.exe" -ArgumentList '--write-module-versions' -PassThru -Wait }
finally { Remove-Item Env:\GENERICPOS_Database__DatabaseFolder, Env:\GENERICPOS_Database__CustomFolderPath }
if ($process.ExitCode -ne 0 -or -not (Test-Path "$files\app\module-versions.json")) { throw 'The module versions could not be written.' }

$options = @('--quiet', "--define=Version=$Version", "--define=Files=$files", "--output-dir=$Output")
if ($Test) { $options += "--define=Test=$Test" }
& $iscc @options (Join-Path $PSScriptRoot 'Matjar.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup could not build the setup program.' }
Get-ChildItem $Output -Filter '*-setup-*.exe' | Where-Object { $_.Name -like "*-$Version.exe" } | ForEach-Object { '{0}  {1:N0} MB' -f $_.FullName, ($_.Length / 1MB) }

# Sign a release for the in-editor updater (Help > Check for updates) and, with -Upload, put it on the update server.
#
#   tools\pack-beta.ps1 -Version v0.36.0-beta              # makes dist\RefractorForge-v0.36.0-beta-win-x64.zip
#   tools\publish-update.ps1 -Version v0.36.0-beta         # writes + checks dist\update-v0.36.0-beta\ (nothing leaves the PC)
#   tools\publish-update.ps1 -Version v0.36.0-beta -Upload # ...and uploads it: every installed editor will be offered it
#
# The signature is made with the release key at %USERPROFILE%\.refractorforge\update-signing-key.pem, which never
# leaves this PC. The editor refuses a key that is not the one its public key matches, so a release signed with the
# wrong key is never written. Upload order: the zip first, then the manifest and its signature under temporary names
# that are renamed into place together - the server never names a zip it does not have, and an editor asking at that
# moment does not meet a new manifest with an old signature.
#
# -Upload needs to know where: RF_UPDATE_SERVER (login@host) and RF_UPDATE_SSHKEY (key file) in the environment, or
# -Server and -SshKey.

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Zip = "",
    [string]$Notes = "",
    [string]$Key = (Join-Path $env:USERPROFILE ".refractorforge\update-signing-key.pem"),
    [switch]$Upload,
    [string]$Server = $env:RF_UPDATE_SERVER,          # login@host of the update server
    [string]$RemoteDir = "/data/refractorforge/updates",
    [string]$SshKey = $env:RF_UPDATE_SSHKEY           # private key file for it
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Zip) { $Zip = Join-Path $repo "dist\RefractorForge-$Version-win-x64.zip" }
if (-not (Test-Path $Zip)) { throw "No release zip at $Zip - run tools\pack-beta.ps1 -Version $Version first." }
if (-not (Test-Path $Key)) { throw "No release key at $Key." }
$exe = Join-Path $repo "src\RefractorForge.Viewer\bin\Release\net10.0-windows\RefractorForge.exe"
if (-not (Test-Path $exe)) { throw "Build the editor first (dotnet build -c Release)." }

$out = Join-Path $repo "dist\update-$Version"
New-Item -ItemType Directory -Force -Path $out | Out-Null
# The editor is a GUI exe: Start-Process -Wait is what makes PowerShell wait for it and read its exit code.
$q = { param($s) '"' + $s + '"' }
$argList = "--update-sign $(& $q $Zip) $Version $(& $q $Key) $(& $q $out) $(& $q $Notes)"
$p = Start-Process -FilePath $exe -ArgumentList $argList -Wait -NoNewWindow -PassThru
if ($p.ExitCode -ne 0) { throw "Signing failed (exit $($p.ExitCode)) - nothing to publish." }
Copy-Item $Zip $out -Force
Write-Host "Ready in $out :"
Get-ChildItem $out | ForEach-Object { Write-Host ("  {0,-48} {1,14:N0} bytes" -f $_.Name, $_.Length) }

if (-not $Upload) { Write-Host "Not uploaded (add -Upload to publish it to $Server)."; return }

if (-not $Server -or -not $SshKey) { throw "-Upload needs RF_UPDATE_SERVER and RF_UPDATE_SSHKEY (or -Server and -SshKey)." }
$ssh = @("-i", $SshKey, "-o", "IdentitiesOnly=yes")
& ssh @ssh $Server "mkdir -p $RemoteDir"
if ($LASTEXITCODE -ne 0) { throw "ssh failed" }
& scp @ssh (Join-Path $out (Split-Path $Zip -Leaf)) "${Server}:$RemoteDir/"
if ($LASTEXITCODE -ne 0) { throw "zip upload failed - the manifest was NOT updated" }
& scp @ssh (Join-Path $out "latest.json") "${Server}:$RemoteDir/latest.json.new"
if ($LASTEXITCODE -ne 0) { throw "manifest upload failed - the live manifest was NOT changed" }
& scp @ssh (Join-Path $out "latest.json.sig") "${Server}:$RemoteDir/latest.json.sig.new"
if ($LASTEXITCODE -ne 0) { throw "signature upload failed - the live manifest was NOT changed" }
& ssh @ssh $Server "cd $RemoteDir && chmod 644 *.zip latest.json.new latest.json.sig.new && mv latest.json.sig.new latest.json.sig && mv latest.json.new latest.json"
if ($LASTEXITCODE -ne 0) { throw "could not put the new manifest in place" }
Write-Host "Published $Version."

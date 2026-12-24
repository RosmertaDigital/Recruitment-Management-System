# Builds the files for the server into artifacts\rms. Copying them there stays a decision of a person.
param([string]$Output = 'artifacts\rms')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $root $Output
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
dotnet publish (Join-Path $root 'RMS\RMS.csproj') -c Release -o $target --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publishing failed.' }
Copy-Item (Join-Path $PSScriptRoot 'database-rights.sql'), (Join-Path $PSScriptRoot 'backup.ps1'), (Join-Path $PSScriptRoot 'restore.ps1') $target
# Local settings hold a password and must never leave this machine.
$secrets = Get-ChildItem $target -Recurse -Include '*.Local.json', '*.pfx', '*.dump'
if ($secrets) { Remove-Item $target -Recurse -Force; throw "Not published, because these files must stay here: $($secrets.Name -join ', ')" }
"Ready in $target"

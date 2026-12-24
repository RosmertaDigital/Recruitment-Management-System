# Builds the files for the server. Copying them there stays a decision of a person.
#   tools\publish.ps1        artifacts\rms: no settings inside, they belong to the application pool
#   tools\publish.ps1 -Uat   artifacts\rms-uat and rms-uat.zip: ready to copy, with the settings of
#                            RMS\appsettings.UAT.Local.json and the uploaded files. HOLDS A PASSWORD: share it like one.
param([switch]$Uat)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$package = Join-Path $root $(if ($Uat) { 'artifacts\rms-uat' } else { 'artifacts\rms' })
$site = if ($Uat) { Join-Path $package 'RMS' } else { $package }
$settings = Join-Path $root 'RMS\appsettings.UAT.Local.json'
if ($Uat -and -not (Test-Path $settings)) { throw "Missing: $settings. See docs\DEPLOYMENT.md." }

if (Test-Path $package) { Remove-Item $package -Recurse -Force }
dotnet publish (Join-Path $root 'RMS\RMS.csproj') -c Release -o $site --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publishing failed.' }
Copy-Item (Join-Path $PSScriptRoot 'database-rights.sql'), (Join-Path $PSScriptRoot 'backup.ps1'), (Join-Path $PSScriptRoot 'restore.ps1') $site
# Local settings hold a password and must never leave this machine by accident.
$secrets = Get-ChildItem $package -Recurse -Include '*.Local.json', '*.pfx', '*.dump'
if ($secrets) { Remove-Item $package -Recurse -Force; throw "Not published, because these files must stay here: $($secrets.Name -join ', ')" }

if ($Uat) {
    Copy-Item $settings $site
    # Tells the site which settings to read, so that nothing has to be set on the application pool.
    $config = New-Object System.Xml.XmlDocument
    $config.PreserveWhitespace = $true
    $config.Load("$site\web.config")
    $variables = $config.CreateElement('environmentVariables')
    foreach ($pair in @(('ASPNETCORE_ENVIRONMENT', 'UAT'), ('ASPNETCORE_HTTPS_PORT', '443'))) {
        $variable = $config.CreateElement('environmentVariable')
        $variable.SetAttribute('name', $pair[0])
        $variable.SetAttribute('value', $pair[1])
        [void]$variables.AppendChild($variable)
    }
    [void]$config.SelectSingleNode('//aspNetCore').AppendChild($variables)
    $config.Save("$site\web.config")

    foreach ($folder in 'files', 'keys', 'logs') { [void](New-Item -ItemType Directory "$package\RMSData\$folder" -Force) }
    $uploads = Join-Path $root '.local\files'
    if (Test-Path $uploads) { Copy-Item "$uploads\*" "$package\RMSData\files" -Recurse }
    Copy-Item (Join-Path $PSScriptRoot 'uat-readme.txt') (Join-Path $package 'README.txt')
    # .NET writes the zip, because Compress-Archive leaves out empty folders.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path "$package.zip") { Remove-Item "$package.zip" }
    [IO.Compression.ZipFile]::CreateFromDirectory($package, "$package.zip")
    "Zipped to $package.zip"
}
"Ready in $package"

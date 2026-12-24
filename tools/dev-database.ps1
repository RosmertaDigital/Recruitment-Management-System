# Runs a private PostgreSQL for development from .local/postgres. Nothing is installed as a service.
#   tools/dev-database.ps1 start   creates the database and the connection for the tests on first use, and
#                                  points the website to it unless local settings exist already
#   tools/dev-database.ps1 stop
param([ValidateSet('start', 'stop', 'status')][string]$Action = 'start', [int]$Port = 5438)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$local = Join-Path $root '.local'
$bin = Join-Path $local 'postgres\bin'
$data = Join-Path $local 'pgdata'
$settings = Join-Path $root 'RMS\appsettings.Development.Local.json'
if (-not (Test-Path "$bin\postgres.exe")) { throw "PostgreSQL binaries are missing. Extract the PostgreSQL Windows zip so that $bin\postgres.exe exists." }

function Test-Running { & "$bin\pg_ctl.exe" status -D $data | Out-Null; return $LASTEXITCODE -eq 0 }

if ($Action -eq 'stop') { & "$bin\pg_ctl.exe" stop -D $data -m fast; return }
if ($Action -eq 'status') { if (Test-Running) { "Running on port $Port" } else { 'Stopped' }; return }

$isNew = -not (Test-Path "$data\PG_VERSION")
if ($isNew) {
    $password = [guid]::NewGuid().ToString('N')
    $passwordFile = Join-Path $local 'pw.tmp'
    [IO.File]::WriteAllText($passwordFile, $password)
    try { & "$bin\initdb.exe" -D $data -U rms_dev --pwfile=$passwordFile --auth=scram-sha-256 --encoding=UTF8 --locale=C | Out-Null }
    finally { Remove-Item $passwordFile }
    if ($LASTEXITCODE -ne 0) { throw 'initdb failed.' }
    $connection = "Host=127.0.0.1;Port=$Port;Database=rms_dev;Username=rms_dev;Password=$password"
    [IO.File]::WriteAllText((Join-Path $local 'dev-connection.txt'), $connection)
    if (-not (Test-Path $settings)) { [IO.File]::WriteAllText($settings, (@{ ConnectionStrings = @{ PrimaryDatabase = $connection } } | ConvertTo-Json)) }
}
if (-not (Test-Running)) {
    # Its own hidden window: pg_ctl would otherwise keep this console's output open.
    Start-Process "$bin\pg_ctl.exe" -ArgumentList "start -w -D `"$data`" -l `"$local\postgres.log`" -o `"-p $Port -h 127.0.0.1`"" -WindowStyle Hidden
    for ($i = 0; $i -lt 80; $i++) {
        if ((Test-Path "$data\postmaster.pid") -and (Select-String -Path "$data\postmaster.pid" -Pattern '^ready' -Quiet)) { break }
        Start-Sleep -Milliseconds 250
    }
    if (-not (Test-Running)) { throw "PostgreSQL did not start. See $local\postgres.log" }
}
if ($isNew) {
    $env:PGPASSWORD = $password
    try { & "$bin\psql.exe" -h 127.0.0.1 -p $Port -U rms_dev -d postgres -c 'CREATE DATABASE rms_dev' } finally { Remove-Item Env:PGPASSWORD }
}
"PostgreSQL is ready on 127.0.0.1:$Port"

# Restores a backup of tools\backup.ps1 into an empty database and an empty folder. It never overwrites anything:
# create a new database first, check the result, then point the website to it.
param(
    [Parameter(Mandatory)][string]$Dump, [Parameter(Mandatory)][string]$BackupFiles, [Parameter(Mandatory)][string]$FilesPath, [Parameter(Mandatory)][string]$Database,
    [string]$User = 'rms_owner', [string]$DbHost = 'localhost', [int]$Port = 5432, [string]$PgBin = 'C:\Program Files\PostgreSQL\18\bin')
$ErrorActionPreference = 'Stop'
$connection = @('-w', '-h', $DbHost, '-p', $Port, '-U', $User, '-d', $Database)
if (-not (Test-Path $Dump)) { throw "The file $Dump does not exist." }
if (-not (Test-Path $BackupFiles)) { throw "The folder $BackupFiles does not exist." }
if ((Test-Path $FilesPath) -and (Get-ChildItem $FilesPath | Select-Object -First 1)) { throw "$FilesPath is not empty." }
$tables = & "$PgBin\psql.exe" @connection -At -c "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'"
if ($LASTEXITCODE -ne 0) { throw 'The database cannot be reached.' }
if ([int]$tables -ne 0) { throw "The database $Database is not empty." }

& "$PgBin\pg_restore.exe" @connection --no-owner --no-privileges --exit-on-error --single-transaction $Dump
if ($LASTEXITCODE -ne 0) { throw 'pg_restore failed. The database is unchanged.' }
robocopy $BackupFiles $FilesPath /E /R:2 /W:5 /NP /NFL /NDL /NJH /NJS | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying the files failed (robocopy $LASTEXITCODE)." }
"Restored. Now run database-rights.sql, and compare the numbers of applications and files with the old system."
exit 0

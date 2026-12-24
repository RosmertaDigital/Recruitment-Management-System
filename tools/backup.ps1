# Backs up the RMS database and the uploaded files. Schedule it daily with Windows Task Scheduler, and copy the target to another machine.
# The password comes from the environment variable PGPASSWORD or from pgpass.conf of the account that runs the task, never from this command line.
param(
    [Parameter(Mandatory)][string]$FilesPath, [Parameter(Mandatory)][string]$Target,
    [string]$Database = 'rms', [string]$User = 'rms_owner', [string]$DbHost = 'localhost', [int]$Port = 5432,
    [string]$PgBin = 'C:\Program Files\PostgreSQL\18\bin', [int]$KeepDays = 30)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $FilesPath)) { throw "The folder $FilesPath does not exist." }
New-Item -ItemType Directory -Force "$Target\database", "$Target\files" | Out-Null
$dump = "$Target\database\rms_$(Get-Date -Format 'yyyy-MM-dd_HHmmss').dump"

# The database first: a file is stored before its record, so every file the dump mentions is already there to be copied.
& "$PgBin\pg_dump.exe" -w -Fc -h $DbHost -p $Port -U $User -d $Database -f "$dump.part"
if ($LASTEXITCODE -ne 0) { throw 'pg_dump failed. No backup was made.' }
& "$PgBin\pg_restore.exe" --list "$dump.part" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The backup cannot be read back.' }
Rename-Item "$dump.part" $dump

# Stored files never change, so only new ones are copied.
robocopy $FilesPath "$Target\files" /E /R:2 /W:5 /NP /NFL /NDL /NJH /NJS | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying the files failed (robocopy $LASTEXITCODE)." }

Get-ChildItem "$Target\database" -Filter 'rms_*.dump' | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) } | Remove-Item
"Backup finished: $dump"
exit 0

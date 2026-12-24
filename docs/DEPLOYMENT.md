# Deployment to IIS

**Not yet tried on a Windows Server.** The published build ran under IIS Express with the in-process module, Production settings and the restricted database account. Publishing, migration, rights, backup and restore were tried on a development machine. Install on a test server first, use it for the UAT, and note there what differs.

## UAT: one package, nothing to set

```powershell
.\tools\publish.ps1 -Uat
```

It writes `artifacts\rms-uat` and `artifacts\rms-uat.zip`: the website with its settings, and the uploaded files beside it. Copy it to the server and follow the `README.txt` inside. **The package holds the database password: share it like one, never by mail or in Git.**

The settings come from `RMS\appsettings.UAT.Local.json` on the maintainer's computer, which Git ignores. It has `ConnectionStrings:PrimaryDatabase` and the three `Storage` paths. An environment variable of the same name on the server wins over the file.

The rest of this document is for production, where the settings stay out of the files.

## 1. Server

- Windows Server with IIS and the **ASP.NET Core 10 Hosting Bundle**.
- PostgreSQL. Development uses version 18.
- A TLS certificate. RMS does not work over plain HTTP outside Development: requests are redirected, and sign-in cookies need HTTPS.

## 2. Database

PostgreSQL 16 or later. For UAT the database `RMSTest` exists already, with all scripts and demo data: set its connection in step 5 and skip steps 2 and 4. Production gets its own database and accounts, as described here.

Use two accounts, so that the website cannot change tables or history. Run as a PostgreSQL administrator, with your own passwords:

```sql
CREATE ROLE rms_owner LOGIN PASSWORD '...';
CREATE ROLE rms_app   LOGIN PASSWORD '...';
CREATE DATABASE rms OWNER rms_owner;
```

Then, connected to `rms`:

```sql
REVOKE ALL ON DATABASE rms FROM PUBLIC;
GRANT CONNECT ON DATABASE rms TO rms_app;
```

The rights on the tables come from `database-rights.sql`, **after every migration** (step 4).

## 3. Publish

```powershell
.\tools\publish.ps1
```

It writes to `artifacts\rms`, adds the scripts for rights, backup and restore, and stops if a local settings file would be included. Copy the output to the site folder, for example `D:\Sites\RMS`. Create `D:\RMSData\keys`, `D:\RMSData\files` and `D:\RMSData\logs` **outside** the site folder. Give the application pool identity read access to the site and modify access to `D:\RMSData`.

## 4. Migrate

In a PowerShell window on the server, in the site folder:

```powershell
$env:ConnectionStrings__PrimaryDatabase = 'Host=...;Database=rms;Username=rms_app;Password=...'
$env:ConnectionStrings__MigrationDatabase = 'Host=...;Database=rms;Username=rms_owner;Password=...'
dotnet RMS.dll --migrate
dotnet RMS.dll --create-admin <user name> <email> "<full name>"
```

Then give the website its rights, as the owner:

```powershell
& "C:\Program Files\PostgreSQL\18\bin\psql.exe" -h ... -U rms_owner -d rms -v ON_ERROR_STOP=1 -f database-rights.sql
```

Without this step, pages with new tables fail with "permission denied" in the log.

`--create-admin` is for the first installation. It prints a temporary password once. Close the window afterwards. The website itself must not have the owner connection string.

## 5. Site

Create an application pool with **No Managed Code** and a site with an HTTPS binding. Set these environment variables on the application pool, not in `web.config`, which each publish overwrites:

| Variable | Value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `ASPNETCORE_HTTPS_PORT` | `443` |
| `ConnectionStrings__PrimaryDatabase` | The `rms_app` connection string |
| `Storage__KeysPath` | `D:\RMSData\keys` |
| `Storage__FilesPath` | `D:\RMSData\files` |
| `Storage__LogsPath` | `D:\RMSData\logs` |
| `AllowedHosts` | The site's host name |

They can be set in IIS Manager under Configuration Editor, `system.applicationHost/applicationPools`. IIS keeps them in readable form in `applicationHost.config`, so limit who administers the server.

Without `Storage__KeysPath`, everyone may be signed out when the pool recycles.

Reminders run inside the site. Set the pool to **Start Mode: AlwaysRunning** with **Idle Time-out: 0**, and the site to **Preload Enabled**, or no reminders are sent while nobody uses RMS. A separate Windows service is not needed. If several servers run the site, only one of them sends each reminder.

## 6. Check

- `https://<site>/health` answers `Healthy`.
- `http://` redirects to `https://`.
- Sign in, change the temporary password, open **Audit trail**.
- A log file appears in the logs folder.
- Open a sample under **Letter templates**. Letters use the Windows fonts of the server.
- Candidates open upload links from the internet, so `/Upload` must be reachable from there. If the rest of RMS is limited to the office network, allow only `/Upload`, `/css`, `/js`, `/lib` and `/images` from outside.
- IIS writes addresses to its own log, and an upload link contains its key. Exclude `/Upload` from IIS logging or limit who reads those logs.

## Upgrade

1. Put `app_offline.htm` in the site folder.
2. Run `backup.ps1` (below) and keep the old site folder.
3. Copy the new files, run `--migrate` with the owner connection string, then `database-rights.sql`.
4. Remove `app_offline.htm` and check `/health`.

To go back, put the old folder back and, if a migration ran, restore the backup.

## Backup

`backup.ps1` saves the database, checks that the file can be read, and then copies new uploaded files. Database copies older than 30 days are removed; files are never removed.

```powershell
.\backup.ps1 -FilesPath D:\RMSData\files -Target E:\RMSBackup
```

Run it daily with Task Scheduler, under an account that may read the files folder. Put the password into that account's `%APPDATA%\postgresql\pgpass.conf`, as `localhost:5432:rms:rms_owner:<password>`, never into the task. The task must run whether the user is signed in or not, and somebody must be told when it ends with an error.

The backup contains identity documents and salaries. Copy it to a second machine, encrypt that target, and limit who can open it. The keys folder is not needed: after a restore everybody signs in again.

## Restore

`restore.ps1` only writes to an **empty** database and an **empty** folder, so it cannot destroy the running system.

1. Stop the site if it still runs.
2. Create the database: `CREATE DATABASE rms_restored OWNER rms_owner;`, with the two statements of step 2 for that name.
3. Restore:

   ```powershell
   .\restore.ps1 -Dump E:\RMSBackup\database\rms_<date>.dump -BackupFiles E:\RMSBackup\files -FilesPath D:\RMSData\files_restored -Database rms_restored
   ```
4. Run `database-rights.sql` in the new database.
5. Point `ConnectionStrings__PrimaryDatabase` and `Storage__FilesPath` to the new database and folder, recycle the pool.
6. Check `/health`, sign in, open a candidate with a resume and an offer letter, and compare the number of applications.

Practise this once before go-live and then twice a year. In the trial on 23 December 2026, numbers of records, triggers, indexes, constraints and files were equal before and after.

## Settings

| Setting | Default |
|---|---|
| `Security:IdleTimeoutMinutes` | 30 |
| `Security:SessionHours` | 12 |
| `Security:MaxFailedLogins` | 5 |
| `Security:LockoutMinutes` | 15 |
| `Security:LoginAttemptsPerMinute` | 20 per address |
| `Security:UploadRequestsPerMinute` | 60 per address, for the candidate upload page |
| `Reminders:CheckEveryMinutes` | 60; 0 turns reminders off, and letters no longer expire by themselves |
| `Reminders:UnfilledReviewDays` | 45 |
| `Recruitment:ReapplyMonths` | 6; 0 removes the wait after a rejection |
| `Recruitment:OverdueDays` | 3 days in one screening or selection stage |
| `Recruitment:FeedbackReminderDays` | 1; 0 sends no feedback reminders |
| `Recruitment:UploadLinkDays` | 7 |
| `Recruitment:LetterValidDays` | 7, suggested for each letter |
| `Recruitment:JoiningReminderDays` | 3 days before the joining; 0 sends no joining reminders |
| `Recruitment:AgeingDays` | 30, 60, 90: the limits of the ageing report |

If a reverse proxy or load balancer is placed in front of IIS, all users share its address for the sign-in limit and the audit trail until forwarded headers are configured. RMS does not trust those headers today.

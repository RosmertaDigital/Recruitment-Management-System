RMS, UAT PACKAGE
================
This package holds a database password. Share it like one, and delete the copies you no longer need.

RMS       the website, with all settings (RMS\appsettings.UAT.Local.json)
RMSData   uploaded files, keys and logs. Must stay beside the RMS folder.

FIRST INSTALLATION
1. The server needs IIS and the ASP.NET Core 10 Hosting Bundle. Run "iisreset" after installing the bundle.
2. Copy both folders into one folder outside C:\inetpub\wwwroot, for example D:\Sites\RMS-UAT.
3. IIS Manager, Application Pools, Add: name RMS-UAT, .NET CLR version "No Managed Code".
4. Sites, Add Website: name RMS-UAT, pool RMS-UAT, physical path D:\Sites\RMS-UAT\RMS,
   binding https, port 443, with your host name and certificate.
   Add a second binding http, port 80, so that http addresses are sent to https.
   Without https nobody can sign in.
5. Give the site its rights, in PowerShell as administrator:
     icacls D:\Sites\RMS-UAT\RMS /grant "IIS AppPool\RMS-UAT:(OI)(CI)RX"
     icacls D:\Sites\RMS-UAT\RMSData /grant "IIS AppPool\RMS-UAT:(OI)(CI)M"
6. Open https://<host name>/health. It answers "Healthy".
7. For reminders: pool, Advanced Settings: Start Mode AlwaysRunning, Idle Time-out 0.

The database is ready. No script has to be run.

UPDATE
1. Put a file named app_offline.htm into the RMS folder, so that the site stops.
2. Replace the contents of the RMS folder, except app_offline.htm. Do NOT replace RMSData:
   it holds what the testers uploaded.
3. If the new version has database scripts, in PowerShell in the RMS folder:
     $env:ASPNETCORE_ENVIRONMENT = 'UAT'; dotnet RMS.dll --migrate
4. Delete app_offline.htm.

IF IT DOES NOT START
- 500.19: the Hosting Bundle is missing.   500.30 or 500.31: see Windows Event Viewer, Application.
- /health answers "Unhealthy": the server cannot reach the database. Check the firewall.
- Other errors: RMSData\logs. The folder stays empty until there is something to report.

# Next Windows boot: checks for OpenHW 1.2.1

Left on 2026-12-01 from the Linux side. The repo is the same folder on both systems: `F:\Claude\OpenHW` on Windows =
`/mnt/SOLIDIGM/Claude/OpenHW` on Linux. Claude on Windows: run the steps below for the owner, then tell them what you
found. Claude on Linux: step 4 is yours.

## 1. Save the Windows sensor list

This feeds the Linux ↔ Windows sensor-id translation added in 1.2.0 (`src/OpenHW.App/Sensors/CrossPlatformIds.cs`).
Run in PowerShell (no elevation needed; the OpenHW Helper service should be running, so the BMC and HSMP sensors are
included):

```powershell
Start-Process -FilePath 'C:\StandAlone\OpenHW\openhw.exe' -ArgumentList '--ids', 'F:\Claude\OpenHW\dist\ids-windows.txt' -Wait
(Get-Content 'F:\Claude\OpenHW\dist\ids-windows.txt').Count
```

`Start-Process -Wait` because openhw.exe is a GUI program: PowerShell wouldn't wait for it otherwise. It takes
about 5–35 s (it waits for the BMC's first reading). Expect several hundred lines: id, group, name and unit,
tab-separated. The file goes in `dist\` (gitignored) because the ids include drive identities and GPU UUIDs, which
stay out of the public repo.

## 2. Check the 1.2.1 build (made on Linux, first time)

- **Program icon**: `C:\StandAlone\OpenHW\openhw.exe` shows the OpenHW icon in Explorer, and the window's title bar
  and taskbar button show it too.
- **Version**: the footer says `1.2.1 · 1f6ffa5` (or check with
  `(Get-Item 'C:\StandAlone\OpenHW\openhw.exe').VersionInfo.ProductVersion` → `1.2.1+1f6ffa5`).
- **Helper**: the OpenHW Helper service is running the new `openhw-helper.exe` (Settings → Driver Management, or
  `Get-Service 'OpenHW Helper'`). If anything is wrong, the v1.1.11 release zip on GitHub is the rollback.

## 3. Tell the owner (done on Windows 2026-12-01: see the handoff)

Report the line count from step 1 and what step 2 showed. Don't change any code on Windows for this.

## 4. Back on Linux (Claude on Linux)

Compare `dist/ids-windows.txt` with a fresh Linux list (`openhw --ids`). For each sensor both systems have under
different ids, add a pair to `CrossPlatformIds.Pairs` (or a rule like the NVMe one) with a test in
`tests/OpenHW.App.Tests/CrossPlatformIdsTests.cs`. Likely candidates: NVML extras (`nvml:<uuid>:extra:…` on Linux,
`nvml:<uuid>:win:…` on Windows). Network adapters have no stable key in common, so leave them. Then delete this
file and note the result in the handoff.

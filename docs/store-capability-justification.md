# TweakHub: Microsoft Store capability justification (policy 10.6.3)

Product ID `9P5R2R5TRKL3` · package `LorenzoMassafra.TweakHub` · package for resubmission: `1.9.0.0` (x64, manifest `packaging/msix/AppxManifest.xml`, Store build = `-p:StorePackage=true`, compile symbol `MSIX_STORE`).
Support: `primebuild.official@gmail.com` · support page `https://primebuild.website/apps/tweakhub/support/` · privacy policy `https://primebuild.website/apps/tweakhub/privacy/` · public copy of this document `https://primebuild.website/apps/tweakhub/store-justification/` · source: `https://github.com/PrimeBuild-pc/TweakHub` (MIT).

This version answers the report of **3 Dec 2026**, which denied `allowElevation` and `unvirtualizedResources` again and asked for the points answered in section 2. What changed in the package since that report:

1. **`allowElevation` is removed.** The packaged process never elevates itself; the elevated restart of TweakHub is switched off in the Store build. Single operations that need administrator rights still start one System32 tool through the standard UAC prompt; on Windows 11 this works without the capability (tested, section 3).
2. **`unvirtualizedResources` is narrowed to Flexible Virtualization**: one excluded folder (`%LOCALAPPDATA%\TweakHub`) and 18 excluded HKCU keys, the exact keys the built-in tweaks write. Every other HKCU and AppData write of the package stays virtualized.
3. **Custom content is boxed in** (Store build only): custom registry tweaks and playbooks may only target the 18 HKCU keys plus 8 HKLM performance keys, never a deny list of sensitive locations; user-written scripts cannot run as administrator; playbook packages cannot bring scripts.
4. **Backup integrity and consent**: the registry backup is now read back from disk and compared before any write, and the change is refused if that fails; every tweak apply in the Store build shows the exact keys, values and commands and waits for confirmation.

Everything below was read from the code of this repository or measured on the test VM. Where something was **not** tested, it says so (section 5).

---

## 1. Text entered in Partner Center

Each restricted-capability field accepts at most 500 characters; the answers to every question are in "Notes for certification" (limit 6,000) and in section 2.

**runFullTrust** (≤500)

> TweakHub (WPF/.NET) is a Windows 11 tuning and diagnostics utility. It changes real Windows settings the user selects (registry, services, power plans, drivers) through Win32 APIs and System32 tools a UWP app cannot call, so it runs as a full-trust packaged desktop app. No service, driver, scheduled task or auto-start is installed. Full 10.6.3 answers and VM test logs: https://primebuild.website/apps/tweakhub/store-justification/

**unvirtualizedResources** (≤500)

> Narrowed to Flexible Virtualization (Windows 11 only): excluded are %LOCALAPPDATA%\TweakHub (backups, undo, logs shared with the elevated child) and 18 HKCU keys the built-in tweaks write; all other HKCU/AppData writes stay virtualized (VM-tested). Custom tweaks/playbooks: only those keys plus 8 HKLM performance keys; policies, autorun, security, credentials, browsers, other apps blocked. Key list: https://primebuild.website/apps/tweakhub/store-justification/

**allowElevation**: removed from the manifest.

**Notes for certification**: the text in the code block below.

```text
TweakHub 1.9.0 - notes for certification (answers to the 3 Dec 2026 report)
Full answers, key catalogue and VM logs: https://primebuild.website/apps/tweakhub/store-justification/
Support: primebuild.official@gmail.com

CHANGES: allowElevation removed; the app never restarts itself elevated. unvirtualizedResources narrowed from package-wide to Flexible Virtualization: ExcludedDirectory $(KnownFolder:LocalAppData)\TweakHub and 18 ExcludedKeys, all HKCU (list on the page above). Desktop6 switches stay only as a pre-Windows-11 fallback; MinVersion is Windows 11, where the lists apply (tested).

1 PATHS. All app data is in %LOCALAPPDATA%\TweakHub\Store: Data (settings, registry-backup.json, operations.jsonl log, Undo\<scope>\ undo and startup backups, Logs\ playbook logs), Apps (tools the user downloads), Machine (pending-restart state). The UI and the elevated child exchange data only through these files and through one named pipe per operation (output text). Other files: temp scripts in %TEMP% (hash-checked, deleted), driver backups in Documents\TweakHub\Drivers, %ProgramData%\TweakHub-DriverBackups and TweakHub-Tron-* (admin-only, only when the user runs those tools).
2 HKCU CATALOGUE. 18 keys, each with the tweaks that use it, on the page above. A unit test fails the build if a built-in tweak writes an HKCU key not in the manifest list.
3 CUSTOM CONTENT. Store build: custom tweaks and playbook values must be under the 18 HKCU keys or 8 HKLM performance keys, and are refused under \Policies\, Run/RunOnce, Winlogon, IFEO, Active Setup, ShellEx, Shell Folders, Environment, Classes, Services, Lsa, SecurityProviders, Windows Defender, Credentials, Cryptography, Protect, Internet Settings, browser vendor keys, and values such as SCRNSAVE.EXE, Shell, Userinit, BootExecute, Debugger. Checked at save, at import, before every run.
4 HKLM. The packaged process never writes HKLM (no rights at medium IL). HKLM, HKCU\Software\Policies, services, power plans and driver store are written only by the elevated child.
5 ELEVATED CHILD. One process per confirmed operation, started with ShellExecute runas (UAC every time): reg.exe or powercfg.exe from System32 with fixed arguments, or powershell.exe running a script that TweakHub generated from fixed templates (values passed as escaped literals) or that ships in the package; the child refuses the script if its SHA-256 differs from the approved copy. No long-running worker, no service, no command channel. A playbook can only reference built-in operations and custom registry tweaks; it cannot pass commands, executables, arguments or paths outside the allowlist, and packages with scripts are refused. User scripts never run as administrator in the Store build.
6 CONSENT. Every apply shows the exact key, value and command (reg.exe/powercfg/Set-Service lines) and needs a click on Apply; playbooks show a preflight with each step and administrator steps.
7 BACKUP. The original value is written to registry-backup.json (atomic write), read back and compared before the change; if writing or verifying fails, nothing is changed and the failure is logged.
8 UNDO. Undo restores only if the current value still equals what TweakHub last wrote (type and data), checked in the UI and again inside the elevated script; otherwise it stops, logs restore_conflict and keeps the backup. A failed write is rolled back the same way.
9 CRASH. Each value is backed up before it is written, so after a crash every change made so far has a backup and shows as applied with Restore. A playbook stops at the first failed step and never resumes on its own. An interrupted rollback is marked and the backup kept.
10 UNINSTALL. Windows changes stay; restore them first (stated in the app, Settings > Before you uninstall, and on the support page). Then delete %LOCALAPPDATA%\TweakHub, Documents\TweakHub and %ProgramData%\TweakHub-* folders, HKLM\SOFTWARE\TweakHub\StartupBackups and the "TweakHub Outbound" firewall rules.
11 ASSURANCE. unvirtualizedResources is used only for the listed folder and keys, only for user-selected TweakHub operations described here, never for undisclosed changes or third-party app data.

Safe smoke test: start TweakHub, open Devices, Links and Security, preview a registry tweak, open Settings. To see elevation: apply one HKLM tweak, accept UAC, then Restore it.
```

---

## 2. Point-by-point answers

### 2.1 Exact file-system paths

All data TweakHub writes for itself is under **`%LOCALAPPDATA%\TweakHub\Store`** (`AppDataPath.RootPath` in the Store build), the only excluded directory:

| Path | Content | Written by |
|---|---|---|
| `Store\Data\` | settings, favourites, custom tweaks, playbooks (`*.json`) | UI |
| `Store\Data\Undo\<scope>\registry-backup.json` | original value of every registry value TweakHub changed, plus the last value it wrote (`LastApplied`) | UI, before every change |
| `Store\Data\Undo\<scope>\operations.jsonl` | log of every apply, rollback, restore and conflict | UI |
| `Store\Data\Undo\<scope>\startup-backups\`, `disabled-services.json`, `dns-backup.json`, `applied-tweaks.json`, `network-adapters.json`, `disabled-devices.json`, `third-party-consent.json` | undo data of the other pages | UI; the startup backup file is written by the elevated child (2.5) |
| `Store\Data\Logs\playbook-<name>-last.log` | result of the last playbook run | UI |
| `Store\Apps\` | tools the user chose to download | UI |
| `Store\Machine\pending-restarts.json` | changes that wait for a restart | UI |
| `%LOCALAPPDATA%\TweakHub\crash.log` | unhandled exceptions | UI |

`<scope>` is a SHA-256 of the machine GUID and the user SID, so a copied profile never restores another PC's values.

UI-to-worker coordination: the elevated child gets the script path and its SHA-256 on its command line, reads the backup files above where needed, and sends its output back through one named pipe created for that operation. Nothing else is shared.

Outside that folder, written only when the user starts the matching feature: temporary scripts in `%TEMP%` (`TweakHub-*`, deleted after the run; `%TEMP%` is an existing folder and not redirected, tested), driver backups in `Documents\TweakHub\Drivers` (Documents is not virtualized), `%ProgramData%\TweakHub-DriverBackups` and `%ProgramData%\TweakHub-Tron-*` (written by the elevated child), `HKLM\SOFTWARE\TweakHub\StartupBackups\` (backups of machine-wide startup entries, elevated child), files the user exports through a Save dialog.

### 2.2 Built-in registry catalogue (HKCU)

Excluded keys = `StoreRegistryPolicy.UserKeys` = `ExcludedKeys` in the manifest (`StoreRegistryPolicyTests.ManifestExcludesExactlyThePolicyUserKeys`). `StoreRegistryPolicyTests.EveryBuiltInUserValueWrittenByThePackageIsExcludedFromVirtualization` loads the whole built-in catalogue and fails if any HKCU value the packaged process writes is outside this list.

| HKCU key (subkeys included) | Category | Values written by built-in tweaks |
|---|---|---|
| `Control Panel\Desktop` (and `\WindowMetrics`) | Responsiveness, visual effects | `MenuShowDelay`; `WindowMetrics\MinAnimate` |
| `Control Panel\Mouse` | Input | `MouseSpeed`, `MouseThreshold1`, `MouseThreshold2` (mouse acceleration) |
| `Software\Microsoft\DirectX\UserGpuPreferences` | Gaming | `DirectXUserGlobalSettings` (optimisations for windowed games) |
| `Software\Microsoft\Siuf\Rules` | Privacy | `NumberOfSIUFInPeriod` (feedback requests) |
| `Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo` | Privacy | `Enabled` (advertising ID) |
| `Software\Microsoft\Windows\CurrentVersion\Applets\Regedit` | Startup page | `LastKey`, so "Open in Registry Editor" opens at the selected entry |
| `Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager` | Privacy | `SilentInstalledAppsEnabled`, `SoftLandingEnabled`, `SystemPaneSuggestionsEnabled` and four `SubscribedContent-<id>Enabled` values (suggestions and tips) |
| `Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced` | Start, taskbar | `Start_IrisRecommendations`; `TaskbarDeveloperSettings\TaskbarEndTask` |
| `Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize` | Startup | `StartupDelayInMSec` |
| `Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects` | Visual effects | `VisualFXSetting` |
| `Software\Microsoft\Windows\CurrentVersion\GameDVR` | Gaming | `AppCaptureEnabled` |
| `Software\Microsoft\Windows\CurrentVersion\Privacy` | Privacy | `TailoredExperiencesWithDiagnosticDataEnabled` |
| `Software\Microsoft\Windows\CurrentVersion\PushNotifications` | Notifications | `ToastEnabled` |
| `Software\Microsoft\Windows\CurrentVersion\Search` | Search | `BingSearchEnabled` |
| `Software\Microsoft\Windows\CurrentVersion\SearchSettings` | Search | `IsDynamicSearchBoxEnabled` |
| `Software\Microsoft\Windows\CurrentVersion\Themes\Personalize` | Appearance | `EnableTransparency` |
| `Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement` | Privacy | `ScoobeSystemSettingEnabled` ("finish setting up" prompts) |
| `System\GameConfigStore` | Gaming | `GameDVR_FSEBehaviorMode`, `GameDVR_HonorUserFSEBehaviorMode`, `GameDVR_DXGIHonorFSEWindowsCompatible` (fullscreen optimisations) |

`HKCU\Software\Policies\Microsoft\Windows\Explorer` (`DisableNotificationCenter`, `DisableSearchBoxSuggestions`) and `\WindowsCopilot` (`TurnOffWindowsCopilot`) are also used by built-in tweaks, but a standard user cannot write `HKCU\Software\Policies`, so those values are written only by the elevated child (outside the package) and need no exclusion.

### 2.3 Custom tweak and playbook boundaries; protected locations

Store build only (`StoreRegistryPolicy`, `StoreDistribution.IsStoreBuild`):

- **Allowlist.** A custom registry tweak (and any custom tweak a playbook references) must be under one of the 18 HKCU keys above or one of 8 HKLM performance keys: `SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile`, `SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching`, `SYSTEM\CurrentControlSet\Control\CrashControl`, `\GraphicsDrivers`, `\Power\PowerThrottling`, `\PriorityControl`, `\Session Manager\Memory Management\PrefetchParameters`, `\Session Manager\Power`. Playbook "Registry" steps were already limited to per-device interrupt and USB power values TweakHub itself writes (`PlaybookService.IsAllowedRegistryValue`).
- **Deny list, on top of the allowlist**, any hive: key paths containing `\Policies\`, `\Run\`, `\RunOnce\`, `\RunServices`, `\Winlogon\`, `\Image File Execution Options\`, `\Active Setup\`, `\ShellEx`, `\ShellIconOverlayIdentifiers\`, `\Shell Folders\`, `\Environment\`, `\Classes\`, `\Services\`, `\Lsa\`, `\SecurityProviders\`, `\Windows Defender`, `\Credentials\`, `\Cryptography\`, `\Protect\`, `\Internet Settings\`, `\AppCertDlls\`, `\KnownDLLs\`, `\Google\`, `\Mozilla\`, `\BraveSoftware\`, `\Edge\`, `\Opera Software\`; value names `SCRNSAVE.EXE`, `BootExecute`, `SetupExecute`, `Shell`, `Userinit`, `Load`, `Run`, `AppInit_DLLs`, `Debugger`. So custom content cannot touch security settings, credential or DPAPI stores, browser data or policies, other applications' keys, autorun persistence or policy keys.
- **Where it is enforced**: when a custom tweak is saved (`UserDataService.ValidateCustomTweak`, also used by profile and playbook-package import), in the playbook preflight, and immediately before every apply (`RegistryTweaksPage.ApplyCustomTweak_Click`, `PlaybookService.ExecuteTweak`). A second guard in `RegistryService` refuses any HKCU write by the packaged process outside the excluded keys, so nothing can be written silently into the private hive.
- **Scripts**: in the Store build a user-written script cannot be marked "run as administrator" (the option is hidden and refused at save, import and run); it runs with the user's own medium-integrity rights, like a script the user starts in their own terminal. A playbook package that contains scripts is refused at import.
- Tested by `StoreRegistryPolicyTests.CustomContentStaysInsideTheAllowlist` (13 cases) and `StorePackageTests.CustomContentIsLimitedToTheDocumentedLocationsAndCannotElevate` (run with `-p:StorePackage=true`).

Built-in features that touch protected areas, disclosed individually: the **Startup** page lists autorun entries and lets the user *disable* one (its full content is saved first) and later restore exactly that entry; in the Store build both actions run in the elevated child against `HKEY_USERS\<user SID>` (tested, section 3), so no autorun key is excluded from virtualization. The **Policies** page resets machine policy keys the user picks, after a backup. **Security** shows Defender and firewall status and opens Windows Security; the optional outbound-firewall rules are added through `New-NetFirewallRule` in the elevated child.

### 2.4 HKLM handling

The packaged process runs at medium integrity and cannot write HKLM; it never tries (`RegistryService.RequiresElevation` routes every non-HKCU key, and `HKCU\Software\Policies`, to the elevated child). HKLM is written only by the elevated child. The elevated child has no package identity (`GetCurrentPackageFullName` = 15700, tested), so its writes go to the real registry.

### 2.5 Elevated-worker interface

There is no persistent worker. Each operation the user confirms starts **one** process through `ShellExecute` with the `runas` verb (standard UAC prompt every time):

| Child | Arguments | Code |
|---|---|---|
| `%SystemRoot%\System32\reg.exe` | `add`/`delete`, key, `/v` name, `/t` type, `/d` data, `/f`, built from the change being applied | `RegistryService.RunElevatedReg` |
| `%SystemRoot%\System32\powercfg.exe` | fixed verbs for the power-plan feature | `PowerService.RunMutationAsync` |
| `%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe` | `-EncodedCommand` wrapper that reads one script file, checks its SHA-256 against the hash embedded by the UI, refuses it if it differs, runs it and returns output through a named pipe | `PowerShellService.ExecuteScriptAsync` |

The scripts are either generated by TweakHub from fixed templates (registry groups, service start types, startup entries, DNS; every value inserted as an escaped PowerShell literal, `PowerShellService.Literal`) or bundled in the package (`BuiltInScripts`). Third-party maintenance scripts (WinUtil, Marius Heier latency tools) and Tron are only run after a separate consent that shows the SHA-256 of the downloaded file; the elevated window refuses a changed file.

A playbook is a list of references (built-in tweak id, custom tweak id, built-in script id, winget id validated by regex, power-plan values, device class, service name from TweakHub's list, DNS preset). It cannot carry a command, an executable, PowerShell, command-line arguments or a registry path outside the allowlist; in the Store build it cannot carry scripts at all.

### 2.6 User consent

- Registry tweaks: in the Store build every apply opens a confirmation that lists the exact commands (for example `reg.exe add 'HKEY_CURRENT_USER\Control Panel\Mouse' /v 'MouseSpeed' /t REG_DWORD /d 0 /f`, or the `powercfg`/`Set-Service` lines) and needs **Apply**; high-risk tweaks also show the risk text. A "Preview" button shows the same text without applying.
- Custom tweaks: the confirmation shows the exact key, value name, type and data.
- Playbooks: a preflight lists every step, marks administrator steps and blocks invalid ones; the run starts only after confirmation; every administrator step shows UAC.
- Scripts: each built-in script has a confirmation describing what it does; the script text is viewable.

### 2.7 Backup integrity

`RegistryService.ApplyChangesAsync`: (1) reads the current type and data of every value; (2) stores them in `registry-backup.json` through an atomic write (temporary file, then replace; `JsonStore.Save`); (3) **reads the file back and compares every original** (`VerifySavedBackups`, new in 1.9.0); (4) only then writes. If (2) or (3) fails, the backup entries just added are discarded, the failure is logged in `operations.jsonl`, nothing is written and the UI reports failure (`StoreRegistryPolicyTests.ChangeIsBlockedWhenTheBackupCannotBeWritten`). A value whose original type cannot be restored is refused. An unreadable backup file is moved aside, never overwritten.

### 2.8 Undo limits

Each backup keeps the value TweakHub last wrote and verified (`LastApplied`). Restore (`RestoreValuesAsync`) proceeds only if the current type and data still equal it; if the user or another program changed the value since, restore stops, logs `restore_conflict` and keeps the backup, and the UI says the backup was kept. The same check is repeated inside the elevated script just before writing (`BuildRegScript` with an expected value), so a change made between the check and the write is not overwritten either. Rollback of a failed write uses the same conditional write. Startup entries: restore refuses if an entry with the same name already exists. Tested by `RegistryServiceTests.RestoreRefusesExternalChangeOfRegistryKindAndKeepsPersistentBackup` and `ConditionalRollbackLeavesExternalEditsAlone`.

### 2.9 Crash recovery

- **UI ends mid-change**: the backup was saved and verified before the write, so after a restart the value shows as changed with its Restore button. A playbook runs its steps one at a time and stops at the first failure; it never resumes by itself.
- **Elevated child ends or times out** (2-minute limit for registry groups): the UI checks every value afterwards; values not at the requested state are rolled back with the conditional write; if the rollback cannot be confirmed the backup is kept and marked `RollbackIncomplete`, and the user is told.
- **System stops**: the backup file is replaced atomically, so it is either the old or the new complete file. Changes that need a restart are recorded in `pending-restarts.json` and verified at the next start.

### 2.10 Persistence and uninstall

Uninstalling removes the package. It does not revert changes applied to Windows. Stated in the app (Store build, Settings, "Before you uninstall", six languages), on the support page and in the privacy policy.

| Remains | Where | How to remove or keep |
|---|---|---|
| Applied tweaks, policies, service start types, power-plan values, startup entries the user disabled | Windows | Restore from the app before uninstalling; or reinstall and restore |
| Backups, undo records, logs, settings, downloaded tools | `%LOCALAPPDATA%\TweakHub` | Delete the folder (keep it to restore after a reinstall) |
| Driver backups | `Documents\TweakHub\Drivers`, `%ProgramData%\TweakHub-DriverBackups` | Delete as administrator after restoring drivers if needed |
| Tron run copy | `%ProgramData%\TweakHub-Tron-*` | Delete as administrator |
| Backups of machine-wide startup entries | `HKLM\SOFTWARE\TweakHub\StartupBackups` | Restore the entries, or delete the key as administrator |
| Outbound firewall rules the user added | Windows Firewall, group "TweakHub Outbound" | Remove them on the Security page, or in Windows Defender Firewall |
| Apps installed through winget | Windows | `winget uninstall` or Settings > Apps |

Virtualized data in the package's private hive and `LocalCache` (custom scripts' own writes, for example) is removed by Windows with the package.

### 2.11 Formal assurance (unvirtualizedResources)

`unvirtualizedResources` is used solely to let the user-selected TweakHub operations described in this document reach the folder `%LOCALAPPDATA%\TweakHub` and the 18 HKCU keys listed in 2.2. It is not used for undisclosed system modifications or for third-party application data. Any change to the excluded list will be reflected in this document and in the manifest test.

### 2.12 allowElevation

Removed. The previous reports asked why it was needed; the answer is that it is not: on Windows 11 a packaged full-trust app can still start a non-packaged System32 tool through `runas` and the standard UAC prompt without declaring `allowElevation`, and that child runs without package identity (section 3). What the capability would add is elevating **TweakHub itself**; the Store build no longer does that (`Elevation.CanRestartElevated` is false, so bulk applies and playbooks show one UAC prompt per administrator step instead of one elevated restart). Least privilege therefore holds by construction: the UI stays at medium integrity, each administrator step is one short-lived System32 process with a fixed purpose, and no elevated process outlives its operation.

---

## 3. Evidence on the test VM (Windows 11, NeuroTune-W11)

**3 Dec 2026, package 1.9.0.0 as submitted** (test-signed copy of the same Store build), VM `NeuroTune-W11`, Windows 11 build 26300, administrator account with UAC. Scripts: `store-evidence/probe/flex-run.ps1`, `flex-probe.ps1`, `flex-plain.ps1`, `flex-child.ps1`, `flex-verify.ps1`; full log: `store-evidence/vm-flex-1.9.0-verify.txt`.

Method: `flex-run.ps1` installs the package, then starts `flex-probe.ps1` **inside** it (`Invoke-CommandInDesktopPackage`) from a task in the signed-in user's session with the limited UAC token, so the probe runs like TweakHub's UI: package identity, **medium integrity**. The probe repeats TweakHub's writes and starts the three kinds of elevated child through `runas`. `flex-verify.ps1` then checks everything from an ordinary process outside the package. UAC was set to elevate administrators without a prompt for the run only (no one can click the prompt in an automated run; the request still goes through the UAC service) and restored afterwards.

| Check, seen from outside the package | Result |
|---|---|
| Probe process | package identity `LorenzoMassafra.TweakHub_1.9.0.0_x64__2j208vxf88tt6`, Medium Mandatory Level |
| HKCU value in an excluded key (`Control Panel\Mouse`, `Explorer\Advanced`, `Control Panel\Desktop` via `HKEY_USERS\<SID>`) | in Windows |
| HKCU value outside the list (`Control Panel\Keyboard`, `Software\TweakHubProbeUnlisted`, also via `HKEY_USERS\<SID>`) | **not** in Windows (private package hive) |
| Backup written by the UI in `%LOCALAPPDATA%\TweakHub\Store\Data` | real path; the elevated child reads it |
| Undo record written by the elevated child | real path; the UI reads it |
| New folder under `%LOCALAPPDATA%` (not excluded) | redirected to `Packages\<PFN>\LocalCache` |
| Existing third-party folder (`%LOCALAPPDATA%\NVIDIA\DXCache`): delete a file, create a file | both in Windows (shader-cache cleanup works) |
| `runas` reg.exe, powercfg.exe, powershell.exe **without allowElevation** | all started elevated (exit 0), High Mandatory Level, no package identity (`GetCurrentPackageFullName` = 15700) |
| HKLM value written by elevated reg.exe | in Windows |
| User `Run` value written and another deleted by the elevated child through `HKEY_USERS\<SID>` (Startup page path) | both in Windows |
| Non-elevated powershell.exe started by the packaged process | no package identity, medium integrity; its HKCU write is in Windows |

Conclusions: the exclusions do what the manifest says and nothing more; `allowElevation` is not needed for TweakHub's elevated children; the `desktop6` switches in the manifest are not applied on Windows 11 (an unlisted key stayed virtualized).

Not reproduced: the earlier run of the same probe from a non-interactive task (S4U, full token, high integrity) is not counted. Its first version used `New-Item -Force`, which recreates an existing key; it emptied two keys of the VM test account (`Control Panel\Mouse`, `Control Panel\Desktop`), restored afterwards from `HKEY_USERS\.DEFAULT`. The probe now creates a key only when it is missing.

Earlier evidence (27 Nov 2026, Windows 11 25H2 build 26200, scripts `probe/probe.ps1` etc., screenshots `vm-*.png`): with default virtualization, HKCU tweaks stay in the private package hive and the backup/undo records split between `LocalCache` and the real folder; with Flexible Virtualization only the listed keys reach Windows; HKLM keys cannot be listed (MakeAppx error `C00CE169`, `manifests/FlexHklm.makeappx-error.txt`).

## 4. Earlier reports

- **24 Nov 2026**: both capabilities denied; answered with the package-wide manifest and VM tests (1.8.3.0).
- **3 Dec 2026**: denied again; this document, package 1.9.0.0.

## 5. Not verified

- Microsoft's current wording of 10.6.3.
- The TweakHub UI was not driven on the VM; the probe scripts reproduce its mechanisms (package identity, the same HKCU writes, `runas` children) inside the real 1.9.0.0 Store package.
- Windows 11 builds other than the VM's (26300); the November tests ran on 26200.
- Package identity of non-elevated children was observed for a powershell.exe started by the probe inside the package, not for one started by TweakHub.exe itself.
- The HKCU catalogue test covers the tweak catalogue (`TweakService`); other pages were checked by a source scan for HKCU literals.

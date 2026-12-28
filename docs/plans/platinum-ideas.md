# Ideas from Platinum Optimizer v10 (2026-12-26)

Source studied: Platinum Optimizer v10 (GPL-3.0, one PowerShell script of 39,226 lines). The script was read, never run. No code was
copied: TweakHub reimplements the chosen ideas in C#, and registry changes go through `RegistryService` (backup, verification, restore).

A value name in the script is not proof that Windows uses it. Each candidate was checked against Microsoft documentation, a clean
Windows 11 registry (build 26200) and the names contained in `ntoskrnl.exe`, `stornvme.sys` and `dxgkrnl.sys` of the same build.

## Already covered

| Platinum | TweakHub |
|---|---|
| Boot timers (`useplatformclock`, `disabledynamictick`, `useplatformtick`, `tscsyncpolicy`) | Tweak check, `BcdTimers` |
| `ThreadDpcEnable`, `GlobalTimerResolutionRequests`, `DisablePagingExecutive`, `LargeSystemCache`, `SvcHostSplitThresholdInKB`, csrss priority, MPO | Tweak check |
| `Win32PrioritySeparation`, `NetworkThrottlingIndex`, Prefetch, SysMain, `PowerThrottlingOff`, fast startup, hibernation | Registry tweaks, with preview and restore. They are not reported as somebody else's damage |
| `testsigning` | Not reported: it shows a watermark on the desktop and is a normal choice for driver development |

## Not imported

| Platinum | Reason |
|---|---|
| About 150 names under `kernel`, `Memory Management`, `Power`, `I/O System` and `stornvme` that the script itself deletes as "placebo" | Most do nothing. Reporting them would frighten people without helping. Examples not found in the kernel of build 26200: `EnableCfg`, `CsEnabled`, `LargePageDrivers`, `MaximumDpcQueueDepth`, `InterruptSteeringDisabled`, `KernelSEHOPEnabled` |
| `EnergyEstimationEnabled`, `EventProcessorEnabled`, `CoalescingTimerInterval`, `SerializeTimerExpiration`, `DisablePageCombining` | The kernel reads them, but no source shows harm or benefit clear enough to call them damage |
| Pool sizes, `SecondLevelDataCache`, `SessionPoolSize` | Present on a clean Windows with their default; obsolete, not harmful |
| `TdrDelay` | Rendering programs ask for a longer delay. Only `TdrLevel`, which turns recovery off, is reported |
| `ClearPageFileAtShutdown` | A security choice, not damage |
| Windows Update blocking, Defender removal, mass service disabling, service keys locked with Deny entries | Out of scope and harmful. TweakHub only repairs their effects |
| Bundled list of 37 programs without Control Flow Guard (`python.exe`, `javaw.exe`, `obs64.exe`...) | Lowers security without telling the user |

## Separate pull requests

Each item below is its own change; its details, limits and tests are in the pull request.

| Item | Decision |
|---|---|
| 2. Network repair | Repair detects core network services that are disabled or whose registry key has Deny entries (Platinum locks keys that way), and adapters stuck with code 56. `winsock reset` cannot help while the keys are locked |
| 3. Persistent tasks | Startup already lists, disables, removes and restores tasks. Only what is missing gets added |
| 4. Security-lowering tweaks | Opt-in, in a separate danger group, outside presets, profiles, playbook capture and bulk actions |
| 5. Interrupts | `SchedulingClass` only orders candidates that are already valid; MSI is offered only when the hardware reports it |
| 6. NVIDIA driver profiles | A few documented settings with exact restore, not the full Platinum profile |

## Implemented

### 1. Leftovers of other optimizers (Tweak check)

The new status **Review** separates "somebody may have chosen this" from "this is damage". Review entries are listed one by one, nothing
is preselected and a playbook cannot repair the per-program ones.

| Check | Values | Why | Evidence |
|---|---|---|---|
| `BcdHardware` | `x2apicpolicy`, `usephysicaldestination`, `configaccesspolicy`, `usefirmwarepcisettings`, `xsavedisable` | Replace hardware detection; `xsavedisable` removes AVX | Microsoft (`bcdedit /set`), except `configaccesspolicy`, which that page does not list |
| `BcdLimits` | `numproc`, `truncatememory`, `removememory` | Fewer processors or less memory | Microsoft (`bcdedit /set`) for the first two |
| `BcdSecurity` | `nointegritychecks`, `disableelamdrivers`, `nx AlwaysOff` | Turn protections off | Microsoft (`bcdedit /set`) |
| `BcdHypervisor` (Review) | `hypervisorlaunchtype off` | No memory integrity, WSL 2, Sandbox or Hyper-V | Microsoft (`bcdedit /set`) |
| `SystemMitigations` | `kernel\MitigationOptions` (CFG, ASLR, heap), `DisableExceptionChainValidation`, `MoveImages=0` | Exploit protections off for every program | Bit layout documented for `UpdateProcThreadAttribute`; names present in the kernel |
| `DpcSettings` | `DpcWatchdogPeriod`, `DpcTimeout`, `DpcQueueDepth`, `MinimumDpcRate`, `IdealDpcRate`, `AdjustDpcThreshold` | Deferred driver work and its watchdog | Read by the kernel and absent on a clean system. Harm is reasoned, not measured |
| `GpuTimeout` | `TdrLevel` other than 3 | No graphics driver recovery | Microsoft: testing only, end users should not change it |
| `NvmeDriver` | Fixed queue count, depth and coalescing in `stornvme` | Replace what Windows negotiates with each SSD | Read by the driver and absent from its INF. Harm is reasoned, not measured |
| `ModernStandby` (Review) | `PlatformAoAcOverride=0` | A laptop without S3 loses sleep | Read by the kernel; community evidence |
| `ProgramPriority` (Review) | IFEO `PerfOptions` of any program except csrss | Stays after the tool that wrote it is gone; ThreadPilot and users set it on purpose | Community evidence |
| `ProgramCfg` (Review) | IFEO `MitigationOptions` with CFG always off | Lowers security of that program | Bit layout documented for `UpdateProcThreadAttribute` |
| `QosPolicies` (Review) | DSCP value or throttle rate of QoS policies | Companies use them too, so they are never called damage. Repair writes `-1`, "not specified", and keeps the policy | Microsoft QoS policy documentation |

Fixed on the way: the `Mitigations` check reported every `FeatureSettingsOverride`. Microsoft (KB4073119) uses the same value to turn
**extra** protections on (72, 8264, 0x00800000), so its repair could lower security. Now only the bits that turn protections off are
reported and cleared.

Boot options are repaired with `bcdedit` and have no undo, as before. The confirmation now mentions the BitLocker recovery key.

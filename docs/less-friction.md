# Fewer prompts, same protection

Two changes: an opt-in way to open TweakHub without the UAC prompt, and **Undo** in place of questions that only guarded a change TweakHub can put back exactly.

## Opening TweakHub

`app.manifest` is `asInvoker`. Windows reads the manifest before any code runs, so with `highestAvailable` the prompt could never be avoided. `ElevatedLaunch.HandOver` now decides, in this order:

1. A TweakHub that is already open comes to the front. A normal process cannot raise an elevated window, so the second copy asks the first one through a named event (`RunningInstance`).
2. With the setting on and no arguments, the scheduled task is started. Task Scheduler accepting the request proves nothing: the copy waits for the new TweakHub to answer and falls back to UAC if the task refuses or 20 seconds pass.
3. Otherwise one UAC prompt, as before.
4. If the prompt is declined, TweakHub opens without administrator rights and asks for each operation. Before, it did not open.

After a declined prompt, Settings → Administrator rights has **Restart as administrator**, so one prompt replaces one per change.

A copy started with `--elevated` or `--restart` never tries again, so there is no loop. Standard users, and PCs with Administrator Protection, where the elevated token belongs to another account, skip the hand-over or go through UAC.

### Why the task runs as SYSTEM

The usual recipe is a task that runs the program *as the user, with highest privileges*. For a .NET program it gives silent administrator rights to anyone: the task inherits `HKCU\Environment`, which every unelevated program can write, and the runtime loads the DLLs named there (`DOTNET_STARTUP_HOOKS`, `CORECLR_PROFILER_PATH`…) before `Main`.

So the task runs `TweakHub.exe --launch-elevated <user SID>` as SYSTEM, whose environment only administrators control. That broker opens no window and takes nothing from the caller. It finds the user's active session, takes the user's own linked (elevated) token and starts TweakHub with it, with an environment built from the machine variables and the user's folders.

- The setting is offered only for a copy inside Program Files, reached without junctions, and never for a portable copy: elsewhere any program could replace the exe.
- The definition is passed from memory. Administrators own the task and only they and SYSTEM can change it; the user can read and start it. TweakHub reads it back and removes it if that is not what Windows stored.
- The task is the setting. No saved flag can be forged or go out of step.
- Turning the setting off removes the task, and so does the uninstaller, for every account.

**Accepted trade-off:** any program of the same user can open TweakHub elevated this way. It cannot send input to its window. That is why the setting is off by default.

**Known limit:** opened through the task, TweakHub does not see variables defined only for the user. User scripts still get the user's `PATH`.

## Confirmations

A question is skipped only when **Undo puts back exactly what was there a moment before**. TweakHub's backups hold the value from before its *first* change. If an older backup exists, restoring could go back further than the user expects, so the question stays.

### Replaced by Undo

| Action | Still asks when |
| --- | --- |
| Apply recommended tweaks | A tweak to apply, or the Windows Update mode, already has a backup |
| Optional services: Manual, Disabled, Restore original | The original was saved earlier and the service has been set back to automatic since |
| DNS preset | A DNS backup already exists, or the servers were typed by hand |
| Browser settings turned on | A setting already has a backup or a moderate risk, or the change installs an extension |
| Tweak check: restore the Windows default (Undo is in the row) | The repair runs a command, or an older backup exists |
| Devices: Re-enable all, Undo last disable | Never: Undo disables the same devices again |

### Removed, nothing to undo

- **Create Restore Point** only adds something. The explanation is now the button's tooltip.
- **"Done" messages** after applying or restoring a custom registry tweak and after creating, editing or deleting a user script: the row or list already shows the result. Errors still appear.
- **Install** of a winget tool: the button is the request, and Uninstall removes it. A driver tool still asks whether to open it afterwards.
- **Restore selected tweak** in the history window is itself an undo and still checks for conflicts first.
- **Playbooks:** the restore-point question is a checkbox in the review, on by default when several steps run. The message saying that it was created is gone. If it cannot be created, TweakHub still asks before going on.

### Kept

| Group | Actions |
| --- | --- |
| Deletions | Scripts, tools, playbooks, startup entries, driver packages, disconnected devices, app removal, cleanup |
| Hard to reverse or risky | Restore all changes, policy reset, interrupt settings, outbound firewall, security fixes, CompactOS, Defender offline scan, power-plan changes left unsaved, built-in maintenance scripts, Tron |
| Can cut something off | Disabling devices, disabling Windows Update, disabling or removing browser extensions |
| Code from elsewhere | Imported profiles and playbooks, updates, WinUtil and other third-party scripts (approved by SHA-256) |
| User scripts run as administrator | An approval stored where the user can write could be forged by any program, so the question stays |
| Real choices | One elevated restart or one prompt per step, browser restart, previews such as Advertising privacy and Gaming setup |

The hash-checked wrapper for elevated scripts is unchanged. Tron, WinUtil and interactive scripts keep their visible window.

## Manual test

Automated tests cover the decisions, the task definition (validated by Task Scheduler, not registered), its permissions, the environment and the second-copy signal. These need a person, on an installed copy:

1. Setting off, administrator account: one UAC prompt, then TweakHub is elevated. Decline it: TweakHub opens and asks per operation.
2. Settings → Administrator rights: turn on **Open without the UAC prompt**. In Task Scheduler, `TweakHub_Launch_<SID>` exists and runs as SYSTEM. Close TweakHub and open it: no prompt, and Task Manager shows it elevated under your account.
3. With TweakHub open and minimized, click its icon again: the same window comes forward.
4. Disable the task in Task Scheduler and open TweakHub: the UAC prompt appears.
5. Set the user variable `DOTNET_STARTUP_HOOKS` to a DLL that does not exist and start the task from Task Scheduler: TweakHub still opens. Remove the variable.
6. From a TweakHub opened without administrator rights, run a playbook with two administrator steps and choose the restart: it runs once, with the restore-point choice from the review.
7. Turn the setting off: the task is gone. Turn it on, install the same version over it: the setting is still on. Uninstall: the task is gone.
8. Portable copy and standard user: the setting is unavailable and says why.
9. Apply recommended tweaks on a virtual machine, then **Undo**: every value is back. Repeat for one service, a DNS preset, a browser setting and **Re-enable all**.
10. `TweakHub.exe --preview-playbook` with redirected output prints the report without a prompt.

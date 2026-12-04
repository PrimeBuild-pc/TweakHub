# Browser hardening (Security section)

Goal: set up Chromium browsers for privacy from the Security page: recommended extensions in one click and curated settings, every change previewed, backed up and reversible.

## What the research settled (2026-12-04)

- **Extensions go through `ExtensionInstallForcelist`.** On a Windows PC that is not joined to a domain, Chrome only force-installs extensions hosted on the Chrome Web Store ([Google](https://support.google.com/chrome/a/answer/7532015)). CRX files from GitHub releases are off-store, so they would be ignored. **Edge on an unmanaged PC only accepts Edge Add-ons** (verified in the VM, 2026-12-04: Chrome Web Store ids show `[BLOCKED]` and "Invalid extension ID" in edge://policy), so Edge uses each extension's Edge Add-ons id with `https://edge.microsoft.com/extensionwebstorebase/v1/crx`. Vivaldi reads the same policies from `HKLM\SOFTWARE\Policies\Vivaldi` (Vivaldi forum, check at `vivaldi://policy`).
- `ExtensionInstallForcelist` is a key of numbered `REG_SZ` values (`<id>;<update url>`). TweakHub adds one value per extension in the first free slot, through `RegistryService.ApplyValuesWithBackupAsync`, so the slot is backed up as "did not exist" and **Remove** deletes it with `RestoreValuesAsync`. Entries written by someone else are reported and never touched.
- A force-installed extension cannot be disabled in the browser and the browser shows "Managed by your organization". The confirm dialog says so. A **Store page** button opens the Chrome Web Store page in that browser instead, for people who want a normal install.
- **Manifest V2 is gone from Chromium.** Chrome stopped running MV2 in version 138 and the Web Store removed MV2 listings in 2026; Edge is retiring MV2 by the end of 2026. So the list is **uBlock Origin Lite** (MV3; Chrome Web Store `ddkjiahejlhfcafbddmgiahcphecmpfh`, Edge Add-ons `cimighlppcgcoapaliogpjjdehbnofhn`) and **Privacy Badger** (MV3; `pkehgijcmpdhfbdbbnkijodmdjhbjlgp`, Edge `mkejgcgkdlddbggjhhflekkondicpnop`). uBlock Origin, ClearURLs and Decentraleyes are MV2 and are left out on Chromium; the page says why.
- **ungoogled-chromium / Chromium** cannot reach the Web Store updater, so the forcelist does nothing there. The page only offers the extension's project page for a manual install. Settings policies still apply through `HKLM\SOFTWARE\Policies\Chromium`.
- **No `Local State` edits.** chrome://flags live in each install's `Local State` JSON, are unsupported from outside, change name or disappear between versions, and Chrome rewrites the file on exit. Every flag worth setting for privacy has a managed policy, so only policies are used.

## Settings: extend the existing policy tweaks

All in `Services/TweakService.cs`, shown in Tweaks → Browsers and in the new Security tab:

- `browser_privacy_policies`: add Vivaldi and Chromium keys, URL data collection, Domain Reliability and cloud spell check off; Edge recommendations off.
- `browser_no_background`: add Vivaldi and Chromium, and Memory Saver (`HighEfficiencyModeEnabled`) for Chrome, Brave and Vivaldi.
- New `browser_security_policies` (risk 2): DNS over HTTPS `automatic`, HTTPS upgrades, password leak detection, block extensions side-loaded by other programs (`BlockExternalExtensions`), Edge typosquatting checker.

Values added to a tweak after it was applied are skipped on restore (existing behaviour in `TweakService.ApplyCore`), so extending the arrays is safe for people who applied 1.10.0.

## Code

- `Services/BrowserHardeningService.cs`: browser detection by known install paths, extension catalogue, forcelist slot logic, install/remove.
- `Views/BrowserHardeningView`: new Security tab: detected browsers, extensions per browser (Install / Remove / Store page), the three policy tweaks with preview, apply and restore.
- Strings in `Security` and `Tweaks` resx, all seven languages. Tests in `TweakHub.Tests/BrowserHardeningServiceTests.cs` and `TweakCatalogueTests`.

## Verified in the VM (NeuroTune-W11, 2026-12-04)

Chrome 159, Edge 154, Brave, Vivaldi and ungoogled-chromium installed with winget; every step driven through the TweakHub UI with UAC.

- Install writes the next free slot; Chrome, Brave and Vivaldi installed both extensions at their next start. Edge rejected Chrome Web Store ids on an unmanaged PC, so Edge now uses Edge Add-ons ids; after that change Edge installed both.
- Remove deletes only TweakHub's slot and the browser uninstalls the extension at its next start (checked in Chrome and Edge).
- The policy pages showed what the browsers ignore on an unmanaged PC, and those values were dropped: `SafeBrowsingExtendedReportingEnabled` (unknown), the `PrivacySandbox*` policies (deprecated), `MetricsReportingEnabled` in Vivaldi and Chromium (blocked), Edge `SmartScreenEnabled`/`SmartScreenPuaEnabled` (blocked). Chrome also blocks `MetricsReportingEnabled`, but that value shipped in 1.10.0 and stays so it can still be restored.
- Apply and Restore original on the three policy tweaks write and then remove every value.

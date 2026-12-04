# Browser hardening (Security section)

Goal: set up Chromium browsers for privacy from the Security page: recommended extensions in one click and curated settings, every change previewed, backed up and reversible.

## What the research settled (2026-12-04)

- **Extensions go through `ExtensionInstallForcelist`.** On a Windows PC that is not joined to a domain, Chrome only force-installs extensions hosted on the Chrome Web Store ([Google](https://support.google.com/chrome/a/answer/7532015)). CRX files from GitHub releases are off-store, so they would be ignored. Edge accepts Chrome Web Store ids with the `https://clients2.google.com/service/update2/crx` update URL ([Microsoft](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-manage-extensions-policies)). Vivaldi reads the same policies from `HKLM\SOFTWARE\Policies\Vivaldi` (Vivaldi forum, check at `vivaldi://policy`).
- `ExtensionInstallForcelist` is a key of numbered `REG_SZ` values (`<id>;<update url>`). TweakHub adds one value per extension in the first free slot, through `RegistryService.ApplyValuesWithBackupAsync`, so the slot is backed up as "did not exist" and **Remove** deletes it with `RestoreValuesAsync`. Entries written by someone else are reported and never touched.
- A force-installed extension cannot be disabled in the browser and the browser shows "Managed by your organization". The confirm dialog says so. A **Store page** button opens the Chrome Web Store page in that browser instead, for people who want a normal install.
- **Manifest V2 is gone from Chromium.** Chrome stopped running MV2 in version 138 and the Web Store removed MV2 listings in 2026; Edge is retiring MV2 by the end of 2026. So the list is **uBlock Origin Lite** (MV3, `ddkjiahejlhfcafbddmgiahcphecmpfh`) and **Privacy Badger** (MV3, `pkehgijcmpdhfbdbbnkijodmdjhbjlgp`). uBlock Origin, ClearURLs and Decentraleyes are MV2 and are left out on Chromium; the page says why.
- **ungoogled-chromium / Chromium** cannot reach the Web Store updater, so the forcelist does nothing there. The page only offers the extension's project page for a manual install. Settings policies still apply through `HKLM\SOFTWARE\Policies\Chromium`.
- **No `Local State` edits.** chrome://flags live in each install's `Local State` JSON, are unsupported from outside, change name or disappear between versions, and Chrome rewrites the file on exit. Every flag worth setting for privacy has a managed policy, so only policies are used.

## Settings: extend the existing policy tweaks

All in `Services/TweakService.cs`, shown in Tweaks → Browsers and in the new Security tab:

- `browser_privacy_policies`: add Vivaldi and Chromium keys, Privacy Sandbox (topics, site-suggested ads, ad measurement, prompt) off, Domain Reliability and Safe Browsing extended reporting off, cloud spell check off; Edge recommendations off.
- `browser_no_background`: add Vivaldi and Chromium, and Memory Saver (`HighEfficiencyModeEnabled`) for Chrome, Brave and Vivaldi.
- New `browser_security_policies` (risk 2): DNS over HTTPS `automatic`, HTTPS upgrades, password leak detection, block extensions side-loaded by other programs (`BlockExternalExtensions`), Edge SmartScreen + PUA + typosquatting checker.

Values added to a tweak after it was applied are skipped on restore (existing behaviour in `TweakService.ApplyCore`), so extending the arrays is safe for people who applied 1.10.0.

## Code

- `Services/BrowserHardeningService.cs`: browser detection by known install paths, extension catalogue, forcelist slot logic, install/remove.
- `Views/BrowserHardeningView`: new Security tab: detected browsers, extensions per browser (Install / Remove / Store page), the three policy tweaks with preview, apply and restore.
- Strings in `Security` and `Tweaks` resx, all seven languages. Tests in `TweakHub.Tests/BrowserHardeningServiceTests.cs` and `TweakCatalogueTests`.

## To verify in the VM

Force install of both extensions in Chrome, Edge, Brave and Vivaldi; Remove deletes only TweakHub's slot; `vivaldi://policy` shows the policies.

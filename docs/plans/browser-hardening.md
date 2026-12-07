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

## Single settings and presets (2026-12-07)

- `Resources/BrowserSettings.json` holds 39 settings (privacy, AI, performance, security), each with a switch in the Browsers tab, plus three presets (Privacy, Performance, Security). Sources: Chromium `policy_definitions` and `flag-metadata.json`, Microsoft Learn Edge policy pages, `brave-core` policy definitions, firefox-admin-docs.mozilla.org.
- Policies go through `RegistryService.ApplyValuesWithBackupAsync` in one elevated write; restore puts back only values TweakHub backed up. Backups are per value, so the 1.10/1.11 groups and the single settings recognise each other's writes and either can restore them. The old groups are shown only while one of them has a backup.
- Flags: only `enable-parallel-downloading` and `strict-origin-isolation`, the two useful flags with `expiry_milestone: -1`. TweakHub writes `<flag>@1` into `browser.enabled_labs_experiments` of each browser's `Local State`, only with the browser closed, and saves the flag's previous entry in `browser-flags.json` (undo data) so restore puts back exactly that.
- My preset (starred settings and recommended extensions; **Save selection** adds what is already on) is saved in `browser-settings.json` and exported with the profile (format 3; format 1 and 2 profiles still import). **Apply** turns it all on in one elevated write, also after an import.
- Installed extensions are tiles. **Disable** writes `ExtensionInstallBlocklist` (with backup); **Uninstall** removes what TweakHub force-installed, otherwise it sends you to the store page or the extensions page.
- Chrome ignores `chrome://` addresses passed on the command line (checked with Chrome on 2026-12-08), so the page buttons copy the address to paste.
- Left out: Chrome/Vivaldi/Chromium `MetricsReportingEnabled` and Edge SmartScreen (refused on unmanaged PCs), deprecated or obsolete policies (`PrivacySandbox*`, `PromotionalTabsEnabled`, Autofill*, Lens*, `HistorySearchSettings`, Edge `EfficiencyMode*`, Collections, Follow, `AutomaticHttpsDefault`), cloud-only policies, `CopilotPageContext` (Entra ID only), Do Not Track, policies whose default is already the best value, GPU flags, and every flag that expires.

Verified in the VM on 2026-12-07 with Chrome 158.0.8127.108, Edge 154.0.4258.62, Brave 1.100.62 (Chromium 158), Vivaldi 8.3.4191.52, ungoogled-chromium 157.0.8103.78 and Firefox 161.0.1: every value showed **OK** in chrome://policy (30 Chrome, 29 Edge, 27 Brave, 19 Vivaldi, 18 Chromium) and active in Firefox about:policies (11, no errors); chrome://version listed `--enable-features=ParallelDownloading,StrictOriginIsolation` in all five Chromium browsers and the flags survived a browser run. Restore all removed every value and flag; Firefox reported the policy service inactive afterwards.

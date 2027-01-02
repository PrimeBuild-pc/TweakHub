using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using TweakHub.Localization;
using TweakHub.Models;

namespace TweakHub.Services;

public sealed class ShortcutService
{
    public static ShortcutService Instance { get; } = new();

    public ObservableCollection<SystemShortcut> SystemShortcuts { get; } = new();
    public ObservableCollection<ExternalTool> ExternalTools { get; } = new();

    private ShortcutService() { }

    public void Initialize()
    {
        LoadSystemShortcuts();
        LoadExternalTools();
    }

    internal void LoadSystemShortcuts()
    {
        SystemShortcuts.Clear();
        foreach (var shortcut in new[]
        {
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameDeviceManager"), Description = L.Get("Tools:DescriptionManageHardwareDevicesAndDrivers"), Command = "devmgmt.msc", Glyph = "\uE772", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameSystemInformation"), Description = L.Get("Tools:DescriptionViewDetailedSystemInformation"), Command = "msinfo32", Glyph = "\uE946", Category = "System Information" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameRegistryEditor"), Description = L.Get("Tools:DescriptionEditTheWindowsRegistry"), Command = "regedit", Glyph = "\uE8FD", Category = "Advanced Tools" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameServices"), Description = L.Get("Tools:DescriptionManageWindowsServices"), Command = "services.msc", Glyph = "\uE713", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameEventViewer"), Description = L.Get("Tools:DescriptionReviewWindowsSystemAndApplicationEvents"), Command = "eventvwr.msc", Glyph = "\uE9D9", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameDiskManagement"), Description = L.Get("Tools:DescriptionManageDisksPartitionsAndDriveLetters"), Command = "diskmgmt.msc", Glyph = "\uE958", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameTaskManager"), Description = L.Get("Tools:DescriptionMonitorProcessesAndPerformance"), Command = "taskmgr", Glyph = "\uE9D2", Category = "Performance" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameResourceMonitor"), Description = L.Get("Tools:DescriptionInspectDetailedResourceUsage"), Command = "resmon", Glyph = "\uE9F9", Category = "Performance" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNamePowerOptions"), Description = L.Get("Tools:DescriptionConfigurePowerAndSleepSettings"), Command = "powercfg.cpl", Glyph = "\uE7E8", Category = "Power Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameNetworkConnections"), Description = L.Get("Tools:DescriptionManageNetworkAdapters"), Command = "ncpa.cpl", Glyph = "\uE839", Category = "Network" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameSoundSettings"), Description = L.Get("Tools:DescriptionConfigureAudioDevices"), Command = "mmsys.cpl", Glyph = "\uE767", Category = "Audio" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameDisplaySettings"), Description = L.Get("Tools:DescriptionConfigureDisplays"), Command = "ms-settings:display", Glyph = "\uE7F4", Category = "Display" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameWindowsFeatures"), Description = L.Get("Tools:DescriptionEnableOrDisableWindowsFeatures"), Command = "optionalfeatures", Glyph = "\uE74C", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameDiskCleanup"), Description = L.Get("Tools:DescriptionFreeDiskSpaceWithTheWindowsUtility"), Command = "cleanmgr", Glyph = "\uE74D", Category = "Maintenance" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameGroupPolicyEditor"), Description = L.Get("Tools:DescriptionEditLocalWindowsGroupPoliciesProAnd"), Command = "gpedit.msc", Glyph = "\uE8A5", Category = "Advanced Tools" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameTaskScheduler"), Description = L.Get("Tools:DescriptionCreateAndManageScheduledTasks"), Command = "taskschd.msc", Glyph = "\uE787", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameComputerManagement"), Description = L.Get("Tools:DescriptionOpenComputerManagementConsole"), Command = "compmgmt.msc", Glyph = "\uE770", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNamePerformanceMonitor"), Description = L.Get("Tools:DescriptionRecordAndInspectPerformanceCounters"), Command = "perfmon.msc", Glyph = "\uE999", Category = "Performance" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameReliabilityMonitor"), Description = L.Get("Tools:DescriptionReviewApplicationAndSystemReliabilityHistory"), Command = "perfmon.exe", Glyph = "\uE81C", Arguments = "/rel", Category = "Performance" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameAdvancedFirewall"), Description = L.Get("Tools:DescriptionManageAdvancedWindowsFirewallRules"), Command = "wf.msc", Glyph = "\uE83D", Category = "Advanced Tools" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameLocalSecurityPolicy"), Description = L.Get("Tools:DescriptionManageLocalSecurityPolicies"), Command = "secpol.msc", Glyph = "\uEA18", Category = "Advanced Tools" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameLocalUsersAndGroups"), Description = L.Get("Tools:DescriptionManageLocalUsersAndGroups"), Command = "lusrmgr.msc", Glyph = "\uE716", Category = "System Management" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameUserCertificates"), Description = L.Get("Tools:DescriptionManageCurrentUserCertificates"), Command = "certmgr.msc", Glyph = "\uEB95", Category = "Advanced Tools" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameComputerCertificates"), Description = L.Get("Tools:DescriptionManageLocalComputerCertificates"), Command = "certlm.msc", Glyph = "\uEBB7", Category = "Advanced Tools" },
            new SystemShortcut { Name = L.Get("Tools:ShortcutNameIndexingOptions"), Description = L.Get("Tools:DescriptionConfigureWindowsSearchIndexing"), Command = "control.exe", Glyph = "\uE721", Arguments = "/name Microsoft.IndexingOptions", Category = "System Management" }
        }) SystemShortcuts.Add(shortcut);
    }

    internal void LoadExternalTools()
    {
        ExternalTools.Clear();
        foreach (var tool in new[]
        {
            // System utilities
            new ExternalTool { Name = "Sparkle", Description = L.Get("Tools:DescriptionSparkle"), Category = "System Utilities", DownloadUrl = "https://github.com/thedogecraft/sparkle" },
            new ExternalTool { Name = "PowerToys", Description = L.Get("Tools:DescriptionOfficialMicrosoftUtilitiesForWindowsPowerUsers"), Category = "System Utilities", WingetId = "Microsoft.PowerToys" },
            new ExternalTool { Name = "Flow Launcher", Description = L.Get("Tools:DescriptionOpenSourceQuickLauncherForAppsFiles"), Category = "System Utilities", WingetId = "Flow-Launcher.Flow-Launcher" },
            new ExternalTool { Name = "FancyWM", Description = L.Get("Tools:DescriptionDynamicTilingWindowManagerForWindows"), Category = "System Utilities", DownloadUrl = "https://github.com/FancyWM/fancywm" },
            new ExternalTool { Name = "Autoruns", Description = L.Get("Tools:DescriptionInspectAndManageEveryWindowsStartupLocation"), Category = "System Utilities", WingetId = "Microsoft.Sysinternals.Autoruns" },
            new ExternalTool { Name = "Bulk Crap Uninstaller", Description = L.Get("Tools:DescriptionOpenSourceBulkApplicationUninstaller"), Category = "System Utilities", WingetId = "Klocman.BulkCrapUninstaller" },
            new ExternalTool { Name = "Cleanmgr+", Description = L.Get("Tools:DescriptionExtendedReplacementForTheClassicWindowsDisk"), Category = "System Utilities", DownloadUrl = "https://github.com/builtbybel/CleanmgrPlus" },
            new ExternalTool { Name = "Device Cleanup Tool", Description = L.Get("Tools:DescriptionRemoveRecordsForNonPresentDevicesOpens"), Category = "System Utilities", DownloadUrl = "https://www.majorgeeks.com/files/details/device_cleanup_tool.html" },
            new ExternalTool { Name = "DISM++", Description = L.Get("Tools:DescriptionGraphicalWindowsImageServicingAndCleanupUtility"), Category = "System Utilities", WingetId = "ChuyuTeam.DISM++" },
            new ExternalTool { Name = "Driver Store Explorer", Description = L.Get("Tools:DescriptionInspectAndRemovePackagesFromTheWindows"), Category = "System Utilities", WingetId = "lostindark.DriverStoreExplorer" },
            new ExternalTool { Name = "Driver Booster Free", Description = L.Get("Tools:DescriptionDriverBoosterFree"), Category = "System Utilities", DownloadUrl = "https://www.iobit.com/en/driver-booster.php" },
            new ExternalTool { Name = "Snappy Driver Installer Origin", Description = L.Get("Tools:DescriptionOpenSourceOfflineDriverInstallerAndIndex"), Category = "System Utilities", WingetId = "GlennDelahoy.SnappyDriverInstallerOrigin" },
            new ExternalTool { Name = "UniGetUI", Description = L.Get("Tools:DescriptionGraphicalInterfaceForWinGetAndOtherPackage"), Category = "System Utilities", WingetId = "Devolutions.UniGetUI" },
            new ExternalTool { Name = "ViVeTool GUI", Description = L.Get("Tools:DescriptionGraphicalInterfaceForWindowsFeatureConfigurationIDs"), Category = "System Utilities", WingetId = "PeterStrick.ViVeTool-GUI" },
            new ExternalTool { Name = "Winaero Tweaker", Description = L.Get("Tools:DescriptionWinaeroTweaker"), Category = "System Utilities", DownloadUrl = "https://winaero.com/winaero-tweaker/" },
            new ExternalTool { Name = "Winhance", Description = L.Get("Tools:DescriptionConfigureAndCustomizeWindowsFromATransparent"), Category = "System Utilities", WingetId = "memstechtips.Winhance" },
            new ExternalTool { Name = "Optimizer", Description = L.Get("Tools:DescriptionOptimizer"), Category = "System Utilities", DownloadUrl = "https://github.com/hellzerg/optimizer/releases/latest" },
            new ExternalTool { Name = "optimizerDuck", Description = L.Get("Tools:DescriptionOptimizerDuck"), Category = "System Utilities", DownloadUrl = "https://github.com/itsfatduck/optimizerDuck/releases/latest" },
            new ExternalTool { Name = "Platinum Optimizer", Description = L.Get("Tools:DescriptionPlatinumOptimizer"), Category = "System Utilities", DownloadUrl = "https://github.com/beltraminoalessio/platinum-optimizer/releases/latest" },
            new ExternalTool { Name = "Wintoys", Description = L.Get("Tools:DescriptionWindowsMaintenanceAndCustomizationDashboardFromMicrosoft"), Category = "System Utilities", DownloadUrl = "https://apps.microsoft.com/detail/9P8LTPGCBZXD" },
            new ExternalTool { Name = "WinUtil", Description = L.Get("Tools:DescriptionChrisTitusTechWindowsUtilityOpensThe"), Category = "System Utilities", DownloadUrl = "https://github.com/ChrisTitusTech/winutil" },
            new ExternalTool { Name = "ZapTweaks", Description = L.Get("Tools:DescriptionConfigureAndCustomizeWindowsFromATransparent"), Category = "System Utilities", DownloadUrl = "https://github.com/PrimeBuild-pc/ZapTweaks" },
            new ExternalTool { Name = "ShareX", Description = L.Get("Tools:DescriptionCaptureAnnotateAndShareScreenshots"), Category = "System Utilities", WingetId = "ShareX.ShareX" },
            new ExternalTool { Name = "AME Wizard", Description = L.Get("Tools:DescriptionConfigureAndCustomizeWindowsFromATransparent"), Category = "System Utilities", DownloadUrl = "https://amelabs.net/" },
            new ExternalTool { Name = "Everything", Description = L.Get("Tools:DescriptionFastLocalFileAndFolderSearch"), Category = "System Utilities", WingetId = "voidtools.Everything" },
            new ExternalTool { Name = "rustyfiles", Description = L.Get("Tools:DescriptionRustyfiles"), Category = "System Utilities", DownloadUrl = "https://github.com/gelenmedya/rustyfiles/releases" },
            new ExternalTool { Name = "WizTree", Description = L.Get("Tools:DescriptionFastVisualDiskSpaceAnalyzer"), Category = "System Utilities", WingetId = "AntibodySoftware.WizTree" },
            new ExternalTool { Name = "TreeSize Free", Description = L.Get("Tools:DescriptionTreeSizeFree"), Category = "System Utilities", WingetId = "JAMSoftware.TreeSize.Free" },
            new ExternalTool { Name = "Revo Uninstaller", Description = L.Get("Tools:DescriptionRevoUninstaller"), Category = "System Utilities", WingetId = "RevoUninstaller.RevoUninstaller" },
            new ExternalTool { Name = "scrcpy", Description = L.Get("Tools:DescriptionScrcpy"), Category = "System Utilities", WingetId = "Genymobile.scrcpy" },
            new ExternalTool { Name = "NanaZip", Description = L.Get("Tools:DescriptionNanaZip"), Category = "System Utilities", WingetId = "M2Team.NanaZip" },
            new ExternalTool { Name = "7-Zip", Description = L.Get("Tools:Description7Zip"), Category = "System Utilities", WingetId = "7zip.7zip" },
            new ExternalTool { Name = "PeaZip", Description = L.Get("Tools:DescriptionPeaZip"), Category = "System Utilities", WingetId = "Giorgiotani.Peazip" },
            new ExternalTool { Name = "BleachBit", Description = L.Get("Tools:DescriptionBleachBit"), Category = "System Utilities", WingetId = "BleachBit.BleachBit" },
            new ExternalTool { Name = "Czkawka", Description = L.Get("Tools:DescriptionCzkawka"), Category = "System Utilities", WingetId = "qarmin.czkawka.gui" },
            new ExternalTool { Name = "EarTrumpet", Description = L.Get("Tools:DescriptionEarTrumpet"), Category = "System Utilities", WingetId = "File-New-Project.EarTrumpet" },
            new ExternalTool { Name = "Ditto", Description = L.Get("Tools:DescriptionDitto"), Category = "System Utilities", WingetId = "Ditto.Ditto" },
            new ExternalTool { Name = "QuickLook", Description = L.Get("Tools:DescriptionQuickLook"), Category = "System Utilities", WingetId = "QL-Win.QuickLook" },
            new ExternalTool { Name = "Flameshot", Description = L.Get("Tools:DescriptionFlameshot"), Category = "System Utilities", WingetId = "Flameshot.Flameshot" },
            new ExternalTool { Name = "Greenshot", Description = L.Get("Tools:DescriptionGreenshot"), Category = "System Utilities", WingetId = "Greenshot.Greenshot" },
            new ExternalTool { Name = "TranslucentTB", Description = L.Get("Tools:DescriptionTranslucentTB"), Category = "System Utilities", WingetId = "CharlesMilette.TranslucentTB" },
            new ExternalTool { Name = "Rainmeter", Description = L.Get("Tools:DescriptionRainmeter"), Category = "System Utilities", WingetId = "Rainmeter.Rainmeter" },
            new ExternalTool { Name = "AutoHotkey", Description = L.Get("Tools:DescriptionAutoHotkey"), Category = "System Utilities", WingetId = "AutoHotkey.AutoHotkey" },
            new ExternalTool { Name = "WinRust", Description = L.Get("Tools:DescriptionWinRust"), Category = "System Utilities", DownloadUrl = "https://github.com/HuhDept/WinRust/releases/latest" },
            new ExternalTool { Name = "Windhawk", Description = L.Get("Tools:DescriptionWindhawk"), Category = "System Utilities", WingetId = "RamenSoftware.Windhawk" },

            // Web browsers
            new ExternalTool { Name = "Mozilla Firefox", Description = L.Get("Tools:DescriptionFirefox"), Category = "Web Browsers", WingetId = "Mozilla.Firefox" },
            new ExternalTool { Name = "Brave", Description = L.Get("Tools:DescriptionBrave"), Category = "Web Browsers", WingetId = "Brave.Brave" },
            new ExternalTool { Name = "Google Chrome", Description = L.Get("Tools:DescriptionChrome"), Category = "Web Browsers", WingetId = "Google.Chrome" },
            new ExternalTool { Name = "Vivaldi", Description = L.Get("Tools:DescriptionVivaldi"), Category = "Web Browsers", WingetId = "Vivaldi.Vivaldi" },
            new ExternalTool { Name = "Opera", Description = L.Get("Tools:DescriptionOpera"), Category = "Web Browsers", WingetId = "Opera.Opera" },
            new ExternalTool { Name = "LibreWolf", Description = L.Get("Tools:DescriptionLibreWolf"), Category = "Web Browsers", WingetId = "LibreWolf.LibreWolf" },
            new ExternalTool { Name = "Mullvad Browser", Description = L.Get("Tools:DescriptionMullvadBrowser"), Category = "Web Browsers", WingetId = "MullvadVPN.MullvadBrowser" },
            new ExternalTool { Name = "Tor Browser", Description = L.Get("Tools:DescriptionTorBrowser"), Category = "Web Browsers", WingetId = "TorProject.TorBrowser" },
            new ExternalTool { Name = "Zen Browser", Description = L.Get("Tools:DescriptionZenBrowser"), Category = "Web Browsers", WingetId = "Zen-Team.Zen-Browser" },
            new ExternalTool { Name = "Floorp", Description = L.Get("Tools:DescriptionFloorp"), Category = "Web Browsers", WingetId = "Ablaze.Floorp" },
            new ExternalTool { Name = "Waterfox", Description = L.Get("Tools:DescriptionWaterfox"), Category = "Web Browsers", WingetId = "Waterfox.Waterfox" },
            new ExternalTool { Name = "Thorium", Description = L.Get("Tools:DescriptionThorium"), Category = "Web Browsers", WingetId = "Alex313031.Thorium" },

            // Documents and notes
            new ExternalTool { Name = "LibreOffice", Description = L.Get("Tools:DescriptionLibreOffice"), Category = "Documents & Notes", WingetId = "TheDocumentFoundation.LibreOffice" },
            new ExternalTool { Name = "ONLYOFFICE", Description = L.Get("Tools:DescriptionOnlyOffice"), Category = "Documents & Notes", WingetId = "ONLYOFFICE.DesktopEditors" },
            new ExternalTool { Name = "SumatraPDF", Description = L.Get("Tools:DescriptionSumatraPDF"), Category = "Documents & Notes", WingetId = "SumatraPDF.SumatraPDF" },
            new ExternalTool { Name = "PDFsam Basic", Description = L.Get("Tools:DescriptionPDFsam"), Category = "Documents & Notes", WingetId = "PDFsam.PDFsam" },
            new ExternalTool { Name = "NAPS2", Description = L.Get("Tools:DescriptionNAPS2"), Category = "Documents & Notes", WingetId = "Cyanfish.NAPS2" },
            new ExternalTool { Name = "Notepad++", Description = L.Get("Tools:DescriptionNotepadPlusPlus"), Category = "Documents & Notes", WingetId = "Notepad++.Notepad++" },
            new ExternalTool { Name = "VSCodium", Description = L.Get("Tools:DescriptionVSCodium"), Category = "Documents & Notes", WingetId = "VSCodium.VSCodium" },
            new ExternalTool { Name = "Joplin", Description = L.Get("Tools:DescriptionJoplin"), Category = "Documents & Notes", WingetId = "Joplin.Joplin" },
            new ExternalTool { Name = "Logseq", Description = L.Get("Tools:DescriptionLogseq"), Category = "Documents & Notes", WingetId = "Logseq.Logseq" },
            new ExternalTool { Name = "Obsidian", Description = L.Get("Tools:DescriptionObsidian"), Category = "Documents & Notes", WingetId = "Obsidian.Obsidian" },
            new ExternalTool { Name = "calibre", Description = L.Get("Tools:DescriptionCalibre"), Category = "Documents & Notes", WingetId = "calibre.calibre" },
            new ExternalTool { Name = "Mozilla Thunderbird", Description = L.Get("Tools:DescriptionThunderbird"), Category = "Documents & Notes", WingetId = "Mozilla.Thunderbird" },
            new ExternalTool { Name = "PDF24 Creator", Description = L.Get("Tools:DescriptionPDF24"), Category = "Documents & Notes", WingetId = "geeksoftwareGmbH.PDF24Creator" },

            // Multimedia and creation
            new ExternalTool { Name = "VLC media player", Description = L.Get("Tools:DescriptionVLC"), Category = "Multimedia & Creation", WingetId = "VideoLAN.VLC" },
            new ExternalTool { Name = "MPC-HC", Description = L.Get("Tools:DescriptionMpcHc"), Category = "Multimedia & Creation", WingetId = "clsid2.mpc-hc" },
            new ExternalTool { Name = "mpv", Description = L.Get("Tools:DescriptionMpv"), Category = "Multimedia & Creation", WingetId = "shinchiro.mpv" },
            new ExternalTool { Name = "mpv.net", Description = L.Get("Tools:DescriptionMpvNet"), Category = "Multimedia & Creation", WingetId = "mpv.net" },
            new ExternalTool { Name = "ImageGlass", Description = L.Get("Tools:DescriptionImageGlass"), Category = "Multimedia & Creation", WingetId = "DuongDieuPhap.ImageGlass" },
            new ExternalTool { Name = "nomacs", Description = L.Get("Tools:DescriptionNomacs"), Category = "Multimedia & Creation", WingetId = "nomacs.nomacs" },
            new ExternalTool { Name = "GIMP", Description = L.Get("Tools:DescriptionGIMP"), Category = "Multimedia & Creation", WingetId = "GIMP.GIMP.3" },
            new ExternalTool { Name = "Krita", Description = L.Get("Tools:DescriptionKrita"), Category = "Multimedia & Creation", WingetId = "KDE.Krita" },
            new ExternalTool { Name = "Inkscape", Description = L.Get("Tools:DescriptionInkscape"), Category = "Multimedia & Creation", WingetId = "Inkscape.Inkscape" },
            new ExternalTool { Name = "Paint.NET", Description = L.Get("Tools:DescriptionPaintNet"), Category = "Multimedia & Creation", WingetId = "dotPDN.PaintDotNet" },
            new ExternalTool { Name = "Audacity", Description = L.Get("Tools:DescriptionAudacity"), Category = "Multimedia & Creation", WingetId = "Audacity.Audacity" },
            new ExternalTool { Name = "Kdenlive", Description = L.Get("Tools:DescriptionKdenlive"), Category = "Multimedia & Creation", WingetId = "KDE.Kdenlive" },
            new ExternalTool { Name = "OBS Studio", Description = L.Get("Tools:DescriptionOBSStudio"), Category = "Multimedia & Creation", WingetId = "OBSProject.OBSStudio" },
            new ExternalTool { Name = "HandBrake", Description = L.Get("Tools:DescriptionHandBrake"), Category = "Multimedia & Creation", WingetId = "HandBrake.HandBrake" },
            new ExternalTool { Name = "foobar2000", Description = L.Get("Tools:DescriptionFoobar2000"), Category = "Multimedia & Creation", WingetId = "PeterPawlowski.foobar2000" },
            new ExternalTool { Name = "AIMP", Description = L.Get("Tools:DescriptionAIMP"), Category = "Multimedia & Creation", WingetId = "AIMP.AIMP" },

            // Communication
            new ExternalTool { Name = "Signal", Description = L.Get("Tools:DescriptionSignal"), Category = "Communication", WingetId = "OpenWhisperSystems.Signal" },
            new ExternalTool { Name = "Telegram Desktop", Description = L.Get("Tools:DescriptionTelegram"), Category = "Communication", WingetId = "Telegram.TelegramDesktop" },
            new ExternalTool { Name = "Discord", Description = L.Get("Tools:DescriptionDiscord"), Category = "Communication", WingetId = "Discord.Discord" },
            new ExternalTool { Name = "Vesktop", Description = L.Get("Tools:DescriptionVesktop"), Category = "Communication", WingetId = "Vencord.Vesktop" },
            new ExternalTool { Name = "Element", Description = L.Get("Tools:DescriptionElement"), Category = "Communication", WingetId = "Element.Element" },

            // Privacy and passwords
            new ExternalTool { Name = "KeePassXC", Description = L.Get("Tools:DescriptionKeePassXC"), Category = "Privacy & Passwords", WingetId = "KeePassXCTeam.KeePassXC" },
            new ExternalTool { Name = "Bitwarden", Description = L.Get("Tools:DescriptionBitwarden"), Category = "Privacy & Passwords", WingetId = "Bitwarden.Bitwarden" },
            new ExternalTool { Name = "Cryptomator", Description = L.Get("Tools:DescriptionCryptomator"), Category = "Privacy & Passwords", WingetId = "Cryptomator.Cryptomator" },
            new ExternalTool { Name = "VeraCrypt", Description = L.Get("Tools:DescriptionVeraCrypt"), Category = "Privacy & Passwords", WingetId = "IDRIX.VeraCrypt" },
            new ExternalTool { Name = "LocalSend", Description = L.Get("Tools:DescriptionLocalSend"), Category = "Privacy & Passwords", WingetId = "LocalSend.LocalSend" },
            new ExternalTool { Name = "Syncthing", Description = L.Get("Tools:DescriptionSyncthing"), Category = "Privacy & Passwords", WingetId = "Syncthing.Syncthing" },
            new ExternalTool { Name = "WireGuard", Description = L.Get("Tools:DescriptionWireGuard"), Category = "Privacy & Passwords", WingetId = "WireGuard.WireGuard" },
            new ExternalTool { Name = "Proton VPN", Description = L.Get("Tools:DescriptionProtonVPN"), Category = "Privacy & Passwords", WingetId = "Proton.ProtonVPN" },
            new ExternalTool { Name = "Portmaster", Description = L.Get("Tools:DescriptionPortmaster"), Category = "Privacy & Passwords", WingetId = "Safing.Portmaster" },
            new ExternalTool { Name = "Sandboxie-Plus", Description = L.Get("Tools:DescriptionSandboxiePlus"), Category = "Privacy & Passwords", WingetId = "Sandboxie.Plus" },

            // Game launchers
            new ExternalTool { Name = "Steam", Description = L.Get("Tools:DescriptionSteam"), Category = "Game Launchers", WingetId = "Valve.Steam" },
            new ExternalTool { Name = "Heroic Games Launcher", Description = L.Get("Tools:DescriptionHeroic"), Category = "Game Launchers", WingetId = "HeroicGamesLauncher.HeroicGamesLauncher" },
            new ExternalTool { Name = "Playnite", Description = L.Get("Tools:DescriptionPlaynite"), Category = "Game Launchers", WingetId = "Playnite.Playnite" },
            new ExternalTool { Name = "GOG Galaxy", Description = L.Get("Tools:DescriptionGOGGalaxy"), Category = "Game Launchers", WingetId = "GOG.Galaxy" },
            // WinGet only carries the legacy launcher.
            new ExternalTool { Name = "Epic Games Launcher", Description = L.Get("Tools:DescriptionEpicGames"), Category = "Game Launchers", DownloadUrl = "https://store.epicgames.com/download" },
            new ExternalTool { Name = "Prism Launcher", Description = L.Get("Tools:DescriptionPrismLauncher"), Category = "Game Launchers", WingetId = "PrismLauncher.PrismLauncher" },

            // CPU and memory
            new ExternalTool { Name = "CPU-Z", Description = L.Get("Tools:DescriptionCPUMemoryAndPlatformInformation"), Category = "CPU & Memory", WingetId = "CPUID.CPU-Z" },
            new ExternalTool { Name = "AMD Ryzen Master", Description = L.Get("Tools:DescriptionOfficialAMDRyzenMonitoringAndOverclockingUtility"), Category = "CPU & Memory", DownloadUrl = "https://www.amd.com/en/products/software/ryzen-master.html" },
            new ExternalTool { Name = "ZenTimings", Description = L.Get("Tools:DescriptionInspectAMDRyzenMemoryTimingsAndInfinity"), Category = "CPU & Memory", DownloadUrl = "https://zentimings.com/" },
            new ExternalTool { Name = "ThrottleStop", Description = L.Get("Tools:DescriptionMonitorAndTuneIntelCPUVoltageAndThrottling"), Category = "CPU & Memory", DownloadUrl = "https://www.techpowerup.com/download/techpowerup-throttlestop/" },
            new ExternalTool { Name = "DRAM Calculator for Ryzen", Description = L.Get("Tools:DescriptionInspectAMDRyzenMemoryTimingsAndInfinity"), Category = "CPU & Memory", DownloadUrl = "https://www.techpowerup.com/download/ryzen-dram-calculator/" },
            new ExternalTool { Name = "AMD Chipset Drivers", Description = L.Get("Tools:DescriptionOpenOfficialHardwareDriverDownloadPage"), Category = "CPU & Memory", DownloadUrl = "https://www.amd.com/en/support/download/drivers.html" },
            new ExternalTool { Name = "CPU Set Setter", Description = L.Get("Tools:DescriptionManageWindowsCPUSets"), Category = "CPU & Memory", DownloadUrl = "https://github.com/SimonvBez/CPUSetSetter" },
            new ExternalTool { Name = "ThreadPilot", Description = L.Get("Tools:DescriptionInspectAndManageCPUThreadAffinity"), Category = "CPU & Memory", WingetId = "PrimeBuild.ThreadPilot" },
            new ExternalTool { Name = "Process Lasso", Description = L.Get("Tools:DescriptionProcessPriorityAffinityAndResponsivenessControls"), Category = "CPU & Memory", WingetId = "BitSum.ProcessLasso" },
            new ExternalTool { Name = "ParkControl", Description = L.Get("Tools:DescriptionInspectAndConfigureCPUCoreParkingAnd"), Category = "CPU & Memory", WingetId = "BitSum.ParkControl" },
            new ExternalTool { Name = "CoreCycler", Description = L.Get("Tools:DescriptionCycleStressTestsAcrossIndividualCPUCores"), Category = "CPU & Memory", DownloadUrl = "https://github.com/sp00n/corecycler" },
            new ExternalTool { Name = "Ryzen SMU Debug Tool", Description = L.Get("Tools:DescriptionAdvancedAMDSMUMSRAndPowerTable"), Category = "CPU & Memory", DownloadUrl = "https://github.com/irusanov/SMUDebugTool" },
            new ExternalTool { Name = "Ryzen LoopFmax", Description = L.Get("Tools:DescriptionRyzenLoopFmax"), Category = "CPU & Memory", DownloadUrl = "https://skatterbencher.com/ryzen-loopfmax/" },
            new ExternalTool { Name = "Intel Application Optimization", Description = L.Get("Tools:DescriptionOfficialIntelAPOInterfaceForSupportedProcessors"), Category = "CPU & Memory", DownloadUrl = "https://www.intel.com/content/www/us/en/download/870620/intel-application-optimization-user-interface.html" },
            new ExternalTool { Name = "KGuiX", Description = L.Get("Tools:DescriptionAdvancedGraphicalLauncherForKarhuRAMTest"), Category = "CPU & Memory", DownloadUrl = "https://github.com/jjgraphix/KGuiX" },
            new ExternalTool { Name = "TestMem5", Description = L.Get("Tools:DescriptionCommunityMemoryStabilityTestDownloadsTheUser"), Category = "CPU & Memory", DownloadUrl = "https://github.com/CoolCmd/TestMem5/releases/download/v0.13.1/TestMem5.7z" },
            new ExternalTool { Name = "TMR (Test Memory R)", Description = L.Get("Tools:DescriptionTmr"), Category = "CPU & Memory", DownloadUrl = "https://github.com/jlpetz/Test-Memory-R/releases/latest" },
            new ExternalTool { Name = "Zeyh DRAM Tweaker", Description = L.Get("Tools:DescriptionZeyhDramTweaker"), Category = "CPU & Memory", DownloadUrl = "https://github.com/zeyhcrazy/ZeyhDramTweaker" },
            new ExternalTool { Name = "MemTest86", Description = L.Get("Tools:DescriptionBootableMemoryDiagnostics"), Category = "CPU & Memory", DownloadUrl = "https://www.memtest86.com/" },

            // Monitoring and diagnostics
            new ExternalTool { Name = "OpenBoardView", Description = L.Get("Tools:DescriptionOpenBoardView"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://github.com/OpenBoardView/OpenBoardView/releases/latest" },
            new ExternalTool { Name = "FlexBV Free", Description = L.Get("Tools:DescriptionFlexBVFree"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://pldaniels.com/flexbv6/releases/flexbv-free-6.0554-win64.zip", LinkActionKey = "Tools:DownloadFromPublisher" },
            new ExternalTool { Name = "HWiNFO", Description = L.Get("Tools:DescriptionDetailedHardwareInformationAndSensorMonitoring"), Category = "Monitoring & Diagnostics", WingetId = "REALiX.HWiNFO" },
            new ExternalTool { Name = "HWMonitor", Description = L.Get("Tools:DescriptionCPUIDHardwareTemperatureVoltageAndFanMonitoring"), Category = "Monitoring & Diagnostics", WingetId = "CPUID.HWMonitor" },
            new ExternalTool { Name = "LibreHardwareMonitor", Description = L.Get("Tools:DescriptionLibreHardwareMonitor"), Category = "Monitoring & Diagnostics", WingetId = "LibreHardwareMonitor.LibreHardwareMonitor" },
            new ExternalTool { Name = "RAMMap", Description = L.Get("Tools:DescriptionMicrosoftSysinternalsPhysicalMemoryAnalyzer"), Category = "Monitoring & Diagnostics", WingetId = "Microsoft.Sysinternals.RAMMap" },
            new ExternalTool { Name = "LatencyMon", Description = L.Get("Tools:DescriptionAnalyzeRealTimeAudioAndDPCLatency"), Category = "Monitoring & Diagnostics", WingetId = "Resplendence.LatencyMon" },
            new ExternalTool { Name = "Fan Control", Description = L.Get("Tools:DescriptionOpenSourceFanCurveAndSensorControl"), Category = "Monitoring & Diagnostics", WingetId = "Rem0o.FanControl" },
            new ExternalTool { Name = "PresentMon", Description = L.Get("Tools:DescriptionIntelFramePresentationAndPerformanceMonitoring"), Category = "Monitoring & Diagnostics", WingetId = "Intel.PresentMon" },
            new ExternalTool { Name = "Stuttometer", Description = L.Get("Tools:DescriptionStuttometer"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://github.com/xdr0p/stuttometer/releases/latest", LinkActionKey = "Tools:DownloadFromPublisher" },
            new ExternalTool { Name = "GPUView", Description = L.Get("Tools:DescriptionMicrosoftGPUAndCPUPerformanceTraceVisualization"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://learn.microsoft.com/windows-hardware/drivers/display/using-gpuview" },
            // Vendor-internal tools without a redistribution licence: link to guides only, never to the files.
            new ExternalTool
            {
                Name = "NVIDIA MODS / MATS", Description = L.Get("Tools:DescriptionNvidiaModsMats"), Category = "Monitoring & Diagnostics", LinkActionKey = "Tools:OpenGuides",
                DownloadUrl = "https://repair.wiki/w/Nvidia_GPU_Memory_Testing_Guide",
                Guides =
                [
                    new("Repair Wiki: Nvidia GPU Memory Testing Guide", "https://repair.wiki/w/Nvidia_GPU_Memory_Testing_Guide"),
                    new("Repair Wiki: Nvidia Pascal (GTX 1000) GPU Diagnosing Guide", "https://repair.wiki/w/Nvidia_Pascal_(GTX_1000)_GPU_Diagnosing_Guide"),
                    new("Repair Wiki: Nvidia Turing (RTX 2000) GPU Diagnosing Guide", "https://repair.wiki/w/Nvidia_Turing_(RTX_2000)_GPU_Diagnosing_Guide"),
                    new("YouTube: Diagnosing memory corruption using MATS", "https://www.youtube.com/watch?v=vP9ja6OYLAY"),
                    new("Reddit r/GPURepair: GPU memory write errors", "https://www.reddit.com/r/GPURepair/comments/1f5hpec/help_needed_gpu_memory_write_errors_detected_by/"),
                    new("RupZ: Graphics Card VRAM Chip Replacement Procedure", "https://rupz.me/electronics/graphics-card-vram-chip-replacement-procedure/")
                ]
            },
            new ExternalTool
            {
                Name = "AMD TServer / AGT", Description = L.Get("Tools:DescriptionAmdTserverAgt"), Category = "Monitoring & Diagnostics", LinkActionKey = "Tools:OpenGuides",
                DownloadUrl = "https://repair.wiki/w/AMD_GPU_Memory_Testing_Guide",
                Guides =
                [
                    new("Repair Wiki: AMD GPU Memory Testing Guide", "https://repair.wiki/w/AMD_GPU_Memory_Testing_Guide"),
                    new("Repair Wiki: AMD Polaris (RX 400/500) GPU Diagnosing Guide", "https://repair.wiki/w/AMD_Polaris_(RX_400/500)_GPU_Diagnosing_Guide"),
                    new("Repair Wiki: AMD Navi (RX 5000) GPU Diagnosing Guide", "https://repair.wiki/w/AMD_Navi_(RX_5000_series)_GPU_Diagnosing_Guide"),
                    new("YouTube: TServer, RX 560 (Español)", "https://www.youtube.com/watch?v=rmkeBmspX5Q"),
                    new("YouTube: TServer (Русский)", "https://www.youtube.com/watch?v=VoZOqfU7Qtw"),
                    new("RupZ: Graphics Card VRAM Chip Replacement Procedure", "https://rupz.me/electronics/graphics-card-vram-chip-replacement-procedure/")
                ]
            },
            new ExternalTool { Name = "PeStudio", Description = L.Get("Tools:DescriptionStaticInspectionOfWindowsExecutablesWithoutRunning"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://www.winitor.com/download" },
            new ExternalTool { Name = "Argus", Description = L.Get("Tools:DescriptionArgus"), Category = "Monitoring & Diagnostics", WingetId = "Ray-lea.Argus" },
            new ExternalTool { Name = "Process Explorer", Description = L.Get("Tools:DescriptionSysinternalsProcessHandleAndDLLDiagnostics"), Category = "Monitoring & Diagnostics", WingetId = "Microsoft.Sysinternals.ProcessExplorer" },
            new ExternalTool { Name = "Process Monitor", Description = L.Get("Tools:DescriptionRealTimeFilesystemRegistryAndProcessTracing"), Category = "Monitoring & Diagnostics", WingetId = "Microsoft.Sysinternals.ProcessMonitor" },
            new ExternalTool { Name = "Windows Performance Toolkit (WPR, WPA & Xperf)", Description = L.Get("Tools:DescriptionAdvancedETWRecordingAndAnalysisWithWPR"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://learn.microsoft.com/windows-hardware/get-started/adk-install" },
            new ExternalTool { Name = "NVIDIA FrameView", Description = L.Get("Tools:DescriptionFrameRateFrameTimePowerAndPerformance"), Category = "Monitoring & Diagnostics", WingetId = "Nvidia.FrameView" },
            new ExternalTool { Name = "GPU Shark 2", Description = L.Get("Tools:DescriptionLightweightDetailedGPUMonitoringFromGeeks3D"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://www.geeks3d.com/gpushark/" },
            new ExternalTool { Name = "NVIDIA Nsight Systems", Description = L.Get("Tools:DescriptionAdvancedCPUAndGPUWorkloadProfilingAnd"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://developer.nvidia.com/nsight-systems" },
            new ExternalTool { Name = "AMD Radeon GPU Profiler", Description = L.Get("Tools:DescriptionLowLevelRadeonGPUPerformanceAndWorkload"), Category = "Monitoring & Diagnostics", DownloadUrl = "https://gpuopen.com/rgp/" },

            // GPU and display
            new ExternalTool { Name = "mVolt", Description = L.Get("Tools:DescriptionMVolt"), Category = "GPU & Display", DownloadUrl = "https://github.com/b00nz/mVolt" },
            new ExternalTool { Name = "NVIDIA VBIOS Vix Editor", Description = L.Get("Tools:DescriptionVixEditor"), Category = "GPU & Display", DownloadUrl = "https://github.com/Panchovix/nvidia-vbios-vix-editor" },
            new ExternalTool { Name = "GPU-Z", Description = L.Get("Tools:DescriptionGPUInformationSensorsAndValidation"), Category = "GPU & Display", WingetId = "TechPowerUp.GPU-Z" },
            new ExternalTool { Name = "MSI Afterburner", Description = L.Get("Tools:DescriptionGPUMonitoringFanCurvesAndOverclockingControls"), Category = "GPU & Display", WingetId = "Guru3D.Afterburner" },
            new ExternalTool { Name = "RivaTuner Statistics Server", Description = L.Get("Tools:DescriptionFrameRateLimitingAndInGamePerformance"), Category = "GPU & Display", WingetId = "Guru3D.RTSS" },
            new ExternalTool { Name = "MoreClockTool 2", Description = L.Get("Tools:DescriptionPaidAMDGPUTuningUtilityFromMicrosoft"), Category = "GPU & Display", DownloadUrl = "https://apps.microsoft.com/detail/9N08X8C1QDQP" },
            new ExternalTool { Name = "MoreClockTool (Free)", Description = L.Get("Tools:DescriptionLegacyFreeAMDGPUTuningUtilityFrom"), Category = "GPU & Display", DownloadUrl = "https://www.igorslab.de/en/download-area-new-version-of-morepowertool-mpt-and-final-release-of-redbioseditor-rbe/" },
            new ExternalTool { Name = "MorePowerTool", Description = L.Get("Tools:DescriptionAdvancedAMDRadeonPowerLimitEditor"), Category = "GPU & Display", DownloadUrl = "https://www.igorslab.de/en/morepowertool-mpt-beta-program-new-features-the-community-tests/" },
            new ExternalTool { Name = "RadeonTuner", Description = L.Get("Tools:DescriptionLightweightOpenSourceAMDRadeonTuningInterface"), Category = "GPU & Display", DownloadUrl = "https://github.com/dumbie/RadeonTuner" },
            new ExternalTool { Name = "Radeon Software Slimmer", Description = L.Get("Tools:DescriptionRadeonSoftwareSlimmer"), Category = "GPU & Display", DownloadUrl = "https://github.com/GSDragoon/RadeonSoftwareSlimmer/releases/latest" },
            new ExternalTool { Name = "NVIDIA Drivers", Description = L.Get("Tools:DescriptionOpenOfficialHardwareDriverDownloadPage"), Category = "GPU & Display", DownloadUrl = "https://www.nvidia.com/en-us/drivers/" },
            new ExternalTool { Name = "NVIDIA App", Description = L.Get("Tools:DescriptionOfficialNVIDIAAppForDriversOptimizationAndOverlay"), Category = "GPU & Display", DownloadUrl = "https://www.nvidia.com/en-us/software/nvidia-app/" },
            new ExternalTool { Name = "AMD Graphics Drivers", Description = L.Get("Tools:DescriptionOpenOfficialHardwareDriverDownloadPage"), Category = "GPU & Display", DownloadUrl = "https://www.amd.com/en/support/download/drivers.html" },
            new ExternalTool { Name = "AMD Cleanup Utility", Description = L.Get("Tools:DescriptionCompletelyRemoveGraphicsDriversBeforeReinstalling"), Category = "GPU & Display", DownloadUrl = "https://drivers.amd.com/drivers/amdcleanuputility.exe" },
            new ExternalTool { Name = "NVIDIA Profile Inspector", Description = L.Get("Tools:DescriptionInspectAdvancedNVIDIADriverProfiles"), Category = "GPU & Display", WingetId = "Orbmu2k.nvidiaProfileInspector" },
            new ExternalTool { Name = "NVCleanstall", Description = L.Get("Tools:DescriptionCustomizeNVIDIADriverInstallations"), Category = "GPU & Display", WingetId = "TechPowerUp.NVCleanstall" },
            new ExternalTool { Name = "Display Driver Uninstaller", Description = L.Get("Tools:DescriptionCompletelyRemoveGraphicsDriversBeforeReinstalling"), Category = "GPU & Display", WingetId = "Wagnardsoft.DisplayDriverUninstaller" },
            new ExternalTool { Name = "NVFlash", Description = L.Get("Tools:DescriptionAdvancedNVIDIAGraphicsCardFirmwareUtility"), Category = "GPU & Display", DownloadUrl = "https://www.techpowerup.com/download/nvidia-nvflash/" },
            new ExternalTool { Name = "AMD VBFlash", Description = L.Get("Tools:DescriptionAdvancedAMDGraphicsCardFirmwareUtilityFormerly"), Category = "GPU & Display", DownloadUrl = "https://www.techpowerup.com/download/ati-atiflash/" },
            new ExternalTool { Name = "AMD VBFlash (modded)", Description = L.Get("Tools:DescriptionAMDVBFlashModded"), Category = "GPU & Display", DownloadUrl = "https://www.overclock.net/threads/amdvbflash-modded.1817620/", LinkActionKey = "Tools:OpenWebsite" },
            new ExternalTool { Name = "MPO GPU Fix", Description = L.Get("Tools:DescriptionCommunityTroubleshootingUtilityForMultiplaneOverlayIssues"), Category = "GPU & Display", DownloadUrl = "https://github.com/RedDot-3ND7355/MPO-GPU-FIX" },
            new ExternalTool { Name = "Custom Resolution Utility", Description = L.Get("Tools:DescriptionInspectAndEditDisplayResolutionsAndEDID"), Category = "GPU & Display", DownloadUrl = "https://www.monitortests.com/forum/Thread-Custom-Resolution-Utility-CRU" },
            new ExternalTool { Name = "VibranceGUI", Description = L.Get("Tools:DescriptionAutomateNVIDIADigitalVibranceAndAMDSaturation"), Category = "GPU & Display", DownloadUrl = "https://vibrancegui.com/" },
            new ExternalTool { Name = "OpenRGB", Description = L.Get("Tools:DescriptionOpenSourceRGBDeviceControl"), Category = "GPU & Display", WingetId = "OpenRGB.OpenRGB" },
            new ExternalTool { Name = "SignalRGB", Description = L.Get("Tools:DescriptionUnifiedRGBLightingAndDeviceEffects"), Category = "GPU & Display", WingetId = "WhirlwindFX.SignalRgb" },

            // Firmware and power
            new ExternalTool { Name = "SCEWIN GUI Better", Description = L.Get("Tools:DescriptionUnofficialGUIForAdvancedAMIFirmwareVariable"), Category = "Firmware & Power", DownloadUrl = "https://github.com/loko8002/SCEWIN-GUI-BETTER1" },
            new ExternalTool { Name = "SCEHUB", Description = L.Get("Tools:DescriptionCommunitySCEWINBinariesAndTroubleshootingFirmwareChanges"), Category = "Firmware & Power", DownloadUrl = "https://github.com/ab3lkaizen/SCEHUB" },
            new ExternalTool { Name = "Power Settings Explorer", Description = L.Get("Tools:DescriptionInspectHiddenWindowsPowerPlanSettingsOpens"), Category = "Firmware & Power", DownloadUrl = "https://www.mediafire.com/file/wt37sbsejk7iepm/PowerSettingsExplorer.zip/file" },
            new ExternalTool { Name = "HP Charge Limit", Description = L.Get("Tools:DescriptionHPChargeLimit"), Category = "Firmware & Power", DownloadUrl = "https://github.com/kralonur/hp-charge-limit-rs/releases/latest" },
            new ExternalTool { Name = "UEFITool", Description = L.Get("Tools:DescriptionUEFIFirmwareImageViewerAndEditor"), Category = "Firmware & Power", WingetId = "LongSoft.UEFITool" },
            new ExternalTool { Name = "nv-uefi-unlocker", Description = L.Get("Tools:DescriptionNvUefiUnlocker"), Category = "Firmware & Power", DownloadUrl = "https://github.com/physicsdolphin/nv-uefi-unlocker" },

            // Gaming and input
            new ExternalTool { Name = "SCSKiller", Description = L.Get("Tools:DescriptionSCSKiller"), Category = "Gaming & Input", WingetId = "BlueHeisenberg.SCSKiller", ReleasesUrl = "https://github.com/BlueHeisenberg/SCSKiller/releases" },
            new ExternalTool { Name = "Special K", Description = L.Get("Tools:DescriptionFrameRateLimitingAndInGamePerformance"), Category = "Gaming & Input", WingetId = "SpecialK.SpecialK" },
            new ExternalTool { Name = "ReLimiter", Description = L.Get("Tools:DescriptionReLimiter"), Category = "Gaming & Input", DownloadUrl = "https://github.com/RankFTW/ReLimiter/releases" },
            new ExternalTool { Name = "RHI", Description = L.Get("Tools:DescriptionRhi"), Category = "Gaming & Input", DownloadUrl = "https://github.com/RankFTW/RHI/releases/latest", ReleasesUrl = "https://github.com/RankFTW/RHI/releases" },
            new ExternalTool { Name = "ReShade", Description = L.Get("Tools:DescriptionReShade"), Category = "Gaming & Input", WingetId = "Reshade.Setup.AddonsSupport" },
            new ExternalTool { Name = "Visual C++ Redistributable Runtimes All-in-One", Description = L.Get("Tools:DescriptionInstallLegacyAndCurrentVisualCRuntimes"), Category = "Gaming & Input", DownloadUrl = "https://www.techpowerup.com/download/visual-c-redistributable-runtime-package-all-in-one/" },
            new ExternalTool { Name = "LightCrosshair", Description = L.Get("Tools:DescriptionLightweightOpenSourceConfigurableCrosshairOverlay"), Category = "Gaming & Input", WingetId = "PrimeBuild.LightCrosshair" },
            new ExternalTool { Name = "Raw Accel", Description = L.Get("Tools:DescriptionOpenSourceMouseAccelerationDriver"), Category = "Gaming & Input", DownloadUrl = "https://github.com/RawAccelOfficial/rawaccel" },
            new ExternalTool { Name = "Razer Polling Rate Tester", Description = L.Get("Tools:DescriptionOfficialBrowserBasedMousePollingRateTester"), Category = "Gaming & Input", DownloadUrl = "https://rzr.to/pollingrate" },
            new ExternalTool { Name = "OpenMouse Desktop", Description = L.Get("Tools:DescriptionOpenMouseDesktop"), Category = "Gaming & Input", DownloadUrl = "https://github.com/OpenMouse-Project/Desktop/releases/latest" },
            new ExternalTool { Name = "BatteryHub", Description = L.Get("Tools:DescriptionBatteryHub"), Category = "Gaming & Input", DownloadUrl = "https://github.com/krisgfx9/Wireless-Device-Battery-Monitor/releases/latest" },

            // Upscaling and frame generation
            new ExternalTool { Name = "DLSS Swapper", Description = L.Get("Tools:DescriptionManageDLSSVersionsInSupportedGames"), Category = "Upscaling & Frame Generation", WingetId = "beeradmoore.dlss-swapper" },
            new ExternalTool { Name = "ANR", Description = L.Get("Tools:DescriptionANR"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/apex-compute/ANR" },
            new ExternalTool { Name = "AMDNR", Description = L.Get("Tools:DescriptionAMDNR"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/3zwr1/AMD-NR---OptiScaler/releases/latest" },
            new ExternalTool { Name = "OptiScaler", Description = L.Get("Tools:DescriptionUpscalerInjectionAndCompatibilityLayerForSupported"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/optiscaler/OptiScaler" },
            new ExternalTool { Name = "OptiScaler Client", Description = L.Get("Tools:DescriptionUpscalerInjectionAndCompatibilityLayerForSupported"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/Agustinm28/Optiscaler-Client" },
            new ExternalTool { Name = "DLSS Enabler", Description = L.Get("Tools:DescriptionCommunityDirectX12UpscalerAndFrameGeneration"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/artur-graniszewski/DLSS-Enabler" },
            new ExternalTool { Name = "Upscale It", Description = L.Get("Tools:DescriptionUpscalerInjectionAndCompatibilityLayerForSupported"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/NODIX-TECH/UPSCALE-IT" },
            new ExternalTool { Name = "Magpie", Description = L.Get("Tools:DescriptionMagpie"), Category = "Upscaling & Frame Generation", WingetId = "Blinue.Magpie" },
            new ExternalTool { Name = "Lossless Scaling", Description = L.Get("Tools:DescriptionLosslessScaling"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://store.steampowered.com/app/993090/Lossless_Scaling/" },
            new ExternalTool { Name = "MFG SUPER MOTION", Description = L.Get("Tools:DescriptionMfgSuperMotion"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/NODIX-TECH/MFG-SUPER-MOTION/releases/latest", ReleasesUrl = "https://github.com/NODIX-TECH/MFG-SUPER-MOTION/releases" },
            new ExternalTool { Name = "RenoDX", Description = L.Get("Tools:DescriptionRenoDX"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/clshortfuse/renodx" },
            new ExternalTool { Name = "DLSSTweaks", Description = L.Get("Tools:DescriptionDLSSTweaks"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/emoose/DLSSTweaks" },
            new ExternalTool { Name = "dlssg-to-fsr3", Description = L.Get("Tools:DescriptionDlssgToFsr3"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/Nukem9/dlssg-to-fsr3" },
            new ExternalTool { Name = "Display Commander", Description = L.Get("Tools:DescriptionDisplayCommander"), Category = "Upscaling & Frame Generation", DownloadUrl = "https://github.com/pmnoxx/display-commander" },

            // Storage and USB
            new ExternalTool { Name = "CrystalDiskMark", Description = L.Get("Tools:DescriptionStoragePerformanceBenchmark"), Category = "Storage & USB", WingetId = "CrystalDewWorld.CrystalDiskMark" },
            new ExternalTool { Name = "CrystalDiskInfo", Description = L.Get("Tools:DescriptionStorageHealthAndSMARTInformation"), Category = "Storage & USB", WingetId = "CrystalDewWorld.CrystalDiskInfo" },
            new ExternalTool { Name = "USBDeview", Description = L.Get("Tools:DescriptionNirSoftInventoryAndManagementOfCurrentAnd"), Category = "Storage & USB", WingetId = "NirSoft.USBDeview" },
            new ExternalTool { Name = "USB Latency Analyzer", Description = L.Get("Tools:DescriptionMariusHeierUSBLatencyToolsOpensThe"), Category = "Storage & USB", DownloadUrl = "https://tools.mariusheier.com/" },
            new ExternalTool { Name = "DiskSpd", Description = L.Get("Tools:DescriptionMicrosoftCommandLineStorageLoadGeneratorAnd"), Category = "Storage & USB", WingetId = "Microsoft.DiskSpd" },
            new ExternalTool { Name = "CompactGUI", Description = L.Get("Tools:DescriptionCompressGamesAndProgramsWithNativeWindowsAPIs"), Category = "Storage & USB", WingetId = "IridiumIO.CompactGUI" },
            new ExternalTool { Name = "Rufus", Description = L.Get("Tools:DescriptionCreateBootableUSBDrives"), Category = "Storage & USB", WingetId = "Rufus.Rufus" },
            new ExternalTool { Name = "Ventoy", Description = L.Get("Tools:DescriptionBootMultipleISOImagesFromOneUSBDrive"), Category = "Storage & USB", WingetId = "Ventoy.Ventoy" },

            // Network
            new ExternalTool { Name = "qBittorrent", Description = L.Get("Tools:DescriptionOpenSourceBitTorrentClient"), Category = "Network", WingetId = "qBittorrent.qBittorrent" },
            new ExternalTool { Name = "TCP Optimizer", Description = L.Get("Tools:DescriptionInspectAndTuneWindowsTCPIPParameters"), Category = "Network", DownloadUrl = "https://www.speedguide.net/downloads.php" },
            new ExternalTool { Name = "TCPView", Description = L.Get("Tools:DescriptionMicrosoftSysinternalsLiveTCPAndUDPEndpoint"), Category = "Network", WingetId = "Microsoft.Sysinternals.TCPView" },
            new ExternalTool { Name = "DNS Jumper", Description = L.Get("Tools:DescriptionTestAndSwitchDNSResolvers"), Category = "Network", WingetId = "sordum.DnsJumper" },
            new ExternalTool { Name = "iPerf3", Description = L.Get("Tools:DescriptionMeasureMaximumTCPAndUDPNetworkThroughput"), Category = "Network", WingetId = "ar51an.iPerf3" },
            new ExternalTool { Name = "Wireshark", Description = L.Get("Tools:DescriptionCaptureAndInspectNetworkTrafficAndProtocols"), Category = "Network", WingetId = "WiresharkFoundation.Wireshark" },
            new ExternalTool { Name = "Nmap", Description = L.Get("Tools:DescriptionNetworkDiscoveryAndSecurityAuditing"), Category = "Network", DownloadUrl = "https://nmap.org/download.html" },
            new ExternalTool { Name = "WinSCP", Description = L.Get("Tools:DescriptionSecureFileTransferAndRemoteFileManagement"), Category = "Network", WingetId = "WinSCP.WinSCP" },
            new ExternalTool { Name = "net-merge", Description = L.Get("Tools:DescriptionNetMerge"), Category = "Network", DownloadUrl = "https://github.com/net-merge/net-merge" },
            new ExternalTool { Name = "Sniffnet", Description = L.Get("Tools:DescriptionSniffnet"), Category = "Network", DownloadUrl = "https://github.com/GyulyVGC/sniffnet" },

            // Audio
            new ExternalTool { Name = "FxSound", Description = L.Get("Tools:DescriptionAudioEqualizerAndEnhancement"), Category = "Audio", WingetId = "FxSound.FxSound" },
            new ExternalTool { Name = "Equalizer APO", Description = L.Get("Tools:DescriptionSystemWideParametricAudioEqualizer"), Category = "Audio", DownloadUrl = "https://sourceforge.net/projects/equalizerapo/" },
            new ExternalTool { Name = "Peace Equalizer", Description = L.Get("Tools:DescriptionGraphicalInterfaceForEqualizerAPO"), Category = "Audio", DownloadUrl = "https://sourceforge.net/projects/peace-equalizer-apo-extension/" },
            new ExternalTool { Name = "SteelSeries GG", Description = L.Get("Tools:DescriptionSteelSeriesDeviceControlSonarAudioAndGame"), Category = "Audio", WingetId = "SteelSeries.GG" },

            // Benchmarks and stability
            new ExternalTool { Name = "AIDA64 Extreme", Description = L.Get("Tools:DescriptionHardwareDiagnosticsMonitoringAndSystemBenchmarks"), Category = "Benchmarks & Stability", WingetId = "FinalWire.AIDA64.Extreme" },
            new ExternalTool { Name = "CapFrameX", Description = L.Get("Tools:DescriptionFrameTimeCaptureAndPerformanceAnalysis"), Category = "Benchmarks & Stability", WingetId = "CXWorld.CapFrameX" },
            new ExternalTool { Name = "OCCT", Description = L.Get("Tools:DescriptionCPUGPUMemoryAndPowerStabilityTesting"), Category = "Benchmarks & Stability", WingetId = "OCBase.OCCT.Personal" },
            new ExternalTool { Name = "Prime95", Description = L.Get("Tools:DescriptionCPUAndMemoryStressTesting"), Category = "Benchmarks & Stability", WingetId = "mersenne.prime95" },
            new ExternalTool { Name = "Heaven Benchmark", Description = L.Get("Tools:DescriptionUnigineGPUBenchmarkAndStabilityTest"), Category = "Benchmarks & Stability", WingetId = "Unigine.HeavenBenchmark" },
            new ExternalTool { Name = "BenchMate", Description = L.Get("Tools:DescriptionBenchmarkLauncherValidationAndResultManagement"), Category = "Benchmarks & Stability", WingetId = "MatthiasZronek.BenchMate" },
            new ExternalTool { Name = "Cinebench 2024", Description = L.Get("Tools:DescriptionCurrentOfficialMaxonCPUAndGPURendering"), Category = "Benchmarks & Stability", DownloadUrl = "https://www.maxon.net/en/downloads/cinebench-downloads" },
            new ExternalTool { Name = "Cinebench R23", Description = L.Get("Tools:DescriptionLegacyMaxonCPURenderingBenchmark"), Category = "Benchmarks & Stability", WingetId = "Maxon.CinebenchR23" },
            new ExternalTool { Name = "Cinebench Legacy Downloads", Description = L.Get("Tools:DescriptionTechPowerUpArchiveForOlderCinebenchReleasesThe"), Category = "Benchmarks & Stability", DownloadUrl = "https://www.techpowerup.com/download/maxon-cinebench/" },
            new ExternalTool { Name = "Linpack Xtreme", Description = L.Get("Tools:DescriptionHighLoadCPUAndMemoryStabilityTest"), Category = "Benchmarks & Stability", DownloadUrl = "https://www.techpowerup.com/download/linpack-xtreme/" },
            new ExternalTool { Name = "FurMark 2", Description = L.Get("Tools:DescriptionGPUStressTestAndOpenGLVulkanBenchmark"), Category = "Benchmarks & Stability", WingetId = "Geeks3D.FurMark.2" },
            new ExternalTool { Name = "MSI Kombustor", Description = L.Get("Tools:DescriptionMSIGPUStressTestAndOpenGLVulkan"), Category = "Benchmarks & Stability", DownloadUrl = "https://msikombustor.com/#download" },
            new ExternalTool { Name = "y-cruncher", Description = L.Get("Tools:DescriptionHeavyCPURAMAndMemoryControllerBenchmark"), Category = "Benchmarks & Stability", DownloadUrl = "https://www.numberworld.org/y-cruncher/" },
            new ExternalTool { Name = "memtest_vulkan", Description = L.Get("Tools:DescriptionVulkanBasedGPUMemoryStabilityAndError"), Category = "Benchmarks & Stability", DownloadUrl = "https://github.com/GpuZelenograd/memtest_vulkan/releases/latest", LinkActionKey = "Tools:DownloadFromPublisher" },
            new ExternalTool { Name = "Video Memory Stress Test", Description = L.Get("Tools:DescriptionVideoMemoryStressTest"), Category = "Benchmarks & Stability", DownloadUrl = "https://downloads.sourceforge.net/project/vmst/vmt.bin.1.7.116.zip", LinkActionKey = "Tools:DownloadFromPublisher" },
            new ExternalTool { Name = "MemtestCL", Description = L.Get("Tools:DescriptionMemtestCL"), Category = "Benchmarks & Stability", DownloadUrl = "https://github.com/ihaque/memtestCL/raw/932d8a29137b811c4e8a0d701e90b781fbdabf00/binaries/memtestCL.exe", LinkActionKey = "Tools:DownloadFromPublisher" },
            new ExternalTool { Name = "Superposition Benchmark", Description = L.Get("Tools:DescriptionModernUnigineGPUBenchmarkAndStabilityTest"), Category = "Benchmarks & Stability", WingetId = "Unigine.SuperpositionBenchmark" },
            new ExternalTool { Name = "3DMark", Description = L.Get("Tools:DescriptionIndustryStandardGamingCPUAndGPUBenchmark"), Category = "Benchmarks & Stability", DownloadUrl = "https://benchmarks.ul.com/3dmark" },
            new ExternalTool { Name = "Blender Benchmark", Description = L.Get("Tools:DescriptionRealWorldCPUAndGPURenderingBenchmark"), Category = "Benchmarks & Stability", DownloadUrl = "https://opendata.blender.org/" },
            new ExternalTool { Name = "Geekbench 6", Description = L.Get("Tools:DescriptionCrossPlatformCPUAndGPUComputeBenchmark"), Category = "Benchmarks & Stability", WingetId = "PrimateLabs.Geekbench.6" },

            // AI tools
            new ExternalTool { Name = "Google Antigravity", Description = L.Get("Tools:DescriptionGoogleSAgenticDevelopmentEnvironment"), Category = "AI Tools", DownloadUrl = "https://antigravity.google/" },
            new ExternalTool { Name = "Cursor", Description = L.Get("Tools:DescriptionAIFirstCodeEditor"), Category = "AI Tools", WingetId = "Anysphere.Cursor" },
            new ExternalTool { Name = "Ollama", Description = L.Get("Tools:DescriptionRunAndManageLocalLanguageModels"), Category = "AI Tools", WingetId = "Ollama.Ollama" },
            new ExternalTool { Name = "OpenCode", Description = L.Get("Tools:DescriptionOpenSourceAICodingAgentForThe"), Category = "AI Tools", DownloadUrl = "https://opencode.ai/" },
            new ExternalTool { Name = "Pi Coding Agent", Description = L.Get("Tools:DescriptionMinimalExtensibleTerminalCodingAgentFramework"), Category = "AI Tools", DownloadUrl = "https://github.com/badlogic/pi-mono" },
            new ExternalTool { Name = "Warp", Description = L.Get("Tools:DescriptionAgenticTerminalAndDevelopmentEnvironment"), Category = "AI Tools", WingetId = "Warp.Warp" },
            new ExternalTool { Name = "Unsloth Studio", Description = L.Get("Tools:DescriptionLocalInterfaceForTrainingAndRunningOpen"), Category = "AI Tools", DownloadUrl = "https://unsloth.ai/docs/new/studio" },
            new ExternalTool { Name = "LM Studio", Description = L.Get("Tools:DescriptionDiscoverDownloadAndRunLocalLanguageModels"), Category = "AI Tools", WingetId = "ElementLabs.LMStudio" },
            new ExternalTool { Name = "Jan", Description = L.Get("Tools:DescriptionOpenSourceLocalAIDesktopApplication"), Category = "AI Tools", WingetId = "Jan.Jan" },

            // Development and DevOps
            new ExternalTool { Name = "Arduino IDE", Description = L.Get("Tools:DescriptionOfficialOpenSourceArduinoDevelopmentEnvironment"), Category = "Development & DevOps", WingetId = "ArduinoSA.IDE.stable" },
            new ExternalTool { Name = "Docker Desktop", Description = L.Get("Tools:DescriptionContainerDevelopmentWithDockerAndWSL2"), Category = "Development & DevOps", WingetId = "Docker.DockerDesktop" },
            new ExternalTool { Name = "Podman Desktop", Description = L.Get("Tools:DescriptionOpenSourceContainerAndKubernetesDesktop"), Category = "Development & DevOps", WingetId = "RedHat.Podman-Desktop" },

            // Deployment & PXE
            new ExternalTool { Name = "CCBoot", Description = L.Get("Tools:DescriptionCCBoot"), Category = "Deployment & PXE", DownloadUrl = "https://www.ccboot.com/download.htm" },
            new ExternalTool { Name = "iVentoy", Description = L.Get("Tools:DescriptioniVentoy"), Category = "Deployment & PXE", DownloadUrl = "https://www.iventoy.com/en/download.html" },
            new ExternalTool { Name = "FOG Project", Description = L.Get("Tools:DescriptionFOGProject"), Category = "Deployment & PXE", DownloadUrl = "https://docs.fogproject.org/en/latest/" },
            new ExternalTool { Name = "SmartDeploy", Description = L.Get("Tools:DescriptionSmartDeploy"), Category = "Deployment & PXE", DownloadUrl = "https://www.pdq.com/products/smartdeploy/" },
            new ExternalTool { Name = "Windows ADK + WinPE", Description = L.Get("Tools:DescriptionWindowsAdkWinPE"), Category = "Deployment & PXE", DownloadUrl = "https://learn.microsoft.com/windows-hardware/get-started/adk-install/" },
            new ExternalTool { Name = "Windows Configuration Designer", Description = L.Get("Tools:DescriptionWindowsConfigurationDesigner"), Category = "Deployment & PXE", DownloadUrl = "https://learn.microsoft.com/windows/configuration/provisioning-packages/provisioning-install-icd" },
            new ExternalTool { Name = "iCafeCloud", Description = L.Get("Tools:DescriptioniCafeCloud"), Category = "Deployment & PXE", DownloadUrl = "https://www.icafecloud.com/" },

            // Endpoint Management
            new ExternalTool { Name = "PDQ Deploy & Inventory", Description = L.Get("Tools:DescriptionPDQDeployInventory"), Category = "Endpoint Management", DownloadUrl = "https://www.pdq.com/pdq-deploy-and-inventory/" },
            new ExternalTool { Name = "Action1", Description = L.Get("Tools:DescriptionAction1"), Category = "Endpoint Management", DownloadUrl = "https://www.action1.com/patch-management/" },
            new ExternalTool { Name = "GLPI Agent", Description = L.Get("Tools:DescriptionGLPIAgent"), Category = "Endpoint Management", DownloadUrl = "https://github.com/glpi-project/glpi-agent/releases" },
            new ExternalTool { Name = "Microsoft Intune", Description = L.Get("Tools:DescriptionMicrosoftIntune"), Category = "Endpoint Management", DownloadUrl = "https://intune.microsoft.com/" },
            new ExternalTool { Name = "RSAT", Description = L.Get("Tools:DescriptionRSAT"), Category = "Endpoint Management", DownloadUrl = "https://learn.microsoft.com/windows-server/administration/install-remote-server-administration-tools" },
            new ExternalTool { Name = "Windows Admin Center", Description = L.Get("Tools:DescriptionWindowsAdminCenter"), Category = "Endpoint Management", DownloadUrl = "https://learn.microsoft.com/windows-server/manage/windows-admin-center/deploy/install" },
            new ExternalTool { Name = "RustDesk", Description = L.Get("Tools:DescriptionRustDesk"), Category = "Endpoint Management", DownloadUrl = "https://github.com/rustdesk/rustdesk/releases" },
            new ExternalTool { Name = "Devolutions Remote Desktop Manager", Description = L.Get("Tools:DescriptionRemoteDesktopManager"), Category = "Endpoint Management", WingetId = "Devolutions.RemoteDesktopManager" },
            new ExternalTool { Name = "Dell Command | Update", Description = L.Get("Tools:DescriptionDellCommandUpdate"), Category = "Endpoint Management", DownloadUrl = "https://www.dell.com/support/kbdoc/en-us/000177325/dell-command-update" },
            new ExternalTool { Name = "HP Image Assistant", Description = L.Get("Tools:DescriptionHPImageAssistant"), Category = "Endpoint Management", DownloadUrl = "https://ftp.hp.com/pub/caps-softpaq/cmit/HPIA.html" },
            new ExternalTool { Name = "Lenovo Commercial Vantage", Description = L.Get("Tools:DescriptionLenovoCommercialVantage"), Category = "Endpoint Management", DownloadUrl = "https://docs.lenovocdrt.com/guides/lcv/" },

            // Backup & Diagnostics
            new ExternalTool { Name = "Veeam Agent for Microsoft Windows", Description = L.Get("Tools:DescriptionVeeamAgentWindows"), Category = "Backup & Diagnostics", DownloadUrl = "https://www.veeam.com/products/free/microsoft-windows" },
            new ExternalTool { Name = "KopiaUI", Description = L.Get("Tools:DescriptionKopiaUI"), Category = "Backup & Diagnostics", WingetId = "Kopia.KopiaUI" },
            new ExternalTool { Name = "Duplicati", Description = L.Get("Tools:DescriptionDuplicati"), Category = "Backup & Diagnostics", WingetId = "Duplicati.Duplicati" },
            new ExternalTool { Name = "Rescuezilla", Description = L.Get("Tools:DescriptionRescuezilla"), Category = "Backup & Diagnostics", DownloadUrl = "https://rescuezilla.com/download" },
            new ExternalTool { Name = "Clonezilla Lite Server", Description = L.Get("Tools:DescriptionClonezillaLiteServer"), Category = "Backup & Diagnostics", DownloadUrl = "https://clonezilla.org/show-live-doc-content.php?topic=clonezilla-live%2Fdoc%2F11_lite_server" },
            new ExternalTool { Name = "WinDbg", Description = L.Get("Tools:DescriptionWinDbg"), Category = "Backup & Diagnostics", WingetId = "Microsoft.WinDbg" },
            new ExternalTool { Name = "Microsoft Security Compliance Toolkit", Description = L.Get("Tools:DescriptionSecurityComplianceToolkit"), Category = "Backup & Diagnostics", DownloadUrl = "https://learn.microsoft.com/windows/security/operating-system-security/device-management/windows-security-configuration-framework/security-compliance-toolkit-10" },
            new ExternalTool { Name = "Sysmon", Description = L.Get("Tools:DescriptionSysmon"), Category = "Backup & Diagnostics", DownloadUrl = "https://learn.microsoft.com/windows/security/operating-system-security/sysmon/overview" },

            // Recovery and forensics
            new ExternalTool { Name = "Windows File Recovery", Description = L.Get("Tools:DescriptionOfficialMicrosoftCommandLineFileRecovery"), Category = "Recovery & Forensics", WingetId = "9N26S50LN705" },
            new ExternalTool { Name = "TestDisk & PhotoRec", Description = L.Get("Tools:DescriptionRecoverPartitionsAndFilesFromDamagedMedia"), Category = "Recovery & Forensics", WingetId = "CGSecurity.TestDisk" },
            new ExternalTool { Name = "Sergei Strelec WinPE", Description = L.Get("Tools:DescriptionSergeiStrelec"), Category = "Recovery & Forensics", DownloadUrl = "https://sergeistrelec.name/winpe-10-8-sergei-strelec-english/" },
            new ExternalTool { Name = "Hiren's BootCD PE", Description = L.Get("Tools:DescriptionHirensBootCD"), Category = "Recovery & Forensics", DownloadUrl = "https://www.hirensbootcd.org/" },
            new ExternalTool { Name = "FTK Imager", Description = L.Get("Tools:DescriptionFtkImager"), Category = "Recovery & Forensics", DownloadUrl = "https://www.exterro.com/digital-forensics-software/ftk-imager" },
            new ExternalTool { Name = "Autopsy", Description = L.Get("Tools:DescriptionOpenSourceDigitalForensicsPlatform"), Category = "Recovery & Forensics", DownloadUrl = "https://www.autopsy.com/download/" },

            // Latency and input
            new ExternalTool { Name = "KeyTweak", Description = L.Get("Tools:DescriptionKeyTweak"), Category = "Latency & Input", DownloadUrl = "https://web.archive.org/web/20130921174202id_/http://webpages.charter.net/krumsick/KeyTweak_install.exe", LinkActionKey = "Tools:DownloadFromPublisher" },
            new ExternalTool { Name = "GoInterruptPolicy", Description = L.Get("Tools:DescriptionGoInterruptPolicy"), Category = "Latency & Input", DownloadUrl = "https://github.com/spddl/GoInterruptPolicy" },
            new ExternalTool { Name = "USB Latency Analyzer (CPU Direct)", Description = L.Get("Tools:DescriptionCpuDirect"), Category = "Latency & Input", DownloadUrl = "https://tools.mariusheier.com/cpudirect.html" },
            new ExternalTool { Name = "USBView", Description = L.Get("Tools:DescriptionMicrosoftUsbView"), Category = "Latency & Input", DownloadUrl = "https://learn.microsoft.com/windows-hardware/drivers/debugger/usbview" },
            new ExternalTool { Name = "DeepPoll", Description = L.Get("Tools:DescriptionDeepPoll"), Category = "Latency & Input", DownloadUrl = "https://tools.mariusheier.com/deeppoll.html" },
            new ExternalTool { Name = "DeepLog", Description = L.Get("Tools:DescriptionDeepLog"), Category = "Latency & Input", DownloadUrl = "https://tools.mariusheier.com/deeplog.html" },
            new ExternalTool { Name = "USB Rig Profiles", Description = L.Get("Tools:DescriptionUsbRigProfiles"), Category = "Latency & Input", DownloadUrl = "https://tools.mariusheier.com/rig.html" },
            new ExternalTool { Name = "USB HID Analyzer", Description = L.Get("Tools:DescriptionHidAnalyzer"), Category = "Latency & Input", DownloadUrl = "https://tools.mariusheier.com/poll_checker.html" },
            new ExternalTool { Name = "DualShock Tools", Description = L.Get("Tools:DescriptionDualShockTools"), Category = "Latency & Input", DownloadUrl = "https://dualshock-tools.github.io/" },
            new ExternalTool { Name = "hidusbf", Description = L.Get("Tools:DescriptionHidusbf"), Category = "Latency & Input", DownloadUrl = "https://github.com/LordOfMice/hidusbf" },
            new ExternalTool { Name = "Battle Beaver controller overclocking", Description = L.Get("Tools:DescriptionBattleBeaver"), Category = "Latency & Input", DownloadUrl = "https://battlebeavercustoms.com/pages/overclocking" },
            new ExternalTool { Name = "PowerPlanSettingsEditor", Description = L.Get("Tools:DescriptionPowerPlanSettingsEditor"), Category = "Latency & Input", DownloadUrl = "https://github.com/zoicware/PowerPlanSettingsEditor" },
            new ExternalTool { Name = "Advanced Power Options guide", Description = L.Get("Tools:DescriptionAdvancedPowerOptions"), Category = "Latency & Input", DownloadUrl = "https://github.com/IRedDragonICY/Advanced-Power-Option-Windows" },
            new ExternalTool { Name = "RepairBadTweaks", Description = L.Get("Tools:DescriptionRepairBadTweaks"), Category = "Latency & Input", DownloadUrl = "https://github.com/zoicware/RepairBadTweaks" },

            // OSINT and security
            new ExternalTool { Name = "SynthID Detector", Description = L.Get("Tools:DescriptionSynthIdDetector"), Category = "OSINT & Security", DownloadUrl = "https://synthid.com/", LinkActionKey = "Tools:OpenWebsite" },
            new ExternalTool { Name = "torlink", Description = L.Get("Tools:DescriptionTorlink"), Category = "OSINT & Security", DownloadUrl = "https://github.com/baairon/torlink", LinkActionKey = "Tools:OpenProject" },
            new ExternalTool { Name = "Wiretap", Description = L.Get("Tools:DescriptionWiretap"), Category = "OSINT & Security", DownloadUrl = "https://github.com/aixisstudio/Wiretap", LinkActionKey = "Tools:OpenProject", ReleasesUrl = "https://github.com/aixisstudio/Wiretap/releases" },
            new ExternalTool { Name = "WPD", Description = L.Get("Tools:DescriptionWPD"), Category = "OSINT & Security", DownloadUrl = "https://wpd.app/" },
            new ExternalTool { Name = "TapMap", Description = L.Get("Tools:DescriptionTapMap"), Category = "OSINT & Security", WingetId = "TipTeknologiiPraksisAS.TapMap", ReleasesUrl = "https://github.com/olalie/tapmap/releases" },
            new ExternalTool { Name = "SecurityToolkit", Description = L.Get("Tools:DescriptionSecurityToolkit"), Category = "OSINT & Security", DownloadUrl = "https://github.com/kobasky17/SecurityToolkit" },
            new ExternalTool { Name = "EmailOSINT", Description = L.Get("Tools:DescriptionEmailOSINT"), Category = "OSINT & Security", DownloadUrl = "https://emailosint.org/" },
            new ExternalTool { Name = "Sigcheck", Description = L.Get("Tools:DescriptionSigcheck"), Category = "OSINT & Security", WingetId = "Microsoft.Sysinternals.Sigcheck" },
            new ExternalTool { Name = "Microsoft Safety Scanner", Description = L.Get("Tools:DescriptionSafetyScanner"), Category = "OSINT & Security", DownloadUrl = "https://learn.microsoft.com/defender-endpoint/safety-scanner-download" },
            new ExternalTool { Name = "Follow the White Rabbit", Description = L.Get("Tools:DescriptionFollowTheWhiteRabbit"), Category = "OSINT & Security", DownloadUrl = "https://start.me/p/aNrBJX/follow-the-white-rabbit" },
            new ExternalTool { Name = "Triage", Description = L.Get("Tools:DescriptionTriage"), Category = "OSINT & Security", DownloadUrl = "https://tria.ge/" },
            new ExternalTool { Name = "User Scanner", Description = L.Get("Tools:DescriptionUserScanner"), Category = "OSINT & Security", DownloadUrl = "https://github.com/kaifcodec/user-scanner" },
            new ExternalTool { Name = "Awesome Privacy", Description = L.Get("Tools:DescriptionAwesomePrivacy"), Category = "OSINT & Security", DownloadUrl = "https://github.com/pluja/awesome-privacy" },
            new ExternalTool { Name = "Canarytokens", Description = L.Get("Tools:DescriptionCanarytokens"), Category = "OSINT & Security", DownloadUrl = "https://canarytokens.org/" },
            new ExternalTool { Name = "privacy.sexy", Description = L.Get("Tools:DescriptionPrivacySexy"), Category = "OSINT & Security", WingetId = "undergroundwires.privacy.sexy" },
            new ExternalTool { Name = "Pi-hole", Description = L.Get("Tools:DescriptionPiHole"), Category = "OSINT & Security", DownloadUrl = "https://github.com/pi-hole/pi-hole" },
            new ExternalTool { Name = "Big-Ass Data Broker Opt-Out List", Description = L.Get("Tools:DescriptionDataBrokerOptOut"), Category = "OSINT & Security", DownloadUrl = "https://github.com/yaelwrites/big-ass-data-broker-opt-out-list" },
            new ExternalTool { Name = "F*ck Data Brokers", Description = L.Get("Tools:DescriptionFckDataBrokers"), Category = "OSINT & Security", DownloadUrl = "https://databrokers.dev/" },
            new ExternalTool { Name = "JustDeleteMe", Description = L.Get("Tools:DescriptionJustDeleteMe"), Category = "OSINT & Security", DownloadUrl = "https://backgroundchecks.org/justdeleteme/" },
            new ExternalTool { Name = "ungoogled-chromium", Description = L.Get("Tools:DescriptionUngoogledChromium"), Category = "OSINT & Security", WingetId = "eloston.ungoogled-chromium" },
            new ExternalTool { Name = "Personal Security Checklist", Description = L.Get("Tools:DescriptionPersonalSecurityChecklist"), Category = "OSINT & Security", DownloadUrl = "https://github.com/lissy93/personal-security-checklist" },
            new ExternalTool { Name = "ffuf", Description = L.Get("Tools:DescriptionFfuf"), Category = "OSINT & Security", WingetId = "ffuf.ffuf" },
            new ExternalTool { Name = "Xalgorix", Description = L.Get("Tools:DescriptionXalgorix"), Category = "OSINT & Security", DownloadUrl = "https://github.com/xalgorix/xalgorix" },
            new ExternalTool { Name = "hackingtool", Description = L.Get("Tools:DescriptionHackingTool"), Category = "OSINT & Security", DownloadUrl = "https://github.com/Z4nzu/hackingtool" },
            new ExternalTool { Name = "ExifTool", Description = L.Get("Tools:DescriptionInspectAndEditFileMetadata"), Category = "OSINT & Security", WingetId = "OliverBetz.ExifTool" },
            new ExternalTool { Name = "SpiderFoot", Description = L.Get("Tools:DescriptionAutomatedOSINTAndAttackSurfaceMapping"), Category = "OSINT & Security", DownloadUrl = "https://github.com/smicallef/spiderfoot" },
            new ExternalTool { Name = "Sherlock", Description = L.Get("Tools:DescriptionFindUsernamesAcrossSocialNetworks"), Category = "OSINT & Security", DownloadUrl = "https://github.com/sherlock-project/sherlock" },
            new ExternalTool { Name = "OWASP Amass", Description = L.Get("Tools:DescriptionAttackSurfaceMappingAndAssetDiscovery"), Category = "OSINT & Security", WingetId = "OWASP.Amass" },
            new ExternalTool { Name = "Have I Been Pwned", Description = L.Get("Tools:DescriptionHaveIBeenPwned"), Category = "OSINT & Security", DownloadUrl = "https://haveibeenpwned.com/" },
            new ExternalTool { Name = "Cover Your Tracks", Description = L.Get("Tools:DescriptionCoverYourTracks"), Category = "OSINT & Security", DownloadUrl = "https://coveryourtracks.eff.org/" },
            new ExternalTool { Name = "Privacy Guides", Description = L.Get("Tools:DescriptionPrivacyGuides"), Category = "OSINT & Security", DownloadUrl = "https://www.privacyguides.org/" },
            new ExternalTool { Name = "urlscan.io", Description = L.Get("Tools:DescriptionUrlscan"), Category = "OSINT & Security", DownloadUrl = "https://urlscan.io/" },
            new ExternalTool { Name = "CyberChef", Description = L.Get("Tools:DescriptionCyberChef"), Category = "OSINT & Security", DownloadUrl = "https://gchq.github.io/CyberChef/" },
            new ExternalTool { Name = "Ghidra", Description = L.Get("Tools:DescriptionGhidra"), Category = "OSINT & Security", DownloadUrl = "https://github.com/NationalSecurityAgency/ghidra/releases" },
            new ExternalTool { Name = "TruffleHog", Description = L.Get("Tools:DescriptionTruffleHog"), Category = "OSINT & Security", DownloadUrl = "https://github.com/trufflesecurity/trufflehog/releases" },
            new ExternalTool { Name = "Web-Check", Description = L.Get("Tools:DescriptionWebCheck"), Category = "OSINT & Security", DownloadUrl = "https://web-check.xyz/" },
            new ExternalTool { Name = "Nuclei", Description = L.Get("Tools:DescriptionNuclei"), Category = "OSINT & Security", DownloadUrl = "https://github.com/projectdiscovery/nuclei" },
            new ExternalTool { Name = "simplewall", Description = L.Get("Tools:DescriptionSimplewall"), Category = "OSINT & Security", WingetId = "Henry++.simplewall" },
            new ExternalTool { Name = "TinyWall", Description = L.Get("Tools:DescriptionTinyWall"), Category = "OSINT & Security", DownloadUrl = "https://tinywall.pados.hu/" },
            new ExternalTool { Name = "Windows Firewall Control", Description = L.Get("Tools:DescriptionWindowsFirewallControl"), Category = "OSINT & Security", WingetId = "BiniSoft.WindowsFirewallControl" }
        }) ExternalTools.Add(tool);

        foreach (var tool in UserDataService.Instance.LoadCustomTools())
        {
            try
            {
                UserDataService.ValidateCustomTool(tool);
                if (ExternalTools.All(existing => !existing.Name.Equals(tool.Name, StringComparison.OrdinalIgnoreCase)))
                    ExternalTools.Add(tool);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Skipped invalid custom tool: {ex.Message}");
            }
        }

        var favorites = UserDataService.Instance.LoadFavoriteTools();
        foreach (var tool in ExternalTools)
            tool.IsFavorite = favorites.Contains(FavoriteKey(tool)) || favorites.Contains(tool.Name); // migrate old name-based favorites
    }

    private static readonly IReadOnlyDictionary<string, (string Resource, string Icon, int Order)> Categories =
        new Dictionary<string, (string, string, int)>(StringComparer.OrdinalIgnoreCase)
        {
            ["System Utilities"] = ("Tools:CategorySystemUtilities", "\uE713", 1),
            ["Web Browsers"] = ("Tools:CategoryBrowsers", "\uE774", 2),
            ["Documents & Notes"] = ("Tools:CategoryDocuments", "\uE8A5", 3),
            ["Multimedia & Creation"] = ("Tools:CategoryMultimedia", "\uE8B2", 4),
            ["Communication"] = ("Tools:CategoryCommunication", "\uE8BD", 5),
            ["Privacy & Passwords"] = ("Tools:CategoryPrivacyPasswords", "\uE8D7", 6),
            ["Game Launchers"] = ("Tools:CategoryLaunchers", "\uE768", 7),
            ["CPU & Memory"] = ("Tools:CategoryCPUMemory", "\uE950", 8),
            ["Firmware & Power"] = ("Tools:CategoryFirmwarePower", "\uE945", 9),
            ["Monitoring & Diagnostics"] = ("Tools:CategoryMonitoringDiagnostics", "\uE9D9", 10),
            ["GPU & Display"] = ("Tools:CategoryGPUDisplay", "\uE7F4", 11),
            ["Gaming & Input"] = ("Tools:CategoryGamingInput", "\uE7FC", 12),
            ["Upscaling & Frame Generation"] = ("Tools:CategoryUpscaling", "\uE740", 13),
            ["Storage & USB"] = ("Tools:CategoryStorageUSB", "\uEDA2", 14),
            ["System Management"] = ("Tools:CategorySystemManagement", "\uE713", 15),
            ["Performance"] = ("Tools:CategoryPerformance", "\uE9D9", 16),
            ["System Information"] = ("Tools:CategorySystemInformation", "\uE946", 17),
            ["Network"] = ("Tools:CategoryNetwork", "\uE968", 18),
            ["Audio"] = ("Tools:CategoryAudio", "\uE767", 19),
            ["Display"] = ("Tools:CategoryDisplay", "\uE7F4", 20),
            ["Power Management"] = ("Tools:CategoryPowerManagement", "\uE945", 21),
            ["Maintenance"] = ("Tools:CategoryMaintenance", "\uE74D", 22),
            ["Advanced Tools"] = ("Tools:CategoryAdvancedTools", "\uE90F", 23),
            ["Benchmarks & Stability"] = ("Tools:CategoryBenchmarksStability", "\uE9D2", 24),
            ["AI Tools"] = ("Tools:CategoryAITools", "\uE99A", 25),
            ["Development & DevOps"] = ("Tools:CategoryDevelopmentDevOps", "\uE943", 26),
            ["Recovery & Forensics"] = ("Tools:CategoryRecoveryForensics", "\uE8C8", 27),
            ["OSINT & Security"] = ("Tools:CategoryOSINTSecurity", "\uE72E", 28),
            ["Latency & Input"] = ("Tools:CategoryLatencyInput", "\uE772", 29),
            ["Deployment & PXE"] = ("Tools:CategoryDeploymentPXE", "\uE968", 30),
            ["Endpoint Management"] = ("Tools:CategoryEndpointManagement", "\uE713", 31),
            ["Backup & Diagnostics"] = ("Tools:CategoryBackupDiagnostics", "\uE8C8", 32),
            ["Custom"] = ("Tools:CategoryCustom", "\uE90F", 33)
        };

    public static string LocalizeCategory(string category) =>
        Categories.TryGetValue(category, out var metadata) ? L.Get(metadata.Resource) : category;

    public static string CategoryKey(string display) => Categories.Keys.FirstOrDefault(category =>
        LocalizeCategory(category).Equals(display, StringComparison.CurrentCultureIgnoreCase)) ?? display;

    public static string CategoryIcon(string category) =>
        Categories.TryGetValue(category, out var metadata) ? metadata.Icon : "\uE8F1";

    public static int CategoryOrder(string category) =>
        Categories.TryGetValue(category, out var metadata) ? metadata.Order : int.MaxValue;

    public IEnumerable<string> GetToolCategories() => ExternalTools.Select(tool => tool.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name);

    public void SaveCustomTool(ExternalTool tool)
    {
        UserDataService.ValidateCustomTool(tool);
        if (ExternalTools.Any(existing => existing.Id != tool.Id && existing.Name.Equals(tool.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(L.Get("Tools:DuplicateToolName"));
        var tools = UserDataService.Instance.LoadCustomTools();
        var index = tools.FindIndex(existing => existing.Id == tool.Id);
        if (index >= 0) tools[index] = tool; else tools.Add(tool);
        UserDataService.Instance.SaveCustomTools(tools);
        Initialize();
    }

    public void DeleteCustomTool(ExternalTool tool)
    {
        UserDataService.Instance.SaveCustomTools(UserDataService.Instance.LoadCustomTools().Where(existing => existing.Id != tool.Id));
        Initialize();
    }

    public static string FavoriteKey(ExternalTool tool) => tool.IsCustom ? $"custom:{tool.Id}" : $"builtin:{tool.Name}";

    public bool ExecuteShortcut(SystemShortcut shortcut)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = shortcut.Command,
                Arguments = shortcut.Arguments,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error executing shortcut {shortcut.Name}: {ex.Message}");
            return false;
        }
    }
}

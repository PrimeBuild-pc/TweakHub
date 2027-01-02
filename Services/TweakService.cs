using System.Collections.ObjectModel;
using System.IO;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using TweakHub.Localization;
using TweakHub.Models;

namespace TweakHub.Services
{
    public class TweakService : INotifyPropertyChanged
    {
        public static TweakService Instance { get; } = new();

        public ObservableCollection<TweakCategory> TweakCategories { get; } = new();

        /// <summary>Fixes for specific problems, listed apart from the optimizations: see <see cref="TroubleshootingFixes"/>.</summary>
        public IReadOnlyList<PerformanceTweak> TroubleshootingTweaks { get; private set; } = [];

        /// <summary>Everything that can be applied and so must be found again to verify or restore it.</summary>
        public IEnumerable<PerformanceTweak> ManagedTweaks =>
            TweakCategories.SelectMany(category => category.Tweaks).Concat(TroubleshootingTweaks);

        private bool _hasAppliedTweaksThisSession;
        public bool HasAppliedTweaksThisSession
        {
            get => _hasAppliedTweaksThisSession;
            private set { _hasAppliedTweaksThisSession = value; OnPropertyChanged(); }
        }

        public bool RestartNoticeShownThisSession { get; set; }
        public bool RegistryDisclaimerShown { get; set; }

        public event PropertyChangedEventHandler? PropertyChanged;

        private TweakService() { }

        public void LoadTweaks()
        {
            TweakCategories.Clear();

            // Load performance-focused tweak categories
            LoadCpuProcessorOptimizationTweaks();
            LoadNetworkLatencyReductionTweaks();
            LoadGamingPerformanceTweaks();
            LoadSystemResponsivenessTweaks();
            LoadMemoryManagementTweaks();
            LoadPrivacyTweaks();
            LoadBrowserTweaks();
            LoadAdvancedTweaks();
            LoadWindowsUpdateTweaks();
            LoadVisualEffectsPerformanceTweaks();
            TweakCategories.Add(SecurityTweaks.Category());
            TroubleshootingTweaks = TroubleshootingFixes.Create();
            var pendingRestarts = RestartVerificationService.Instance.CurrentBootPendingTweakIds();
            foreach (var tweak in ManagedTweaks)
                tweak.IsRestartPending = pendingRestarts.Contains(tweak.Id);
            RefreshBackupState();
        }

        private void LoadCpuProcessorOptimizationTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameCPUProcessorOptimization"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionOptimizeCPUSchedulingPriorityAndProcessor"),
                Icon = "\uE945"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "cpu_priority_separation",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/archive/blogs/embedded/master-your-quantum"),
                Name = L.Get("Tweaks:CategoryOrTweakNamePrioritizeForegroundPrograms"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionUsesTheWindowsForegroundProgramScheduling"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\PriorityControl",
                RegistryKey = "Win32PrioritySeparation",
                EnabledValue = 0x26,
                RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_cpu_throttling",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                Name = L.Get("Tweaks:CategoryOrTweakNameMaximumCPUPerformanceOnAC"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionSetsTheActivePowerPlanMinimum"),
                TradeOff = L.Get("Tweaks:DetailMinimumProcessorState"),
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-minperformance"),
                Type = TweakType.Power,
                RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_core_parking",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-core-parking-cpmincores"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableCPUCoreParking"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionSetsTheActivePowerPlanMinimum2"),
                Type = TweakType.Power,
                RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "high_performance_power_plan",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows-server/administration/performance-tuning/hardware/power/power-performance-tuning"),
                Name = L.Get("Tweaks:CategoryOrTweakNameForceHighPerformancePowerPlan"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionActivatesTheWindowsHighPerformancePlan"),
                Type = TweakType.Power,
                RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_power_throttling",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-admx-power"),
                Name = L.Get("Maintenance:DisablePowerThrottlingName"),
                Description = L.Get("Maintenance:DisablePowerThrottlingDescription"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling",
                RegistryKey = "PowerThrottlingOff", EnabledValue = 1, RiskLevel = 3, RequiresRestart = true
            });
            TweakCategories.Add(category);
        }

        private void LoadNetworkLatencyReductionTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameNetworkLatencyReduction"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionOptimizeNetworkStackForMinimalLatency"),
                Icon = "\uE968"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "optimize_network_throttling",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Small,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableNetworkThrottlingIndex"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionUsesTheDisabledDWORDValueAnd"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                RegistryKey = "NetworkThrottlingIndex",
                EnabledValue = -1,
                RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "optimize_network_for_gaming",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows-server/networking/technologies/network-subsystem/net-sub-performance-tuning-nics"),
                Name = L.Get("Tweaks:CategoryOrTweakNameOptimizeNetworkForGaming"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionOptimizeNetworkForGaming"),
                Type = TweakType.NetworkAdapter,
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "limit_background_updates",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-deliveryoptimization"),
                Name = L.Get("Tweaks:CategoryOrTweakNameLimitBackgroundUpdates"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionLimitBackgroundUpdates"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization",
                RegistryKey = "DOPercentageMaxBackgroundBandwidth",
                // Background Windows Update downloads that fill the line are the usual cause of in-game bufferbloat on a PC.
                EnabledValue = 30,
                RiskLevel = 2
            });

            TweakCategories.Add(category);
        }

        private void LoadGamingPerformanceTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameGamingPerformance"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionOptimizeSystemForGamingPerformanceAnd"),
                Icon = "\uE7FC"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_mouse_acceleration",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-systemparametersinfoa"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableMouseAcceleration"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionChangesMouseSpeedAndBothThresholdValues"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Control Panel\Mouse",
                RegistryKey = "MouseSpeed",
                EnabledValue = "0", // Disabled
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_fullscreen_optimizations",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Small,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableFullscreenOptimizations"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesWindowsFullscreenOptimizationsForBetter"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\System\GameConfigStore",
                RegistryKey = "GameDVR_FSEBehaviorMode",
                EnabledValue = 2, // Disabled
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "optimize_flip_model",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://support.microsoft.com/en-us/windows/hardware/display-graphics/optimizations-for-windowed-games-in-windows-11"),
                Name = L.Get("Tweaks:CategoryOrTweakNameOptimizeFlipModel"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionOptimizeFlipModel"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers",
                RegistryKey = "HwSchMode",
                EnabledValue = 2,
                RiskLevel = 2,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = NvidiaMemoryTweak.Id,
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Small,
                Name = L.Get("Tweaks:CategoryOrTweakNameNvidiaContiguousMemory"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionNvidiaContiguousMemory"),
                Type = TweakType.Registry,
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_game_bar",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Small,
                Applicability = WindowsApplicability.Windows11Baseline,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableXboxGameBar"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesXboxGameBarToReduce"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR",
                RegistryKey = "AppCaptureEnabled",
                EnabledValue = 0, // Disabled
                RiskLevel = 1
            });

            TweakCategories.Add(category);
        }

        private void LoadSystemResponsivenessTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameSystemResponsiveness"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionImproveOverallSystemResponsivenessAndUI"),
                Icon = "\uE945"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "reduce_menu_delay",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-systemparametersinfoa"),
                Name = L.Get("Tweaks:CategoryOrTweakNameReduceMenuShowDelay"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionMakesMenusAppearInstantlyForBetter"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Control Panel\Desktop",
                RegistryKey = "MenuShowDelay",
                EnabledValue = "0", // Instant
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_startup_delay",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Free,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableStartupApplicationDelay"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionRemovesArtificialDelayForStartupApplications"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Serialize",
                RegistryKey = "StartupDelayInMSec",
                EnabledValue = 0, // No delay
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "enable_taskbar_end_task",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/advanced-settings/"),
                Name = L.Get("Tweaks:CategoryOrTweakNameEnableTaskbarEndTask"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionEnableTaskbarEndTask"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings",
                RegistryKey = "TaskbarEndTask",
                EnabledValue = 1,
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "show_explorer_extensions",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/advanced-settings/"),
                Name = L.Get("Tweaks:ShowExplorerExtensions"),
                Description = L.Get("Tweaks:ShowExplorerExtensionsDescription"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                RegistryKey = "HideFileExt",
                EnabledValue = 0,
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "hide_explorer_history",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://support.microsoft.com/en-us/windows/experience/fileexplorer/file-explorer-in-windows"),
                Name = L.Get("Tweaks:HideExplorerHistory"),
                Description = L.Get("Tweaks:HideExplorerHistoryDescription"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer",
                RegistryKey = "ShowRecent",
                EnabledValue = 0,
                RiskLevel = 1
            });

            TweakCategories.Add(category);
        }

        private void LoadMemoryManagementTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameMemoryManagement"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionWindowsNormallyUsesSpareRAMAs"),
                Icon = "\uE950"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_sysmain",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.High,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableSysMainSuperfetch"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionStopsAndDisablesSysMainUsuallyLeave"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SysMain",
                RegistryKey = "Start",
                EnabledValue = 4,
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_prefetch",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.High,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisablePrefetch"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesApplicationAndBootPrefetchingUsually"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters",
                RegistryKey = "EnablePrefetcher",
                EnabledValue = 0,
                RiskLevel = 3,
                RequiresRestart = true
            });

            TweakCategories.Add(category);
        }

        private void LoadPrivacyTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNamePrivacyDeviceControl"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionReversiblePrivacyAndDeviceInstallationPolicies"),
                Icon = "\uE72E"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_windows_ai_policies",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-windowsai"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableWindowsAIPolicies"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionHidesTheWindowsAIComponentsSettings"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer",
                RegistryKey = "SettingsPageVisibility",
                EnabledValue = "hide:aicomponents",
                RiskLevel = 4,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_wpbt",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.High,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableWindowsPlatformBinaryTableWPBT"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionPreventsFirmwareProvidedWPBTSoftwareFrom"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager",
                RegistryKey = "DisableWpbtExecution",
                EnabledValue = 1,
                RiskLevel = 4,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "prevent_device_metadata",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services"),
                Name = L.Get("Tweaks:CategoryOrTweakNamePreventDeviceCompanionApps"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionPreventsAutomaticDownloadOfApplicationsAnd"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\Device Metadata",
                RegistryKey = "PreventDeviceMetadataFromNetwork",
                EnabledValue = 1,
                RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_device_coinstallers",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.High,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableAutomaticDriverSearchAndCo"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesAutomaticDriverSearchingAndAll"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching",
                RegistryKey = "SearchOrderConfig",
                EnabledValue = 0,
                RiskLevel = 5,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_notifications_calendar",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-admx-taskbar"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableNotificationsAndCalendar"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesNotificationCenterToastNotificationsAnd"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Explorer",
                RegistryKey = "DisableNotificationCenter",
                EnabledValue = 1,
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_advertising_id",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableAdvertisingId"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisableAdvertisingId"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo",
                RegistryKey = "Enabled",
                EnabledValue = 0,
                RiskLevel = 2
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_tailored_experiences",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableTailoredExperiences"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisableTailoredExperiences"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy",
                RegistryKey = "TailoredExperiencesWithDiagnosticDataEnabled",
                EnabledValue = 0,
                RiskLevel = 2
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_activity_history",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableActivityHistory"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisableActivityHistory"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System",
                RegistryKey = "EnableActivityFeed",
                EnabledValue = 0,
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_telemetry",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableTelemetry"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisableTelemetry"),
                TradeOff = WindowsUpdatePresetService.IsEnterpriseClassEdition ? string.Empty : L.Get("Tweaks:DetailTelemetryEdition"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                RegistryKey = "AllowTelemetry",
                EnabledValue = 0,
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_consumer_content",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Free,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableConsumerContent"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisableConsumerContent"),
                TradeOff = WindowsUpdatePresetService.IsEnterpriseClassEdition ? string.Empty : L.Get("Tweaks:DetailConsumerContentEdition"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent",
                RegistryKey = "DisableWindowsConsumerFeatures",
                EnabledValue = 1,
                RiskLevel = 2
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_bing_search",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Small,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableBingSearch"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisableBingSearch"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Explorer",
                RegistryKey = "DisableSearchBoxSuggestions",
                EnabledValue = 1,
                RiskLevel = 1,
                RequiresRestart = true
            });

            foreach (var tweak in category.Tweaks)
                tweak.Applicability = WindowsApplicability.Windows11Baseline;
            TweakCategories.Add(category);
        }

        private void LoadBrowserTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameBrowsers"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionBrowsers"),
                Icon = ""
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "browser_privacy_policies",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://chromeenterprise.google/policies/block-third-party-cookies/"),
                Name = L.Get("Tweaks:CategoryOrTweakNameBrowserPrivacy"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionBrowserPrivacy"),
                Type = TweakType.Registry,
                RegistryPath = ChromePolicies,
                RegistryKey = "MetricsReportingEnabled",
                EnabledValue = 0,
                RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "browser_no_background",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://chromeenterprise.google/policies/background-mode-enabled/"),
                Name = L.Get("Tweaks:CategoryOrTweakNameBrowserNoBackground"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionBrowserNoBackground"),
                Type = TweakType.Registry,
                RegistryPath = ChromePolicies,
                RegistryKey = "BackgroundModeEnabled",
                EnabledValue = 0,
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "browser_security_policies",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://chromeenterprise.google/policies/dns-over-https-mode/"),
                Name = L.Get("Tweaks:CategoryOrTweakNameBrowserSecurity"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionBrowserSecurity"),
                Type = TweakType.Registry,
                RegistryPath = ChromePolicies,
                RegistryKey = "BlockExternalExtensions",
                EnabledValue = 1,
                RiskLevel = 2
            });

            TweakCategories.Add(category);
        }

        private void LoadAdvancedTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameAdvanced"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionHigherImpactChangesThatTradeWindows"),
                Icon = "\uE83D"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_windows_search",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableWindowsSearchIndexing"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesWindowsSearchIndexingAndRestores"),
                TradeOff = L.Get("Tweaks:DetailWindowsSearch"),
                DocumentationUri = new("https://support.microsoft.com/en-us/windows/experience/performance-optimization/search-indexing-in-windows"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\WSearch",
                RegistryKey = "Start",
                EnabledValue = 4, // Disabled
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_fast_startup",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/troubleshoot/windows-client/setup-upgrade-and-drivers/updates-not-install-with-fast-startup"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableFastStartup"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisableFastStartup"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power",
                RegistryKey = "HiberbootEnabled",
                EnabledValue = 0,
                RiskLevel = 2
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_hibernation",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                Name = L.Get("Maintenance:DisableHibernationName"),
                Description = L.Get("Maintenance:DisableHibernationDescription"),
                TradeOff = L.Get("Tweaks:DetailHibernation"),
                DocumentationUri = new("https://learn.microsoft.com/en-us/troubleshoot/windows-client/setup-upgrade-and-drivers/disable-and-re-enable-hibernation"),
                Type = TweakType.Power, RiskLevel = 3
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "power_policy_no_auto_sleep",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-power"),
                Name = L.Get("Maintenance:NoAutoSleepName"),
                Description = L.Get("Maintenance:NoAutoSleepDescription"),
                // Windows reads power policies at boot: a policy refresh (gpupdate) does not apply them (checked in a VM).
                Type = TweakType.Registry, RiskLevel = 2, RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "power_policy_disable_sleep",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-power"),
                Name = L.Get("Maintenance:DisableSleepName"),
                Description = L.Get("Maintenance:DisableSleepDescription"),
                Type = TweakType.Registry, RiskLevel = 3, RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "detailed_bsod",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://support.microsoft.com/en-us/servicing/os/windows-server/2017/01/stop-error-information-isn-t-displayed-on-the-blue-screen-in-windows"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDetailedBsod"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDetailedBsod"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\CrashControl",
                RegistryKey = "DisplayParameters",
                EnabledValue = 1,
                RiskLevel = 1,
                RequiresRestart = true
            });

            TweakCategories.Add(category);
        }

        private void LoadWindowsUpdateTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameWindowsUpdateControl"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionControlDriverDeliveryAndUseA"),
                Icon = "\uE895"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_automatic_driver_updates",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Small,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-update"),
                Name = L.Get("Tweaks:CategoryOrTweakNameExcludeDriversFromWindowsUpdate"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionPreventsWindowsUpdateQualityUpdatesFrom"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate",
                RegistryKey = "ExcludeWUDriversInQualityUpdate",
                EnabledValue = 1,
                RiskLevel = 3,
                RequiresRestart = true
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = ManualUpdatesId,
                Evidence = TweakEvidence.Documented, Cost = TweakCost.High,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/deployment/update/waas-wu-settings"),
                Name = L.Get("Tweaks:ManualUpdatesName"),
                Description = L.Get("Tweaks:ManualUpdatesDescription"),
                Type = TweakType.Registry,
                RiskLevel = 3,
                RequiresRestart = true
            });

            TweakCategories.Add(category);
        }

        // AUOptions 2 = notify before download and install. NoAutoUpdate has to be absent: 1 would silence the notifications too.
        private static readonly RegistryValueChange[] ManualUpdatePolicies =
        [
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "AUOptions", 2),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate", null)
        ];

        private static readonly RegistryValueChange[] SecurityUpdatePreset =
        [
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "AUOptions", 2),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate", 0),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferFeatureUpdates", 1),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferFeatureUpdatesPeriodInDays", 90)
        ];

        private const string ExplorerPolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        private const string AiSettingsPage = "aicomponents";
        private const string PaintPolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint";

        private static readonly RegistryValueChange[] WindowsAiPolicies =
        [
            new(ExplorerPolicies, "SettingsPageVisibility", "hide:" + AiSettingsPage, Microsoft.Win32.RegistryValueKind.String),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\WindowsNotepad", "DisableAIFeatures", 1),
            new(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "AllowRecallEnablement", 0),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableClickToDo", 1),
            new(PaintPolicies, "DisableCocreator", 1),
            new(PaintPolicies, "DisableGenerativeFill", 1),
            new(PaintPolicies, "DisableImageCreator", 1)
        ];

        internal static string? WithAiSettingsPageHidden(object? current)
        {
            if (current is null || current is string { Length: 0 }) return "hide:" + AiSettingsPage;
            if (current is not string value) return null;

            var colon = value.IndexOf(':');
            if (colon < 0) return null;
            var prefix = value[..colon];
            var entries = value[(colon + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries);
            bool IsAi(string entry) => entry.Trim().Equals(AiSettingsPage, StringComparison.OrdinalIgnoreCase);
            if (prefix.Equals("hide", StringComparison.OrdinalIgnoreCase))
                return entries.Any(IsAi) ? value : value.TrimEnd(';') + (entries.Length == 0 ? "" : ";") + AiSettingsPage;
            if (!prefix.Equals("showonly", StringComparison.OrdinalIgnoreCase) || entries.Length == 0) return null;
            if (!entries.Any(IsAi)) return value;
            var others = entries.Where(entry => !IsAi(entry)).ToList();
            return others.Count > 0 ? value[..(colon + 1)] + string.Join(";", others) : null;
        }

        internal static RegistryValueChange[] WindowsAiChanges() =>
            WindowsAiChanges(RegistryService.Instance.GetRegistryValue(ExplorerPolicies, "SettingsPageVisibility"));

        private static RegistryValueChange[] WindowsAiChanges(object? current)
        {
            var changes = (RegistryValueChange[])WindowsAiPolicies.Clone();
            changes[0] = changes[0] with { Value = WithAiSettingsPageHidden(current) };
            return changes;
        }

        private static Task<string?> ApplyWindowsAiAsync()
        {
            var registry = RegistryService.Instance;
            var original = registry.ReadValue(ExplorerPolicies, "SettingsPageVisibility");
            var changes = WindowsAiChanges(original.Value);
            return changes[0].Value is not null
                ? registry.ApplyValuesWithDetailsAsync(changes, original)
                : Task.FromResult<string?>(L.Get("Tweaks:AiVisibilityConflict"));
        }

        private static readonly RegistryValueChange[] TelemetryPolicies =
        [
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DoNotShowFeedbackNotifications", 1),
            new(@"HKEY_CURRENT_USER\Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0),
            new(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 4)
        ];

        private const string ContentDelivery = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

        private static readonly RegistryValueChange[] ConsumerContentPolicies =
        [
            // Honoured only by Enterprise and Education; the per-user values below cover Home and Pro.
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1),
            new(ContentDelivery, "SilentInstalledAppsEnabled", 0),
            new(ContentDelivery, "SystemPaneSuggestionsEnabled", 0),
            new(ContentDelivery, "SoftLandingEnabled", 0),
            new(ContentDelivery, "SubscribedContent-338388Enabled", 0),
            new(ContentDelivery, "SubscribedContent-338389Enabled", 0),
            new(ContentDelivery, "SubscribedContent-353694Enabled", 0),
            new(ContentDelivery, "SubscribedContent-353696Enabled", 0),
            new(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0),
            new(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_IrisRecommendations", 0)
        ];

        private static readonly RegistryValueChange[] BingSearchPolicies =
        [
            new(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1),
            new(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0),
            new(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0)
        ];

        private const string UserGpuPreferences = @"HKEY_CURRENT_USER\Software\Microsoft\DirectX\UserGpuPreferences";
        private const string GameConfigStore = @"HKEY_CURRENT_USER\System\GameConfigStore";

        /// <summary>The settings windowed and borderless games need to reach independent flip.</summary>
        private static RegistryValueChange[] FlipModelChanges() =>
        [
            new(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2),
            new(UserGpuPreferences, "DirectXUserGlobalSettings", WithDirectXSetting(
                RegistryService.Instance.GetRegistryValue(UserGpuPreferences, "DirectXUserGlobalSettings") as string,
                "SwapEffectUpgradeEnable", "1"), Microsoft.Win32.RegistryValueKind.String),
            new(GameConfigStore, "GameDVR_FSEBehaviorMode", 0),
            new(GameConfigStore, "GameDVR_HonorUserFSEBehaviorMode", 0),
            // Multiplane overlay and Game Mode have their own controls.
            new(GameConfigStore, "GameDVR_DXGIHonorFSEWindowsCompatible", 0)
        ];

        /// <summary>Sets one "Name=Value;" entry and keeps the other settings Windows stores in the same string, in place.</summary>
        internal static string WithDirectXSetting(string? settings, string name, string value)
        {
            var entries = (settings ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var index = entries.FindIndex(entry => entry.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase));
            if (index >= 0) entries[index] = $"{name}={value}";
            else entries.Add($"{name}={value}");
            return string.Concat(entries.Select(entry => entry + ";"));
        }

        private static readonly RegistryValueChange[] DeviceCoInstallerPolicies =
        [
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching", "SearchOrderConfig", 0),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Device Installer", "DisableCoInstallers", 1)
        ];

        private static readonly RegistryValueChange[] NotificationPolicies =
        [
            new(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Explorer", "DisableNotificationCenter", 1),
            new(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled", 0)
        ];

        private static readonly RegistryValueChange[] ActivityHistoryPolicies =
        [
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0),
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0)
        ];

        private static readonly RegistryValueChange[] MouseAccelerationOff =
        [
            new(@"HKEY_CURRENT_USER\Control Panel\Mouse", "MouseSpeed", "0", Microsoft.Win32.RegistryValueKind.String),
            new(@"HKEY_CURRENT_USER\Control Panel\Mouse", "MouseThreshold1", "0", Microsoft.Win32.RegistryValueKind.String),
            new(@"HKEY_CURRENT_USER\Control Panel\Mouse", "MouseThreshold2", "0", Microsoft.Win32.RegistryValueKind.String)
        ];

        // Group Policy → Power Management, from Windows' Power.admx. AC (plugged in) only: battery keeps the Windows behaviour.
        private const string PowerPolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Power\PowerSettings\";

        private static readonly RegistryValueChange[] NoAutoSleepPolicies =
        [
            new(PowerPolicies + "29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA", "ACSettingIndex", 0), // system sleep timeout: never
            new(PowerPolicies + "9D7815A6-7EE4-497E-8888-515A05F02364", "ACSettingIndex", 0), // system hibernate timeout: never
            new(PowerPolicies + "94ac6d29-73ce-41a6-809f-6363ba21b47e", "ACSettingIndex", 0), // turn off hybrid sleep
            new(PowerPolicies + "6738E2C4-E8A5-4A42-B16A-E040E769756E", "ACSettingIndex", 0), // turn off the hard disk: never
            new(PowerPolicies + "E69653CA-CF7F-4F05-AA73-CB833FA90AD4", "ACSettingIndex", 0), // Energy Saver threshold: never automatic
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Power\EnergySaver", "EnableEnergySaver", 0) // Energy Saver not forced always on
        ];

        private static readonly RegistryValueChange[] DisableSleepPolicies =
        [
            new(PowerPolicies + "abfc2519-3608-4c2a-94ea-171b0ed546ab", "ACSettingIndex", 0), // standby states S1-S3 not allowed
            new(PowerPolicies + "96996BC0-AD50-47EC-923B-6F41874DD9EB", "ACSettingIndex", 0), // sleep button: do nothing
            new(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FlyoutMenuSettings", "ShowSleepOption", 0)
        ];

        // Browser policies (machine-wide); each browser reads only its own key, so absent browsers are unaffected.
        private const string ChromePolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Google\Chrome";
        private const string EdgePolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge";
        private const string BravePolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave";
        private const string FirefoxPolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Mozilla\Firefox";
        private const string VivaldiPolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Vivaldi";
        private const string ChromiumPolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Chromium";
        // Google-built Chromium policies; Edge has its own names, so it is listed separately.
        private static readonly string[] ChromiumFamily = [ChromePolicies, BravePolicies, VivaldiPolicies, ChromiumPolicies];

        private static IEnumerable<RegistryValueChange> ForChromiumFamily(string valueName, object value,
            Microsoft.Win32.RegistryValueKind kind = Microsoft.Win32.RegistryValueKind.DWord) =>
            ChromiumFamily.Select(key => new RegistryValueChange(key, valueName, value, kind));

        private static readonly RegistryValueChange[] BrowserPrivacyPolicies =
        [
            // Checked in edge://policy and chrome://policy on an unmanaged PC (2026-12-04): Chrome, Vivaldi and Chromium block
            // MetricsReportingEnabled, Edge blocks SmartScreen, so those are left out (Chrome's value stays: 1.10.0 users restore it).
            new(ChromePolicies, "MetricsReportingEnabled", 0),
            new(BravePolicies, "MetricsReportingEnabled", 0),
            .. ForChromiumFamily("BlockThirdPartyCookies", 1),
            .. ForChromiumFamily("UrlKeyedAnonymizedDataCollectionEnabled", 0),
            .. ForChromiumFamily("DomainReliabilityAllowed", 0),
            .. ForChromiumFamily("SpellCheckServiceEnabled", 0),
            new(ChromePolicies, "FeedbackSurveysEnabled", 0),
            new(ChromePolicies, "AlternateErrorPagesEnabled", 0),
            new(EdgePolicies, "DiagnosticData", 0),
            new(EdgePolicies, "PersonalizationReportingEnabled", 0),
            new(EdgePolicies, "EdgeShoppingAssistantEnabled", 0),
            new(EdgePolicies, "ShowRecommendationsEnabled", 0),
            new(EdgePolicies, "BlockThirdPartyCookies", 1),
            new(BravePolicies, "BraveP3AEnabled", 0),
            new(BravePolicies, "BraveStatsPingEnabled", 0),
            new(FirefoxPolicies, "DisableTelemetry", 1),
            new(FirefoxPolicies, "DisableFirefoxStudies", 1)
        ];

        private static readonly RegistryValueChange[] BrowserBackgroundPolicies =
        [
            .. ForChromiumFamily("BackgroundModeEnabled", 0),
            new(ChromePolicies, "HighEfficiencyModeEnabled", 1),
            new(BravePolicies, "HighEfficiencyModeEnabled", 1),
            new(VivaldiPolicies, "HighEfficiencyModeEnabled", 1),
            new(EdgePolicies, "BackgroundModeEnabled", 0),
            new(EdgePolicies, "StartupBoostEnabled", 0),
            new(EdgePolicies, "SleepingTabsEnabled", 1)
        ];

        private static readonly RegistryValueChange[] BrowserSecurityPolicies =
        [
            .. ForChromiumFamily("DnsOverHttpsMode", "automatic", Microsoft.Win32.RegistryValueKind.String),
            .. ForChromiumFamily("HttpsUpgradesEnabled", 1),
            .. ForChromiumFamily("BlockExternalExtensions", 1),
            new(ChromePolicies, "PasswordLeakDetectionEnabled", 1),
            new(EdgePolicies, "DnsOverHttpsMode", "automatic", Microsoft.Win32.RegistryValueKind.String),
            new(EdgePolicies, "BlockExternalExtensions", 1),
            new(EdgePolicies, "TyposquattingCheckerEnabled", 1)
        ];

        /// <summary>Empty in the app: lets a test run a whole group on keys of its own.</summary>
        internal static Dictionary<string, IReadOnlyList<RegistryValueChange>> TestGroups { get; } = [];

        internal static IReadOnlyList<RegistryValueChange> GetCompositeRegistryChanges(string id) => id switch
        {
            "power_policy_no_auto_sleep" => NoAutoSleepPolicies,
            "power_policy_disable_sleep" => DisableSleepPolicies,
            "disable_mouse_acceleration" => MouseAccelerationOff,
            "windows_update_security_preset" => SecurityUpdatePreset,
            ManualUpdatesId => ManualUpdatePolicies,
            "disable_windows_ai_policies" => WindowsAiPolicies,
            "disable_device_coinstallers" => DeviceCoInstallerPolicies,
            "disable_notifications_calendar" => NotificationPolicies,
            "disable_activity_history" => ActivityHistoryPolicies,
            "disable_telemetry" => TelemetryPolicies,
            "disable_consumer_content" => ConsumerContentPolicies,
            "disable_bing_search" => BingSearchPolicies,
            "optimize_flip_model" => FlipModelChanges(),
            "hide_explorer_history" =>
            [
                new(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer", "ShowRecent", 0),
                new(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer", "ShowFrequent", 0)
            ],
            NvidiaMemoryTweak.Id => NvidiaMemoryTweak.Changes(),
            SecurityTweaks.CpuMitigationsId => SecurityTweaks.Changes(id),
            "browser_privacy_policies" => BrowserPrivacyPolicies,
            "browser_no_background" => BrowserBackgroundPolicies,
            "browser_security_policies" => BrowserSecurityPolicies,
            _ => TestGroups.GetValueOrDefault(id, [])
        };

        private void LoadVisualEffectsPerformanceTweaks()
        {
            var category = new TweakCategory
            {
                Name = L.Get("Tweaks:CategoryOrTweakNameVisualEffectsPerformance"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionOptimizeVisualEffectsForBetterPerformance"),
                Icon = "\uE790"
            };

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_animations",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-systemparametersinfoa"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableWindowAnimations"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesWindowAnimationsForFasterUI"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\Control Panel\Desktop\WindowMetrics",
                RegistryKey = "MinAnimate",
                EnabledValue = "0", // Disabled
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "disable_transparency",
                Evidence = TweakEvidence.Documented, Cost = TweakCost.Free,
                DocumentationUri = new("https://learn.microsoft.com/en-us/windows/apps/design/style/acrylic"),
                Name = L.Get("Tweaks:CategoryOrTweakNameDisableWindowTransparency"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionDisablesWindowTransparencyEffectsToImprove"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                RegistryKey = "EnableTransparency",
                EnabledValue = 0, // Disabled
                RiskLevel = 1
            });

            category.Tweaks.Add(new PerformanceTweak
            {
                Id = "optimize_visual_effects",
                Evidence = TweakEvidence.Anecdotal, Cost = TweakCost.Small,
                Name = L.Get("Tweaks:CategoryOrTweakNameOptimizeForPerformance"),
                Description = L.Get("Tweaks:CategoryOrTweakDescriptionSetsVisualEffectsToAdjustFor"),
                Type = TweakType.Registry,
                RegistryPath = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects",
                RegistryKey = "VisualFXSetting",
                EnabledValue = 2, // Best performance
                RiskLevel = 1
            });

            TweakCategories.Add(category);
        }

        public async Task<bool> ApplyTweakAsync(PerformanceTweak tweak, bool targetEnabled) =>
            await ApplyTweakWithDetailsAsync(tweak, targetEnabled) is null;

        /// <param name="securityConfirmed">The user has just confirmed this one tweak; without it a tweak that lowers security is never turned on.</param>
        internal async Task<string?> ApplyTweakWithDetailsAsync(PerformanceTweak tweak, bool targetEnabled, bool securityConfirmed = false)
        {
            if (tweak.LowersSecurity && targetEnabled && !securityConfirmed) return L.Get("Tweaks:LowerSecurityOnlyByHand");
            if (!BuildAllows(tweak, targetEnabled)) return L.Get("Tweaks:WindowsBuildUnavailable");
            var restoring = !targetEnabled && HasBackup(tweak);
            var unsaved = restoring ? await UnsavedTargetsAsync(tweak) : [];
            var error = await ApplyCoreAsync(tweak, targetEnabled);
            RefreshBackupState(); // Failed or cancelled mutations can still leave a recovery backup.
            if (error is null)
            {
                MarkApplied(tweak.Id, targetEnabled);
                tweak.IsEnabled = targetEnabled;
                tweak.IsPartiallyApplied = false;
                // The saved original can be the tweak's own value, when something else had set it first.
                if (restoring) await RefreshTweakStateAsync(tweak);
                if (tweak.RequiresRestart && (targetEnabled || restoring && !tweak.IsEnabled))
                {
                    tweak.IsRestartPending = true;
                    RestartVerificationService.Instance.TrackTweak(tweak.Id, targetEnabled);
                }
                return restoring && (tweak.IsEnabled || unsaved.Count > 0)
                    ? string.Join(Environment.NewLine, unsaved.Select(change => $"{change.KeyPath} · {change.ValueName}").Prepend(L.Get("Tweaks:RestoredButStillOn")))
                    : null;
            }

            var recovery = HasIncompleteRollback(tweak) ? L.Get("Tweaks:RegistryRollbackIncomplete")
                : !targetEnabled && HasBackup(tweak) ? L.Get("Tweaks:RegistryBackupRetained") : string.Empty;
            return recovery.Length == 0 || recovery == error ? error : error + Environment.NewLine + recovery;
        }

        /// <summary>Values that already are what the tweak wants without a backup here, so a restore leaves them in effect.</summary>
        private static async Task<List<RegistryValueChange>> UnsavedTargetsAsync(PerformanceTweak tweak)
        {
            var targets = tweak.Id == "disable_windows_ai_policies" ? WindowsAiChanges()
                : tweak.Type == TweakType.NetworkAdapter
                    ? NetworkAdapterService.Selected(await ReadAdaptersAsync()).SelectMany(adapter => adapter.Changes)
                    : GetCompositeRegistryChanges(tweak.Id);
            var registry = RegistryService.Instance;
            return targets.Where(change => change.Value is not null && registry.Matches(change)
                && !registry.HasBackup(change.KeyPath, change.ValueName)).ToList();
        }

        internal static bool BuildAllows(PerformanceTweak tweak, bool enable) =>
            tweak.Applicability is not { } support || support.Supports(Environment.OSVersion.Version.Build) ||
            !enable && HasBackup(tweak);

        /// <summary>A protection that another tool turned off has no saved value here: restoring nothing must not look like turning it back on.</summary>
        internal static string MissingBackup(PerformanceTweak tweak, bool enable, Func<PerformanceTweak, bool> hasBackup) =>
            tweak.LowersSecurity && !enable && !hasBackup(tweak) ? L.Get("Tweaks:NoBackupAvailable") : string.Empty;

        internal static string ConflictReason(PerformanceTweak tweak, bool enable = false)
        {
            if (enable && tweak.Id == "disable_windows_ai_policies" && WindowsAiChanges()[0].Value is null)
                return L.Get("Tweaks:AiVisibilityConflict");
            if (enable && tweak.LowersSecurity && SecurityTweaks.BlockReason(tweak.Id) is { Length: > 0 } blocked) return blocked;

            var registry = RegistryService.Instance;
            var graphics = TroubleshootingFixes.GraphicsDrivers;
            if (enable && (tweak.Id == TroubleshootingFixes.HagsOffId || tweak.Id == "optimize_flip_model")
                && TroubleshootingFixes.HwSchModeTaken(tweak.Id, graphics, "HwSchMode"))
                return L.Format("Devices:TroubleshootingHagsConflict", L.Get("Tweaks:CategoryOrTweakNameOptimizeFlipModel"));
            if (WindowsUpdatePresetService.IncludesRegistryValue(tweak.RegistryPath, tweak.RegistryKey) &&
                WindowsUpdatePresetService.Instance.HasAnySnapshot)
                return L.Get("Tweaks:TogglePresetConflict");

            var other = OtherFullscreenValue(tweak.Id);
            if (other is null) return string.Empty;
            var last = registry.LastVerifiedWrite(GameConfigStore, "GameDVR_FSEBehaviorMode");
            var ownerValue = last?.Value ?? registry.GetRegistryValue(GameConfigStore, "GameDVR_FSEBehaviorMode");
            return Equals(ownerValue, other) &&
                (last is not null || registry.IsAtOriginal(GameConfigStore, "GameDVR_FSEBehaviorMode") == false)
                ? L.Get("Tweaks:FullscreenTweakConflict") : string.Empty;
        }

        internal static int? OtherFullscreenValue(string id) => id switch
        {
            "disable_fullscreen_optimizations" => 0,
            "optimize_flip_model" => 2,
            _ => null
        };

        private static readonly SemaphoreSlim FullscreenOperation = new(1, 1);

        private static async Task<string?> ApplyCoreAsync(PerformanceTweak tweak, bool enable)
        {
            if (OtherFullscreenValue(tweak.Id) is null) return await ApplyCore(tweak, enable);
            if (!FullscreenOperation.Wait(0)) return L.Get("Tweaks:TweakOperationBusy");
            try { return await ApplyCore(tweak, enable); }
            finally { FullscreenOperation.Release(); }
        }

        private static async Task<string?> ApplyCore(PerformanceTweak tweak, bool enable)
        {
            var conflict = ConflictReason(tweak, enable);
            if (conflict.Length > 0) return conflict;
            if (MissingBackup(tweak, enable, HasBackup) is { Length: > 0 } missing) return missing;

            var registry = RegistryService.Instance;
            if (enable && tweak.Id == "disable_windows_ai_policies") return await ApplyWindowsAiAsync();
            if (!enable && !HasBackup(tweak))
            {
                // Nothing to put back: fine when the tweak is already off, but not when something else turned it on.
                return await Instance.IsInEffectAsync(tweak) ? L.Get("Tweaks:NoBackupAvailable") : null;
            }
            if (tweak.Id == NvidiaMemoryTweak.Id || tweak.Id == "optimize_network_for_gaming")
            {
                var nvidia = tweak.Id == NvidiaMemoryTweak.Id;
                var targets = nvidia
                    ? enable ? NvidiaMemoryTweak.Changes() : NvidiaMemoryTweak.BackedUpChanges()
                    : enable ? NetworkAdapterService.PresetChanges() : NetworkAdapterService.BackedUpChanges();
                if (enable && targets.Count == 0)
                    return L.Get(nvidia ? "Tweaks:NvidiaContiguousMemoryUnavailable" : "Tweaks:NetworkPresetNoSupportedAdapters");
                return enable ? await registry.ApplyValuesWithDetailsAsync(targets) : await registry.RestoreValuesWithDetailsAsync(targets);
            }

            var changes = GetCompositeRegistryChanges(tweak.Id);
            if (tweak.Id == ManualUpdatesId)
                return await WindowsUpdatePresetService.Instance.RunExclusiveAsync(
                    presetSnapshot => SetManualUpdatesAsync(registry, enable, presetSnapshot));
            if (changes.Count > 0)
                return enable
                    ? await registry.ApplyValuesWithDetailsAsync(changes)
                    // Values added to a tweak after it was applied were never changed; the caller says so if they are still set.
                    : await registry.RestoreValuesWithDetailsAsync(changes
                        .Where(change => registry.HasBackup(change.KeyPath, change.ValueName)).ToList(), changes);

            if (tweak.Id == "disable_hibernation")
                return await HibernationService.Instance.SetDisabledWithDetailsAsync(enable);

            var operation = tweak.Id switch
            {
                "disable_cpu_throttling" => enable
                    ? PowerService.Instance.ApplyProcessorSettingAsync(tweak.Id, "PROCTHROTTLEMIN", 100)
                    : PowerService.Instance.RestoreProcessorSettingAsync(tweak.Id),
                "disable_core_parking" => enable
                    ? PowerService.Instance.ApplyProcessorSettingAsync(tweak.Id, "CPMINCORES", 100)
                    : PowerService.Instance.RestoreProcessorSettingAsync(tweak.Id),
                "high_performance_power_plan" => enable
                    ? PowerService.Instance.ApplyPerformancePlanAsync(null)
                    : PowerService.Instance.RestorePowerPlanAsync(),
                _ => null
            };
            if (operation is not null) return await operation ? null : L.Get("Tweaks:TweakVerificationFailed");
            if (tweak.Id == "disable_sysmain") return await ApplyServiceTweakAsync(tweak, "SysMain", enable);
            if (tweak.Id == "disable_windows_search") return await ApplyServiceTweakAsync(tweak, "WSearch", enable);
            return await registry.ApplyTweakWithDetailsAsync(tweak, enable);
        }

        internal const string ManualUpdatesId = "manual_windows_updates";

        /// <summary>Its values belong to the Windows Update presets too, so it works over an applied preset instead of being blocked by it.</summary>
        internal static async Task<string?> SetManualUpdatesAsync(RegistryService registry, bool enable, bool presetSnapshot,
            IReadOnlyList<RegistryValueChange>? changes = null, IReadOnlyList<RegistryValueChange>? disabledMode = null)
        {
            // Tests pass their own locations; the app never does.
            changes ??= ManualUpdatePolicies;
            disabledMode ??= [.. WindowsUpdatePresetService.ExpectedRegistryValues(WindowsUpdatePreset.Disabled)
                .Where(change => change.Value is not null)];
            // Disabled mode also stops the services and tasks: the switch alone could not bring the notifications back.
            if (disabledMode.All(registry.Matches))
                return L.Get("Tweaks:ManualUpdatesDisabledMode");

            if (enable) return await registry.ApplyValuesWithDetailsAsync(changes, overPreset: true);

            var originals = changes.Select(change => registry.ReadOriginalValue(change.KeyPath, change.ValueName))
                .OfType<RegistryValueChange>().ToList();
            // Without a preset the plain restore is right, unless it would leave the switch on.
            if (originals.Count == 0) return L.Get("Tweaks:NoBackupAvailable");
            var originalIsManual = changes.All(change => originals.Any(original =>
                original.ValueName == change.ValueName && RegistryService.MatchesValue(original, change)));
            if (!presetSnapshot && !originalIsManual)
                return await registry.RestoreValuesWithDetailsAsync(changes
                    .Where(change => registry.HasBackup(change.KeyPath, change.ValueName)).ToList(), changes);

            // With a preset applied a restore would drop backups the preset needs: write the old values and keep them.
            // If those were already manual, "off" means removing the policy; the backup still brings them back.
            return await registry.ApplyValuesWithDetailsAsync(
                originalIsManual ? changes.Select(change => change with { Value = null }).ToList() : originals,
                overPreset: true);
        }

        private static async Task<string?> ApplyServiceTweakAsync(PerformanceTweak tweak, string serviceName, bool disable)
        {
            var registry = RegistryService.Instance;
            if (disable)
            {
                registry.CreateBackup([tweak]);
                var result = await PowerShellService.Instance.ExecuteScriptAsync($$"""
                    $ErrorActionPreference = 'Stop'
                    Set-Service -Name '{{serviceName}}' -StartupType Disabled
                    Stop-Service -Name '{{serviceName}}' -Force -ErrorAction SilentlyContinue
                    """, requireAdministrator: true, timeout: TimeSpan.FromMinutes(2));
                var success = result.Success
                    && Equals(registry.GetRegistryValue(tweak.RegistryPath, tweak.RegistryKey), 4)
                    && IsServiceStopped(serviceName);
                // Off the UI thread: the restore can wait on a UAC prompt for up to two minutes.
                if (!success) await Task.Run(() => registry.RestoreRegistryValue(tweak.RegistryPath, tweak.RegistryKey, tweak.EnabledValue));
                return success ? null : RegistryService.VerificationError(result);
            }

            var restoreError = await registry.ApplyTweakWithDetailsAsync(tweak, enable: false);
            if (restoreError is not null) return restoreError;
            var start = Convert.ToInt32(registry.GetRegistryValue(tweak.RegistryPath, tweak.RegistryKey) ?? 4);
            if (start != 4)
                await PowerShellService.Instance.ExecuteScriptAsync(
                    $"Start-Service -Name '{serviceName}' -ErrorAction SilentlyContinue",
                    requireAdministrator: true,
                    timeout: TimeSpan.FromMinutes(2));
            return null;
        }

        /// <summary>Asks the service manager directly: a PowerShell Get-Service cost about half a second on every tweak refresh.</summary>
        internal static bool IsServiceStopped(string serviceName)
        {
            // SC_MANAGER_CONNECT and SERVICE_QUERY_STATUS need no elevation; a missing service is not "stopped".
            var manager = OpenSCManagerW(null, null, 1);
            if (manager == IntPtr.Zero) return false;
            var service = OpenServiceW(manager, serviceName, 4);
            try
            {
                var status = new int[7]; // SERVICE_STATUS; dwCurrentState is the second field, SERVICE_STOPPED = 1
                return service != IntPtr.Zero && QueryServiceStatus(service, status) && status[1] == 1;
            }
            finally
            {
                if (service != IntPtr.Zero) CloseServiceHandle(service);
                CloseServiceHandle(manager);
            }
        }

        [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr OpenSCManagerW(string? machine, string? database, int access);
        [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr OpenServiceW(IntPtr manager, string name, int access);
        [System.Runtime.InteropServices.DllImport("advapi32.dll")]
        private static extern bool QueryServiceStatus(IntPtr service, [System.Runtime.InteropServices.Out] int[] status);
        [System.Runtime.InteropServices.DllImport("advapi32.dll")]
        private static extern bool CloseServiceHandle(IntPtr handle);

        // All of them: the old preset backed up every value it wrote. Some alone belong to single switches,
        // and restoring the preset over those would only report a failure.
        internal static bool HasLegacyPresetBackup(RegistryService registry, IReadOnlyList<RegistryValueChange> preset) =>
            preset.All(change => registry.HasBackup(change.KeyPath, change.ValueName));

        public async Task<(int restored, int failed, string? windowsUpdateError)> RestoreAllTweaksAsync()
        {
            var restored = 0;
            var failed = 0;
            string? windowsUpdateError = null;
            // The preset first: it shares values with single tweaks (driver updates, device metadata), and restoring
            // those first would drop the shared backups the preset needs.
            var windowsUpdate = WindowsUpdatePresetService.Instance;
            var windowsUpdateRestored = false;
            if (windowsUpdate.HasAnySnapshot)
            {
                var result = await windowsUpdate.RestoreAsync();
                if (result.Success)
                {
                    restored++;
                    windowsUpdateRestored = true;
                }
                else
                {
                    failed++;
                    windowsUpdateError = result.Error ?? string.Empty;
                }
            }
            else
            {
                var legacyPreset = GetCompositeRegistryChanges("windows_update_security_preset");
                if (HasLegacyPresetBackup(RegistryService.Instance, legacyPreset))
                {
                    if (await RegistryService.Instance.RestoreValuesAsync(legacyPreset, legacyPreset)) restored++; else failed++;
                }
            }

            foreach (var tweak in ManagedTweaks
                .Where(tweak => HasBackup(tweak) && ConflictReason(tweak).Length == 0).ToList())
            {
                if (!HasBackup(tweak)) continue;
                if (windowsUpdateError is not null && (tweak.Id == ManualUpdatesId ||
                    WindowsUpdatePresetService.IncludesRegistryValue(tweak.RegistryPath, tweak.RegistryKey)))
                    continue;

                if (await ApplyCoreAsync(tweak, false) is null)
                {
                    MarkApplied(tweak.Id, false);
                    restored++;
                    if (tweak.RequiresRestart)
                    {
                        tweak.IsRestartPending = true;
                        RestartVerificationService.Instance.TrackTweak(tweak.Id, false);
                    }
                }
                else failed++;
            }

            var battery = await BatterySaverService.Instance.RestoreAllAsync();
            restored += battery.Restored;
            failed += battery.Failed;
            // The per-program exceptions lower security too, and belong to no tweak in the list.
            foreach (var program in SecurityTweaks.CfgPrograms())
                if (await SecurityTweaks.RestoreCfgAsync(program) is null) restored++; else failed++;

            if (windowsUpdateRestored)
            {
                var preset = await windowsUpdate.DetectAsync();
                if (preset is WindowsUpdatePreset.Default or WindowsUpdatePreset.Disabled)
                    RestartVerificationService.Instance.TrackWindowsUpdate(preset);
            }

            await RefreshTweakStatesAsync();
            RefreshBackupState();
            return (restored, failed, windowsUpdateError);
        }

        internal static bool HasIncompleteRollback(PerformanceTweak tweak)
        {
            var registry = RegistryService.Instance;
            var changes = tweak.Id == NvidiaMemoryTweak.Id
                ? NvidiaMemoryTweak.BackedUpChanges() : GetCompositeRegistryChanges(tweak.Id);
            return changes.Count > 0
                ? changes.Any(change => registry.HasIncompleteRollback(change.KeyPath, change.ValueName))
                : registry.HasIncompleteRollback(tweak.RegistryPath, tweak.RegistryKey);
        }

        public static bool HasBackup(PerformanceTweak tweak)
        {
            if (tweak.Id == NvidiaMemoryTweak.Id) return NvidiaMemoryTweak.BackedUpChanges().Count > 0;
            var changes = GetCompositeRegistryChanges(tweak.Id);
            if (changes.Count > 0)
                return changes.Any(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName)
                    && !TroubleshootingFixes.HwSchModeTaken(tweak.Id, change.KeyPath, change.ValueName));

            return tweak.Id switch
            {
                "disable_cpu_throttling" or "disable_core_parking" or "high_performance_power_plan" =>
                    PowerService.Instance.HasBackup(tweak.Id),
                "disable_hibernation" => HibernationService.Instance.HasBackup,
                "optimize_network_for_gaming" => NetworkAdapterService.BackedUpChanges().Count > 0,
                _ => RegistryService.Instance.HasBackup(tweak.RegistryPath, tweak.RegistryKey)
                    && !TroubleshootingFixes.HwSchModeTaken(tweak.Id, tweak.RegistryPath, tweak.RegistryKey)
            };
        }

        /// <summary>
        /// Tweaks TweakHub applied (their undo backup is still there) that are no longer fully in effect, whoever changed
        /// the values. Reapplying keeps the first backup, so restoring still returns the original.
        /// </summary>
        public List<PerformanceTweak> RevertedTweaks()
        {
            var applied = JsonStore.Load<HashSet<string>>(AppliedTweaksPath);
            return TweakCategories.SelectMany(category => category.Tweaks)
                .Where(tweak => IsReverted(tweak, applied.Contains(tweak.Id), HasBackup)).ToList();
        }

        // A backup alone is not proof: the Backup button and cancelled applies create one too, so the user's own
        // successful apply is recorded.
        internal static bool IsReverted(PerformanceTweak tweak, bool appliedByUser, Func<PerformanceTweak, bool> hasBackup) =>
            appliedByUser && !tweak.LowersSecurity && tweak.IsAvailable && !tweak.IsEnabled
            && (!tweak.IsPartiallyApplied || tweak.IsPartiallyReverted) && hasBackup(tweak);

        /// <summary>
        /// Whether a target TweakHub wrote last is gone. Without this a group is also half applied when a new version adds
        /// a value to it, a second adapter is plugged in, or another tweak took over a shared value.
        /// </summary>
        internal static bool IsWrittenValueGone(RegistryValueChange target, RegistryService registry) =>
            registry.LastVerifiedWrite(target.KeyPath, target.ValueName) is { } last
            && RegistryService.MatchesValue(last, target) && !registry.Matches(target);

        internal static string AppliedTweaksPath { get; set; } = Path.Combine(AppDataPath.UndoPath, "applied-tweaks.json");

        internal static void MarkApplied(string id, bool applied)
        {
            try
            {
                var ids = JsonStore.Load<HashSet<string>>(AppliedTweaksPath);
                if (applied ? ids.Add(id) : ids.Remove(id)) JsonStore.Save(AppliedTweaksPath, ids);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only the reverted-tweaks banner depends on this file; the change itself already succeeded.
            }
        }

        public async Task LoadWithStatesAsync()
        {
            if (TweakCategories.Count == 0) LoadTweaks();
            await RefreshTweakStatesAsync();
        }

        public async Task RefreshTweakStatesAsync()
        {
            var power = await ReadPowerStatesAsync();
            var stopped = await ReadStoppedServicesAsync();
            var adapters = await ReadAdaptersAsync();
            ApplyStates(power, stopped, adapters);
        }

        /// <summary>Whether Windows has the tweak's values now; also updates its switch.</summary>
        internal async Task<bool> IsInEffectAsync(PerformanceTweak tweak)
        {
            await RefreshTweakStateAsync(tweak);
            // A service set to disabled can still be running until the next restart: its switch is off, its value is not.
            return tweak.IsEnabled || tweak.Id is "disable_sysmain" or "disable_windows_search" && RegistryService.Instance.CheckTweakStatus(tweak);
        }

        /// <summary>Reads one tweak's state again, without the slower reads the others need.</summary>
        internal async Task RefreshTweakStateAsync(PerformanceTweak tweak)
        {
            var power = tweak.Id is "disable_cpu_throttling" or "disable_core_parking" or "high_performance_power_plan"
                ? await ReadPowerStatesAsync() : new(false, false, false);
            HashSet<string> stopped = tweak.Id is "disable_sysmain" or "disable_windows_search" ? await ReadStoppedServicesAsync() : [];
            var adapters = tweak.Type == TweakType.NetworkAdapter ? await ReadAdaptersAsync() : [];
            ApplyStates(power, stopped, adapters, only: tweak);
        }

        // The reads behind the tweak states, one at a time so the splash screen can show each.
        internal static Task<PowerTweakStates> ReadPowerStatesAsync() => Task.Run(PowerService.Instance.GetTweakStates);
        internal static Task<HashSet<string>> ReadStoppedServicesAsync() =>
            Task.Run(() => new[] { "SysMain", "WSearch" }.Where(IsServiceStopped).ToHashSet());
        internal static Task<IReadOnlyList<NetworkAdapter>> ReadAdaptersAsync() => Task.Run(NetworkAdapterService.GetAdapters);

        /// <summary>Sets every tweak's state from the reads above and the registry; reports how many tweaks are done.</summary>
        internal void ApplyStates(PowerTweakStates power, HashSet<string> stopped, IReadOnlyList<NetworkAdapter> adapters,
            IProgress<(int Done, int Total)>? progress = null, PerformanceTweak? only = null)
        {
            var tweaks = only is null ? ManagedTweaks.ToList() : [only];
            var done = 0;
            foreach (var tweak in tweaks)
            {
                progress?.Report((done++, tweaks.Count));
                if (tweak.Applicability is not null)
                    tweak.UnavailableReason = BuildAllows(tweak, enable: false)
                        ? string.Empty : L.Get("Tweaks:WindowsBuildUnavailable");
                if (tweak.LowersSecurity)
                {
                    // Once changed here it must stay restorable, whatever policy arrives later.
                    var blocked = HasBackup(tweak) ? string.Empty : SecurityTweaks.BlockReason(tweak.Id);
                    tweak.UnavailableReason = blocked == L.Get("Tweaks:VbsMemoryIntegrityFirst") ? string.Empty : blocked;
                }
                if (tweak.Id == "disable_hibernation")
                {
                    tweak.UnavailableReason = HibernationService.Instance.UnavailableReason;
                    tweak.IsEnabled = HibernationService.Instance.IsDisabled;
                    tweak.IsPartiallyApplied = false;
                    continue;
                }
                if (tweak.Type == TweakType.NetworkAdapter)
                {
                    RefreshNetworkPreset(tweak, adapters);
                    continue;
                }

                var changes = tweak.Id == "disable_windows_ai_policies"
                    ? WindowsAiChanges() : GetCompositeRegistryChanges(tweak.Id);
                if (tweak.Id == NvidiaMemoryTweak.Id)
                {
                    tweak.UnavailableReason = string.Empty;
                    if (changes.Count == 0)
                    {
                        // Keep the switch on so the user can restore a backup after removing the last NVIDIA GPU.
                        tweak.IsEnabled = HasBackup(tweak);
                        tweak.IsPartiallyApplied = false;
                        if (!tweak.IsEnabled)
                            tweak.UnavailableReason = L.Get("Tweaks:NvidiaContiguousMemoryUnavailable");
                        continue;
                    }
                }
                if (tweak.Id == ManualUpdatesId)
                {
                    // One of its targets is "value absent", which the count below leaves out.
                    tweak.IsEnabled = changes.All(RegistryService.Instance.Matches);
                    tweak.IsPartiallyApplied = false;
                    continue;
                }
                if (changes.Count > 0)
                {
                    var matches = changes.Count(change => change.Value is not null && RegistryService.Instance.Matches(change));
                    tweak.IsEnabled = matches == changes.Count;
                    // Some targets are also Windows defaults (the GameDVR values of the flip tweak are 0 out of the box):
                    // only a group TweakHub changed and still has a backup for can be half applied.
                    tweak.IsPartiallyApplied = matches > 0 && matches < changes.Count && HasBackup(tweak);
                    tweak.IsPartiallyReverted = tweak.IsPartiallyApplied && changes.Any(change => IsWrittenValueGone(change, RegistryService.Instance));
                    continue;
                }

                tweak.IsPartiallyApplied = false;
                tweak.IsEnabled = tweak.Id switch
                {
                    "disable_cpu_throttling" => power.MaximumProcessorState,
                    "disable_core_parking" => power.NoCoreParking,
                    "high_performance_power_plan" => power.PerformancePlan,
                    "disable_sysmain" => RegistryService.Instance.CheckTweakStatus(tweak) && stopped.Contains("SysMain"),
                    "disable_windows_search" => RegistryService.Instance.CheckTweakStatus(tweak) && stopped.Contains("WSearch"),
                    _ => RegistryService.Instance.CheckTweakStatus(tweak)
                };
            }
            progress?.Report((tweaks.Count, tweaks.Count));
        }

        internal static void RefreshNetworkPreset(PerformanceTweak tweak, IReadOnlyList<NetworkAdapter> adapters)
        {
            var changes = NetworkAdapterService.Selected(adapters).SelectMany(adapter => adapter.Changes).ToList();
            var matches = changes.Count(change =>
                Equals(RegistryService.Instance.GetRegistryValue(change.KeyPath, change.ValueName), change.Value));
            var hasBackups = NetworkAdapterService.BackedUpChanges().Count > 0;
            tweak.IsEnabled = changes.Count > 0 && matches == changes.Count;
            tweak.IsPartiallyApplied = matches > 0 && matches < changes.Count && hasBackups;
            tweak.IsPartiallyReverted = tweak.IsPartiallyApplied && changes.Any(change => IsWrittenValueGone(change, RegistryService.Instance));
            // Values changed on an adapter that is gone or no longer supported must stay restorable.
            tweak.UnavailableReason = changes.Count > 0 || hasBackups
                ? string.Empty
                : L.Format("Tweaks:NetworkPresetUnavailable", adapters.Count == 0
                    ? L.Get("Tweaks:NetworkPresetNoAdapters")
                    : string.Join(", ", adapters.Select(adapter => adapter.Model)));
        }

        internal static WindowsUpdatePreset RecommendedWindowsUpdatePreset => WindowsUpdatePreset.Security;

        /// <summary>A claim with a source or a measurement, at little or no cost, that is neither a security trade nor a matter of taste.</summary>
        public static bool IsRecommended(PerformanceTweak tweak) => !tweak.LowersSecurity &&
            tweak.Evidence is TweakEvidence.Documented or TweakEvidence.Measured &&
            tweak.Cost is TweakCost.Free or TweakCost.Small &&
            tweak.Id is not ("optimize_network_for_gaming" // trades CPU and power for latency
                or "show_explorer_extensions" or "hide_explorer_history"
                or ManualUpdatesId); // the recommended Security mode already covers it

        /// <summary>The tweaks left to apply one by one over a preset: it owns the values it sets, so writing them again is refused.</summary>
        internal static List<PerformanceTweak> NotSetByPreset(IEnumerable<PerformanceTweak> tweaks, WindowsUpdatePreset preset)
        {
            var set = WindowsUpdatePresetService.ExpectedRegistryValues(preset).Where(change => change.Value is not null)
                .Select(change => RegistryService.BackupKey(change.KeyPath, change.ValueName))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return tweaks.Where(tweak => string.IsNullOrEmpty(tweak.RegistryPath) ||
                !set.Contains(RegistryService.BackupKey(tweak.RegistryPath, tweak.RegistryKey))).ToList();
        }

        public void RefreshBackupState() => HasAppliedTweaksThisSession =
            RegistryService.Instance.BackupCount > 0 || PowerService.Instance.HasAnyBackup || HibernationService.Instance.HasBackup || WindowsUpdatePresetService.Instance.HasBackup
            || BatterySaverService.Instance.HasAnyBackup;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

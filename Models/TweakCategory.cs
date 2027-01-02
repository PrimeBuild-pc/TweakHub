using System.Collections.ObjectModel;

namespace TweakHub.Models
{
    public enum TweakType
    {
        Registry,
        Power,
        NetworkAdapter
    }

    public class TweakCategory
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Icon { get; set; } = string.Empty;
        public ObservableCollection<PerformanceTweak> Tweaks { get; set; } = new();

        // List rows read their accessible name from ToString; without it screen readers announce the type name.
        public override string ToString() => Name;
    }

    /// <summary>What backs the claim a tweak makes. A new tweak starts unclassified, which is never recommended and fails the tests.</summary>
    public enum TweakEvidence
    {
        Unclassified,
        /// <summary>Only third parties report it, or the exact value written has no source.</summary>
        Anecdotal,
        /// <summary><see cref="PerformanceTweak.DocumentationUri"/> was read and supports the claim.</summary>
        Documented,
        /// <summary>Measured by this project.</summary>
        Measured
    }

    /// <summary>What the user gives up; separate from <see cref="PerformanceTweak.RiskLevel"/>, which is about breaking something.</summary>
    public enum TweakCost { Unclassified, Free, Small, High }

    public enum TweakOperationState { Idle, Applying, Failed }

    public class PerformanceTweak : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

        private bool _isEnabled;
        private TweakOperationState _operationState;
        private bool _isFavorite;
        private bool _isPreviewVisible;
        private bool _isRestartPending;
        private bool _isPartiallyApplied;
        private string _previewContent = string.Empty;
        private string _unavailableReason = string.Empty;

        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public TweakType Type { get; set; }
        public string TradeOff { get; init; } = string.Empty;
        public Uri? DocumentationUri { get; init; }
        public TweakEvidence Evidence { get; init; }
        public TweakCost Cost { get; init; }
        public override string ToString() => Name;
        public bool IsEnabled
        {
            get => _isEnabled;
            set { _isEnabled = value; OnPropertyChanged(nameof(IsEnabled)); }
        }
        public TweakOperationState OperationState
        {
            get => _operationState;
            set { _operationState = value; OnPropertyChanged(nameof(OperationState)); }
        }
        public bool IsFavorite
        {
            get => _isFavorite;
            set { _isFavorite = value; OnPropertyChanged(nameof(IsFavorite)); }
        }
        public bool IsPartiallyApplied
        {
            get => _isPartiallyApplied;
            set { _isPartiallyApplied = value; OnPropertyChanged(nameof(IsPartiallyApplied)); }
        }
        /// <summary>Partially applied because values TweakHub wrote for this tweak have changed since.</summary>
        internal bool IsPartiallyReverted { get; set; }
        public bool RequiresRestart { get; set; }
        public string RestartRequirement => RequiresRestart
            ? TweakHub.Localization.L.Get("Tweaks:DetailRestartWindows")
            : Type == TweakType.Power ? TweakHub.Localization.L.Get("Tweaks:DetailNoRestart") : string.Empty;
        public bool IsRestartPending
        {
            get => _isRestartPending;
            set { _isRestartPending = value; OnPropertyChanged(nameof(IsRestartPending)); }
        }
        public string RegistryPath { get; set; } = string.Empty;
        public string RegistryKey { get; set; } = string.Empty;
        public object? EnabledValue { get; set; }
        public int RiskLevel { get; set; } = 1; // 1-5 scale
        /// <summary>Switches a Windows protection off: only the user's own click on this switch may turn it on, after a confirmation.</summary>
        public bool LowersSecurity { get; init; }
        internal Services.WindowsApplicability? Applicability { get; set; }

        // Tweaks that only change how Windows looks or behaves visually.
        private static readonly HashSet<string> CosmeticIds =
            ["disable_animations", "disable_transparency", "optimize_visual_effects", "reduce_menu_delay", "enable_taskbar_end_task", "detailed_bsod"];

        /// <summary>Badge shown on the card: Safe (risk 1-2), Cosmetic, Moderate (3), Caution (4-5) or Danger (switches a protection off).</summary>
        public string RiskClass => LowersSecurity ? "Danger" : CosmeticIds.Contains(Id) ? "Cosmetic" : RiskLevel <= 2 ? "Safe" : RiskLevel == 3 ? "Moderate" : "Caution";
        public string RiskText => TweakHub.Localization.L.Get($"Tweaks:Risk{RiskClass}");
        public string RiskHint => TweakHub.Localization.L.Get($"Tweaks:Risk{RiskClass}Hint");
        public string EvidenceText => Evidence == TweakEvidence.Unclassified ? string.Empty : TweakHub.Localization.L.Get($"Tweaks:Evidence{Evidence}");
        public string EvidenceHint => Evidence == TweakEvidence.Unclassified ? string.Empty : TweakHub.Localization.L.Get($"Tweaks:Evidence{Evidence}Hint");
        public string CostText => Cost == TweakCost.Unclassified ? string.Empty : TweakHub.Localization.L.Get($"Tweaks:Cost{Cost}");
        public string CostHint => Cost == TweakCost.Unclassified ? string.Empty : TweakHub.Localization.L.Get($"Tweaks:Cost{Cost}Hint");

        /// <summary>Why this PC cannot use the tweak; empty when it can.</summary>
        public string UnavailableReason
        {
            get => _unavailableReason;
            set { _unavailableReason = value; OnPropertyChanged(nameof(UnavailableReason)); OnPropertyChanged(nameof(IsAvailable)); OnPropertyChanged(nameof(IsUnavailable)); }
        }
        public bool IsAvailable => _unavailableReason.Length == 0;
        public bool IsUnavailable => !IsAvailable;

        public bool IsPreviewVisible
        {
            get => _isPreviewVisible;
            set { _isPreviewVisible = value; OnPropertyChanged(nameof(IsPreviewVisible)); }
        }

        public string PreviewContent
        {
            get => _previewContent;
            set { _previewContent = value; OnPropertyChanged(nameof(PreviewContent)); }
        }
    }

    internal sealed record ToolGuide(string Title, string Url);

    public class ExternalTool
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        internal string? LinkActionKey { get; init; }
        internal string? ReleasesUrl { get; init; }
        /// <summary>Third-party guides offered in a menu instead of a download.</summary>
        internal IReadOnlyList<ToolGuide> Guides { get; init; } = [];
        public string WingetId { get; set; } = string.Empty;
        public string PowerShellCommand { get; set; } = string.Empty;
        public bool RequiresAdministrator { get; set; }
        public bool IsCustom { get; set; }
        public bool IsFavorite { get; set; }
    }

    public class AppearanceSettings
    {
        public string Theme { get; set; } = "System";
        public string AccentColor { get; set; } = string.Empty;
        public bool Transparency { get; set; } = true;
        public string Language { get; set; } = "System";
        public bool NavigationPaneCollapsed { get; set; }
    }

    public class SystemShortcut
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Command { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Glyph { get; set; } = "\uE8A7";
        internal string Key => Arguments.Length == 0 ? Command : $"{Command} {Arguments}";
    }

    public enum ScriptLanguage
    {
        PowerShell,
        Cmd
    }

    public class CustomScript
    {
        public const int MaxRunLabelLength = 32;
        public const int MaxDescriptionLength = 500;

        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Name { get; set; } = string.Empty;
        public string RunLabel { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public ScriptLanguage Language { get; set; } = ScriptLanguage.PowerShell;
        public string Content { get; set; } = string.Empty;
        public bool RequiresAdministrator { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string RunButtonText => string.IsNullOrWhiteSpace(RunLabel)
            ? TweakHub.Localization.L.Get("Scripts:Run") : RunLabel;
        [System.Text.Json.Serialization.JsonIgnore]
        public string ExecutionDetails => $"{(Language == ScriptLanguage.Cmd ? "CMD" : "PowerShell")} · " +
            TweakHub.Localization.L.Get(RequiresAdministrator ? "Scripts:Administrator" : "Scripts:CurrentUser");
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsFavorite { get; set; }
    }

    public class CustomRegistryTweak : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        private bool _isFavorite;
        private bool _isApplied;

        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string RegistryPath { get; set; } = string.Empty;
        public string RegistryKey { get; set; } = string.Empty;
        public string ValueType { get; set; } = "REG_SZ"; // REG_DWORD, REG_QWORD, REG_SZ
        public string Data { get; set; } = string.Empty;
        /// <summary>Badge the user picked: Safe, Cosmetic, Moderate or Caution. Moderate when unknown (older files).</summary>
        public string RiskClass { get; set; } = "Moderate";
        [System.Text.Json.Serialization.JsonIgnore]
        public string RiskText => TweakHub.Localization.L.Get($"Tweaks:Risk{RiskClass}");
        [System.Text.Json.Serialization.JsonIgnore]
        public string RiskHint => TweakHub.Localization.L.Get($"Tweaks:Risk{RiskClass}Hint");
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsApplied
        {
            get => _isApplied;
            set
            {
                if (_isApplied == value) return;
                _isApplied = value;
                PropertyChanged?.Invoke(this, new(nameof(IsApplied)));
            }
        }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsFavorite
        {
            get => _isFavorite;
            set
            {
                if (_isFavorite == value) return;
                _isFavorite = value;
                PropertyChanged?.Invoke(this, new(nameof(IsFavorite)));
            }
        }
    }
}

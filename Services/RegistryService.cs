using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using TweakHub.Localization;
using TweakHub.Models;

namespace TweakHub.Services
{
    public class RegistryService : INotifyPropertyChanged
    {
        // Single values change backups on a worker thread while groups change them on the UI thread.
        private readonly Lock _lock = new();
        private readonly SemaphoreSlim _mutation = new(1, 1);
        private readonly Dictionary<string, RegistryBackup> _backups = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _dataPath;
        private readonly string _backupFile;
        private readonly string _logFile;
        private DateTime? _lastBackupCreatedAt;

        public static RegistryService Instance { get; } = new();
        public event PropertyChangedEventHandler? PropertyChanged;
        public int BackupCount { get { lock (_lock) return _backups.Count; } }

        private RegistryService() : this(AppDataPath.UndoPath) { }

        internal RegistryService(string dataPath)
        {
            _dataPath = dataPath;
            _backupFile = Path.Combine(dataPath, "registry-backup.json");
            _logFile = Path.Combine(dataPath, "operations.jsonl");
        }

        public DateTime? LastBackupCreatedAt
        {
            get => _lastBackupCreatedAt;
            private set
            {
                if (_lastBackupCreatedAt == value) return;
                _lastBackupCreatedAt = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LastBackupStatusText));
            }
        }

        public string LastBackupStatusText => LastBackupCreatedAt is null
            ? string.Empty
            : L.Format("UI:BackupCreatedStatus", FormatRelativeTime(DateTime.Now - LastBackupCreatedAt.Value));

        public void Initialize()
        {
            Directory.CreateDirectory(_dataPath);
            lock (_lock) LoadBackups();
        }

        internal void InitializeForPreview()
        {
            lock (_lock) LoadBackups(logErrors: false);
        }

        public bool ApplyTweak(PerformanceTweak tweak, bool enable) =>
            ApplyTweakWithDetailsAsync(tweak, enable).GetAwaiter().GetResult() is null;

        internal Task<string?> ApplyTweakWithDetailsAsync(PerformanceTweak tweak, bool enable)
        {
            if (tweak.Type != TweakType.Registry) return Task.FromResult<string?>(L.Get("Tweaks:TweakVerificationFailed"));
            var value = tweak.EnabledValue;
            var change = new RegistryValueChange(tweak.RegistryPath, tweak.RegistryKey, value,
                value is null ? RegistryValueKind.String : GetValueKind(value));
            return enable ? ApplyValueWithDetailsAsync(change)
                : Task.Run(() => RestoreValuesWithDetailsAsync([change], value is null ? null : [change]));
        }

        public bool ApplyValueWithBackup(
            string keyPath,
            string valueName,
            object? value,
            RegistryValueKind? explicitKind = null)
        {
            var kind = explicitKind ?? (value is null ? RegistryValueKind.String : GetValueKind(value));
            return ApplyValueWithDetailsAsync(new(keyPath, valueName, value, kind)).GetAwaiter().GetResult() is null;
        }

        internal Task<string?> ApplyValueWithDetailsAsync(RegistryValueChange change) =>
            Task.Run(() => ApplyValuesWithDetailsAsync([change], direct: true));

        // A group write takes seconds; never wait forever on a stuck elevated script.
        private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(2);

        public async Task<bool> ApplyValuesWithBackupAsync(IReadOnlyCollection<RegistryValueChange> changes) =>
            await ApplyValuesWithDetailsAsync(changes) is null;

        internal async Task<string?> ApplyValuesWithDetailsAsync(IReadOnlyCollection<RegistryValueChange> changes,
            RegistryValueChange? expectedBefore = null, bool direct = false, bool overPreset = false)
        {
            if (!_mutation.Wait(0)) return L.Get("Tweaks:TweakOperationBusy");
            List<RegistryBackup> before = [];
            List<string> added = [];
            var writeStarted = false;
            try
            {
                // overPreset: the original backup is kept and LastApplied follows the write, so the preset can still be restored.
                if (!overPreset && changes.Any(IsOwnedByActivePreset)) return L.Get("Tweaks:TogglePresetConflict");
                var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var change in changes)
                {
                    ValidateLocation(change.KeyPath, change.ValueName);
                    if (!locations.Add(BackupKey(change.KeyPath, change.ValueName)))
                        throw new ArgumentException("A registry operation must specify each value once.");
                    var previous = ReadBackup(change.KeyPath, change.ValueName);
                    if (previous.Existed && previous.Kind == RegistryValueKind.Unknown)
                        throw new InvalidOperationException("The original registry type cannot be restored.");
                    if (expectedBefore is not null && SameLocation(change, expectedBefore) &&
                        !Matches(previous, expectedBefore)) return L.Get("Tweaks:RegistryChangedBeforeApply");
                    before.Add(previous);
                }

                lock (_lock)
                {
                    foreach (var backup in before)
                    {
                        var key = BackupKey(backup.KeyPath, backup.ValueName);
                        if (_backups.TryAdd(key, backup)) added.Add(key);
                    }
                    SaveBackups();
                    // Nothing is written until every original value can be read back from disk.
                    VerifySavedBackups(before);
                }

                writeStarted = true;
                PowerShellResult result;
                var requireAdmin = changes.Any(change => RequiresElevation(change.KeyPath));
                if (direct && (!requireAdmin || Elevation.IsAdministrator))
                {
                    var change = changes.Single();
                    result = new PowerShellResult
                    {
                        Success = IsOriginal(before[0]) &&
                            WriteRegistryValue(change.KeyPath, change.ValueName, change.Value, change.Kind)
                    };
                }
                else
                {
                    var script = string.Concat(before.Zip(changes, (original, change) =>
                        BuildRegScript([change], AsChange(original))));
                    result = await PowerShellService.Instance.ExecuteScriptAsync(script, requireAdmin, ScriptTimeout);
                }
                if (result.Success && changes.All(Matches))
                {
                    RememberWrites(changes);
                    foreach (var change in changes) Log("apply", change.KeyPath, change.ValueName, true, null);
                    return null;
                }
                var error = VerificationError(result);
                foreach (var change in changes)
                    Log("apply", change.KeyPath, change.ValueName, false, error);
                await RollBackAttemptAsync(before, changes, added);
                return error;
            }
            catch (Exception ex)
            {
                foreach (var change in changes) Log("apply", change.KeyPath, change.ValueName, false, ex.Message);
                if (writeStarted) await RollBackAttemptAsync(before, changes, added);
                else DiscardNewBackups(added);
                return ex.Message;
            }
            finally { _mutation.Release(); }
        }

        private async Task RollBackAttemptAsync(
            List<RegistryBackup> before, IReadOnlyCollection<RegistryValueChange> attempted, List<string> added)
        {
            try
            {
                var pending = before.Zip(attempted)
                    .Where(pair => !IsOriginal(pair.First) && Matches(pair.Second)).ToList();
                var script = string.Concat(pending.Select(pair => BuildRegScript([AsChange(pair.First)], pair.Second)));
                if (pending.Count > 0)
                    await PowerShellService.Instance.ExecuteScriptAsync(
                        script, pending.Any(pair => RequiresElevation(pair.First.KeyPath)), ScriptTimeout);

                var stillApplied = new List<RegistryValueChange>();
                var incomplete = new List<RegistryBackup>();
                foreach (var (backup, change) in before.Zip(attempted))
                {
                    var restored = IsOriginal(backup);
                    Log(restored ? "rollback" : "rollback_incomplete", backup.KeyPath, backup.ValueName, restored,
                        restored ? null : "Original state not verified; backup kept.");
                    if (restored) continue;
                    added.Remove(BackupKey(backup.KeyPath, backup.ValueName));
                    incomplete.Add(backup);
                    if (Matches(change)) stillApplied.Add(change);
                }
                DiscardNewBackups(added);
                if (stillApplied.Count > 0) RememberWrites(stillApplied);
                MarkRollbackIncomplete(incomplete);
            }
            catch (Exception ex)
            {
                MarkRollbackIncomplete(before);
                foreach (var backup in before)
                    Log("rollback_incomplete", backup.KeyPath, backup.ValueName, false, ex.Message);
            }
        }

        private void MarkRollbackIncomplete(IReadOnlyCollection<RegistryBackup> originals)
        {
            if (originals.Count == 0) return;
            lock (_lock)
            {
                foreach (var original in originals)
                    if (_backups.TryGetValue(BackupKey(original.KeyPath, original.ValueName), out var backup))
                        backup.RollbackIncomplete = true;
                TrySaveBackups();
            }
        }

        internal bool HasIncompleteRollback(string keyPath, string valueName)
        {
            lock (_lock)
                return _backups.GetValueOrDefault(BackupKey(keyPath, valueName))?.RollbackIncomplete == true;
        }

        internal void RememberWrites(IEnumerable<RegistryValueChange> changes)
        {
            lock (_lock)
            {
                var updated = changes.Select(change =>
                {
                    var backup = _backups[BackupKey(change.KeyPath, change.ValueName)];
                    var current = new RegistryBackup
                    {
                        KeyPath = change.KeyPath, ValueName = change.ValueName,
                        Existed = change.Value is not null, Kind = change.Kind,
                        Data = change.Value is null ? null : Encode(Normalize(change.Value), change.Kind)
                    };
                    return (Backup: backup, Previous: backup.LastApplied, backup.RollbackIncomplete, Current: current);
                }).ToList();
                foreach (var item in updated)
                {
                    item.Backup.LastApplied = item.Current;
                    item.Backup.RollbackIncomplete = false;
                }
                try { SaveBackups(); }
                catch
                {
                    foreach (var item in updated)
                    {
                        item.Backup.LastApplied = item.Previous;
                        item.Backup.RollbackIncomplete = item.RollbackIncomplete;
                    }
                    throw;
                }
            }
        }

        private void DiscardNewBackups(List<string> added)
        {
            if (added.Count == 0) return;
            lock (_lock)
            {
                foreach (var key in added) _backups.Remove(key);
                TrySaveBackups();
            }
        }

        private bool IsOwnedByActivePreset(RegistryValueChange change) =>
            ReferenceEquals(this, Instance) &&
            WindowsUpdatePresetService.IncludesRegistryValue(change.KeyPath, change.ValueName) &&
            WindowsUpdatePresetService.Instance.HasAnySnapshot;

        internal RegistryValueChange? LastVerifiedWrite(string keyPath, string valueName)
        {
            lock (_lock)
                return _backups.GetValueOrDefault(BackupKey(keyPath, valueName))?.LastApplied is { } last
                    ? AsChange(last) : null;
        }

        internal bool Matches(RegistryValueChange change) =>
            Matches(ReadBackup(change.KeyPath, change.ValueName), change);

        private static bool Matches(RegistryBackup current, RegistryValueChange change) =>
            change.Value is null ? !current.Existed : current.Existed &&
                current.Kind == change.Kind && ValuesEqual(Decode(current), Normalize(change.Value));

        internal RegistryValueChange ReadValue(string keyPath, string valueName) =>
            AsChange(ReadBackup(keyPath, valueName));

        internal static bool MatchesValue(RegistryValueChange current, RegistryValueChange desired) =>
            desired.Value is null ? current.Value is null
                : current.Kind == desired.Kind && ValuesEqual(current.Value, Normalize(desired.Value));

        internal RegistryValueChange? ReadOriginalValue(string keyPath, string valueName)
        {
            lock (_lock)
                return _backups.GetValueOrDefault(BackupKey(keyPath, valueName)) is { } backup
                    ? AsChange(backup) : null;
        }

        private static RegistryValueChange AsChange(RegistryBackup backup) =>
            new(backup.KeyPath, backup.ValueName, backup.Existed ? Decode(backup) : null, backup.Kind);

        public Task<bool> RestoreValuesAsync(IReadOnlyCollection<RegistryValueChange> changes) =>
            RestoreValuesAsync(changes, null);

        internal async Task<bool> RestoreValuesAsync(
            IReadOnlyCollection<RegistryValueChange> changes, IReadOnlyList<RegistryValueChange>? legacyExpected,
            bool presetRestore = false) => await RestoreValuesWithDetailsAsync(changes, legacyExpected, presetRestore) is null;

        internal async Task<string?> RestoreValuesWithDetailsAsync(
            IReadOnlyCollection<RegistryValueChange> changes, IReadOnlyList<RegistryValueChange>? legacyExpected = null,
            bool presetRestore = false)
        {
            // Callers pass only the values that have a backup: with none left, nothing would be restored.
            if (changes.Count == 0) return L.Get("Tweaks:NoBackupAvailable");
            if (!_mutation.Wait(0)) return L.Get("Tweaks:TweakOperationBusy");
            try
            {
                if (!presetRestore && changes.Any(IsOwnedByActivePreset)) return L.Get("Tweaks:TogglePresetConflict");
                List<RegistryBackup?> backups;
                lock (_lock)
                    backups = changes.Select(change => _backups.GetValueOrDefault(
                        BackupKey(change.KeyPath, change.ValueName))).ToList();
                if (backups.Any(backup => backup is null)) return L.Get("Tweaks:NoBackupAvailable");

                var pending = new List<(RegistryBackup Original, RegistryValueChange Expected)>();
                foreach (var backup in backups)
                {
                    if (IsOriginal(backup!)) continue;
                    var expected = backup!.LastApplied is { } last ? AsChange(last) :
                        legacyExpected?.FirstOrDefault(change => SameLocation(change, AsChange(backup)));
                    if (expected is null || !Matches(expected))
                    {
                        var conflict = L.Get("Tweaks:RegistryBackupRetained");
                        Log("restore_conflict", backup.KeyPath, backup.ValueName, false, conflict);
                        return conflict;
                    }
                    pending.Add((backup, expected));
                }

                var script = string.Concat(pending.Select(pair => BuildRegScript([AsChange(pair.Original)], pair.Expected)));
                var result = pending.Count == 0 ? new PowerShellResult { Success = true } :
                    await PowerShellService.Instance.ExecuteScriptAsync(script,
                        pending.Any(pair => RequiresElevation(pair.Original.KeyPath)), ScriptTimeout);
                var success = result.Success && backups.All(backup => IsOriginal(backup!));
                var error = success ? null : VerificationError(result);
                foreach (var backup in backups)
                    Log("restore", backup!.KeyPath, backup.ValueName, success, error);
                if (!success) return error;

                lock (_lock)
                {
                    var removed = backups.Select(backup => (Key: BackupKey(backup!.KeyPath, backup.ValueName), Backup: backup)).ToList();
                    foreach (var item in removed) _backups.Remove(item.Key);
                    try { SaveBackups(); }
                    catch
                    {
                        foreach (var item in removed) _backups[item.Key] = item.Backup!;
                        throw;
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                foreach (var change in changes) Log("restore", change.KeyPath, change.ValueName, false, ex.Message);
                return ex.Message;
            }
            finally { _mutation.Release(); }
        }

        internal static string VerificationError(PowerShellResult result) =>
            string.IsNullOrWhiteSpace(result.Error) ? L.Get("Tweaks:TweakVerificationFailed") : result.Error.Trim();

        private static bool SameLocation(RegistryValueChange left, RegistryValueChange right) =>
            string.Equals(BackupKey(left.KeyPath, left.ValueName), BackupKey(right.KeyPath, right.ValueName),
                StringComparison.OrdinalIgnoreCase);

        /// <summary>True when a backed-up value is back to its original state, false when it differs, null without a backup.</summary>
        internal bool? IsAtOriginal(string keyPath, string valueName)
        {
            RegistryBackup? backup;
            lock (_lock) backup = _backups.GetValueOrDefault(BackupKey(keyPath, valueName));
            return backup is null ? null : IsOriginal(backup);
        }

        private bool IsOriginal(RegistryBackup backup) => Matches(AsChange(backup));

        /// <summary>
        /// Writes through the .NET registry API: Windows PowerShell 5.1 splits native arguments that hold quotes or end in a
        /// backslash, so reg.exe rejected such data or lost /f and waited for an overwrite confirmation.
        /// </summary>
        internal static string BuildRegScript(IEnumerable<RegistryValueChange> changes, RegistryValueChange? expected = null)
        {
            static string Quote(string value) => PowerShellService.Literal(value);
            var script = new System.Text.StringBuilder("$ErrorActionPreference = 'Stop'\n");
            foreach (var change in changes)
            {
                var (hive, subKey) = ScriptHive(ForScript(change.KeyPath));
                var root = $"[Microsoft.Win32.RegistryKey]::OpenBaseKey({Quote(hive)}, 'Registry64')";
                var name = Quote(change.ValueName);
                var open = $"{root}.OpenSubKey({Quote(subKey)}, $true)";
                var create = $"{root}.CreateSubKey({Quote(subKey)})";
                var write = change.Value is null
                    ? $"if ($key) {{ $key.DeleteValue({name}, $false) }}"
                    : $"if (!$key) {{ $key = {create} }}; $key.SetValue({name}, {ScriptValue(change.Value, change.Kind)}, {Quote(change.Kind.ToString())})";
                script.AppendLine($"$key = {open}");
                if (expected is null)
                    script.AppendLine($"try {{ {write} }} finally {{ if ($key) {{ $key.Close() }} }}");
                else
                {
                    var exists = $"($key -and ($key.GetValueNames() -contains {name}))";
                    var matches = expected.Value is null ? $"!{exists}"
                        : $"{exists} -and $key.GetValueKind({name}) -eq {Quote(expected.Kind.ToString())} -and " +
                          $"[Collections.StructuralComparisons]::StructuralEqualityComparer.Equals($key.GetValue({name}, $null, 'DoNotExpandEnvironmentNames'), ({ScriptValue(expected.Value, expected.Kind)}))";
                    script.AppendLine($"try {{ if ({matches}) {{ {write} }} }} finally {{ if ($key) {{ $key.Close() }} }}");
                }
            }
            return script.ToString();
        }

        private static (string Hive, string SubKey) ScriptHive(string keyPath)
        {
            var parts = keyPath.Split('\\', 2);
            return (parts[0].ToUpperInvariant() switch
            {
                "HKEY_LOCAL_MACHINE" or "HKLM" => "LocalMachine",
                "HKEY_USERS" or "HKU" => "Users",
                "HKEY_CLASSES_ROOT" or "HKCR" => "ClassesRoot",
                "HKEY_CURRENT_CONFIG" or "HKCC" => "CurrentConfig",
                _ => throw new ArgumentException(L.Format("UI:RegistryRootUnsupported", parts[0]), nameof(keyPath))
            }, parts.Length > 1 ? parts[1] : string.Empty);
        }

        /// <summary>A PowerShell literal of the exact .NET type SetValue needs for the kind; text only ever as a quoted literal.</summary>
        private static string ScriptValue(object value, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => $"[int]{unchecked((int)Convert.ToInt64(value, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture)}",
            RegistryValueKind.QWord => $"[long]{Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}",
            RegistryValueKind.MultiString => $"[string[]]@({string.Join(", ", ((IEnumerable<string>)value).Select(PowerShellService.Literal))})",
            RegistryValueKind.Binary or RegistryValueKind.None => $"[byte[]][Convert]::FromBase64String('{Convert.ToBase64String((byte[])value)}')",
            _ => PowerShellService.Literal(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)
        };

        internal static string PreviewCommand(RegistryValueChange change)
        {
            var path = PowerShellService.Literal(change.KeyPath);
            var name = PowerShellService.Literal(change.ValueName);
            if (change.Value is null) return $"reg.exe delete {path} /v {name} /f";

            if (change.Kind is RegistryValueKind.DWord or RegistryValueKind.QWord
                && !change.KeyPath.Contains('"') && !change.ValueName.Contains('"')
                && !change.ValueName.EndsWith('\\'))
            {
                var value = Convert.ToInt64(change.Value, CultureInfo.InvariantCulture);
                var data = value >= 0 ? value.ToString(CultureInfo.InvariantCulture)
                    : change.Kind == RegistryValueKind.DWord ? $"0x{unchecked((uint)value):x}" : $"0x{unchecked((ulong)value):x}";
                return $"reg.exe add {path} /v {name} /t {RegType(change.Kind)} /d {data} /f";
            }

            // A .NET call preserves quotes, empty strings and array values under Windows PowerShell.
            var (root, subKey) = ParsePath(change.KeyPath);
            var fullPath = PowerShellService.Literal(root.Name + "\\" + subKey);
            return $"[Microsoft.Win32.Registry]::SetValue({fullPath}, {name}, {ScriptValue(change.Value, change.Kind)}, '{change.Kind}')";
        }

        private static string RegType(RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => "REG_DWORD",
            RegistryValueKind.QWord => "REG_QWORD",
            RegistryValueKind.Binary => "REG_BINARY",
            RegistryValueKind.MultiString => "REG_MULTI_SZ",
            RegistryValueKind.ExpandString => "REG_EXPAND_SZ",
            _ => "REG_SZ"
        };

        public int CreateBackup(IEnumerable<PerformanceTweak> tweaks) => CreateBackupValues(
            tweaks.Where(tweak => tweak.Type == TweakType.Registry && tweak.RegistryPath.Length > 0)
                .Select(tweak => new RegistryValueChange(tweak.RegistryPath, tweak.RegistryKey, tweak.EnabledValue)));

        public int CreateBackupValues(IEnumerable<RegistryValueChange> changes)
        {
            var addedKeys = new List<string>();
            lock (_lock)
            try
            {
                foreach (var change in changes)
                {
                    var key = BackupKey(change.KeyPath, change.ValueName);
                    if (_backups.ContainsKey(key)) continue;
                    _backups[key] = ReadBackup(change.KeyPath, change.ValueName);
                    addedKeys.Add(key);
                }

                SaveBackups();
                Log("backup", string.Empty, string.Empty, true, null);
                return addedKeys.Count;
            }
            catch (Exception ex)
            {
                foreach (var key in addedKeys) _backups.Remove(key);
                Log("backup", string.Empty, string.Empty, false, ex.Message);
                throw;
            }
        }

        internal bool TryReservePresetValues(IReadOnlyList<RegistryValueChange> changes, Func<bool> hasSnapshot)
        {
            if (!_mutation.Wait(0)) return false;
            try
            {
                if (!hasSnapshot() && changes.Any(change => WindowsUpdatePresetService.IsSharedToggle(change.ValueName) &&
                    (LastVerifiedWrite(change.KeyPath, change.ValueName) is not null ||
                    IsAtOriginal(change.KeyPath, change.ValueName) == false)))
                    return false;
                CreateBackupValues(changes);
                return true;
            }
            finally { _mutation.Release(); }
        }

        /// <summary>Every value TweakHub has changed and can restore.</summary>
        public IReadOnlyList<(string KeyPath, string ValueName)> BackedUpValues
        {
            get { lock (_lock) return _backups.Values.Select(backup => (backup.KeyPath, backup.ValueName)).ToList(); }
        }

        public bool HasBackup(string keyPath, string valueName)
        {
            lock (_lock) return _backups.ContainsKey(BackupKey(keyPath, valueName));
        }

        internal Task<bool> RestoreValueAsync(RegistryValueChange expected) => RestoreValuesAsync([expected], [expected]);

        public bool RestoreRegistryValue(string keyPath, string valueName, object? legacyValue = null)
        {
            var change = new RegistryValueChange(keyPath, valueName, legacyValue,
                legacyValue is null ? RegistryValueKind.String : GetValueKind(legacyValue));
            return Task.Run(() => RestoreValuesAsync([change], legacyValue is null ? null : [change]))
                .GetAwaiter().GetResult();
        }

        public object? GetRegistryValue(string keyPath, string valueName)
        {
            try
            {
                var (root, subKeyPath) = ParsePath(keyPath);
                using var key = root.OpenSubKey(subKeyPath);
                return key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error reading registry value {keyPath}\\{valueName}: {ex.Message}");
                return null;
            }
        }

        public bool SetRegistryValue(
            string keyPath,
            string valueName,
            object? value,
            RegistryValueKind? explicitKind = null)
        {
            try
            {
                ValidateLocation(keyPath, valueName);
                var kind = explicitKind ?? (value is null ? RegistryValueKind.String : GetValueKind(value));
                if (RequiresElevation(keyPath) && !Elevation.IsAdministrator)
                    return RunElevatedReg(value is null ? "delete" : "add", keyPath, valueName, value, kind);

                return WriteRegistryValue(keyPath, valueName, value, kind);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error setting registry value {keyPath}\\{valueName}: {ex.Message}");
                return false;
            }
        }

        private static bool WriteRegistryValue(string keyPath, string valueName, object? value, RegistryValueKind kind)
        {
            var (root, subKeyPath) = ParsePath(keyPath);
            using var key = root.CreateSubKey(subKeyPath, true);
            if (key is null) return false;

            if (value is null)
                key.DeleteValue(valueName, false);
            else
                key.SetValue(valueName, Normalize(value), kind);

            return true;
        }

        public bool CheckTweakStatus(PerformanceTweak tweak) =>
            IsValueSet(tweak.RegistryPath, tweak.RegistryKey, tweak.EnabledValue);

        public bool IsValueSet(string keyPath, string valueName, object? expected) =>
            expected is not null && ValuesEqual(GetRegistryValue(keyPath, valueName), Normalize(expected));

        private RegistryBackup ReadBackup(string keyPath, string valueName)
        {
            ValidateLocation(keyPath, valueName);
            var (root, subKeyPath) = ParsePath(keyPath);
            using var key = root.OpenSubKey(subKeyPath);
            var existed = key?.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase) == true;
            if (!existed)
                return new RegistryBackup { KeyPath = keyPath, ValueName = valueName, Existed = false };

            var kind = key!.GetValueKind(valueName);
            var value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return new RegistryBackup
            {
                KeyPath = keyPath,
                ValueName = valueName,
                Existed = true,
                Kind = kind,
                Data = Encode(value, kind)
            };
        }

        // HKCU\Software\Policies is read-only for the user, like the machine hives.
        internal static bool RequiresElevation(string keyPath) => UserSubKey(keyPath) is not { } subKey
            || subKey.StartsWith(@"Software\Policies\", StringComparison.OrdinalIgnoreCase);

        private static string? UserSubKey(string keyPath) =>
            keyPath.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase) ? keyPath[5..]
            : keyPath.StartsWith("HKEY_CURRENT_USER\\", StringComparison.OrdinalIgnoreCase) ? keyPath[18..]
            : null;

        /// <summary>
        /// HKCU of this user as a HKEY_USERS path. An elevated script can run under another account
        /// (a standard user types an administrator's password), where HKCU would be that account's hive.
        /// </summary>
        internal static string ForScript(string keyPath) => UserSubKey(keyPath) is { } subKey
            ? $@"HKEY_USERS\{System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value}\{subKey}"
            : keyPath;

        private static bool RunElevatedReg(
            string action,
            string keyPath,
            string valueName,
            object? value,
            RegistryValueKind kind)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = SystemTools.System32("reg.exe"),
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                startInfo.ArgumentList.Add(action);
                startInfo.ArgumentList.Add(ForScript(keyPath));
                startInfo.ArgumentList.Add("/v");
                startInfo.ArgumentList.Add(valueName);
                if (action == "add")
                {
                    startInfo.ArgumentList.Add("/t");
                    startInfo.ArgumentList.Add(RegType(kind));
                    startInfo.ArgumentList.Add("/d");
                    startInfo.ArgumentList.Add(FormatRegData(value, kind));
                }
                startInfo.ArgumentList.Add("/f");
                using var process = Process.Start(startInfo);
                process?.WaitForExit();
                return process?.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private static string FormatRegData(object? value, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => unchecked((uint)Convert.ToInt32(value, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.Binary => Convert.ToHexString((byte[])(value ?? Array.Empty<byte>())),
            RegistryValueKind.MultiString => string.Join("\\0", (string[])(value ?? Array.Empty<string>())),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
        };

        private void LoadBackups(bool logErrors = true)
        {
            _backups.Clear();
            if (!File.Exists(_backupFile)) return;
            var corrupt = false;
            var backups = JsonStore.Load<List<RegistryBackup>>(_backupFile, message =>
            {
                corrupt = true;
                if (logErrors) Log("load-backup", string.Empty, string.Empty, false, message);
            });
            // A hand-edited or truncated file can hold nulls: skip those entries instead of failing at startup.
            foreach (var backup in backups.Where(backup => backup is { KeyPath: not null, ValueName: not null }))
                _backups[BackupKey(backup.KeyPath, backup.ValueName)] = backup;
            if (!corrupt) LastBackupCreatedAt = File.GetLastWriteTime(_backupFile);
        }

        private void SaveBackups()
        {
            JsonStore.Save(_backupFile, _backups.Values.ToList());
            LastBackupCreatedAt = DateTime.Now;
        }

        private void VerifySavedBackups(IEnumerable<RegistryBackup> originals)
        {
            var saved = (JsonSerializer.Deserialize<List<RegistryBackup>>(File.ReadAllText(_backupFile)) ?? [])
                .Where(backup => backup is { KeyPath: not null, ValueName: not null })
                .ToDictionary(backup => BackupKey(backup.KeyPath, backup.ValueName), StringComparer.OrdinalIgnoreCase);
            foreach (var original in originals)
            {
                var key = BackupKey(original.KeyPath, original.ValueName);
                if (!saved.TryGetValue(key, out var copy) || !_backups.TryGetValue(key, out var kept) || copy.Existed != kept.Existed
                    || copy.Kind != kept.Kind || copy.Data != kept.Data)
                    throw new IOException("The registry backup could not be verified on disk; nothing was changed.");
            }
        }

        private void TrySaveBackups()
        {
            try { SaveBackups(); } catch { }
        }

        private void Log(string action, string keyPath, string valueName, bool success, string? error)
        {
            try
            {
                Directory.CreateDirectory(_dataPath);
                File.AppendAllText(_logFile, JsonSerializer.Serialize(new
                {
                    timestamp = DateTimeOffset.Now,
                    action,
                    keyPath,
                    valueName,
                    success,
                    error
                }) + Environment.NewLine);
            }
            catch { }
        }

        public static void ValidateLocation(string keyPath, string valueName)
        {
            _ = ParsePath(keyPath);
            if (string.IsNullOrWhiteSpace(valueName))
                throw new ArgumentException(L.Get("UI:RegistryValueNameRequired"), nameof(valueName));
        }

        public static object ParseData(string valueType, string data, out RegistryValueKind kind)
        {
            switch (valueType.ToUpperInvariant())
            {
                case "REG_DWORD":
                    kind = RegistryValueKind.DWord;
                    return data.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                        ? Convert.ToInt32(data[2..], 16)
                        : int.Parse(data, CultureInfo.InvariantCulture);
                case "REG_QWORD":
                    kind = RegistryValueKind.QWord;
                    return data.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                        ? Convert.ToInt64(data[2..], 16)
                        : long.Parse(data, CultureInfo.InvariantCulture);
                case "REG_BINARY":
                    kind = RegistryValueKind.Binary;
                    var cleaned = new string(data.Where(character => !char.IsWhiteSpace(character) && character is not ',' and not '-').ToArray());
                    if (cleaned.Length == 0 || cleaned.Length % 2 != 0 || cleaned.Any(character => !Uri.IsHexDigit(character)))
                        throw new FormatException(L.Get("Tweaks:BinaryInvalid"));
                    return Convert.FromHexString(cleaned);
                case "REG_MULTI_SZ":
                    kind = RegistryValueKind.MultiString;
                    return data.Split(['\n', ';', '|'], StringSplitOptions.RemoveEmptyEntries).Select(value => value.Trim()).ToArray();
                case "REG_EXPAND_SZ":
                    kind = RegistryValueKind.ExpandString;
                    return data;
                case "REG_SZ":
                    kind = RegistryValueKind.String;
                    return data;
                default:
                    throw new FormatException(L.Get("UI:RegistryValueTypeUnsupported"));
            }
        }

        private static (RegistryKey Root, string SubKeyPath) ParsePath(string keyPath)
        {
            if (string.IsNullOrWhiteSpace(keyPath))
                throw new ArgumentException(L.Get("UI:RegistryPathRequired"), nameof(keyPath));

            var parts = keyPath.Split('\\', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[1]))
                throw new ArgumentException(L.Get("UI:RegistryPathInvalid"), nameof(keyPath));

            var root = parts[0].ToUpperInvariant() switch
            {
                "HKEY_CURRENT_USER" or "HKCU" => Registry.CurrentUser,
                "HKEY_LOCAL_MACHINE" or "HKLM" => Registry.LocalMachine,
                "HKEY_CLASSES_ROOT" or "HKCR" => Registry.ClassesRoot,
                "HKEY_USERS" or "HKU" => Registry.Users,
                "HKEY_CURRENT_CONFIG" or "HKCC" => Registry.CurrentConfig,
                _ => throw new ArgumentException(L.Format("UI:RegistryRootUnsupported", parts[0]), nameof(keyPath))
            };
            return (root, parts[1]);
        }

        // HKLM\ and HKEY_LOCAL_MACHINE\ name the same value, so they must share one backup.
        internal static string BackupKey(string keyPath, string valueName)
        {
            var path = keyPath.Trim();
            var separator = path.IndexOf('\\');
            var root = separator < 0 ? path : path[..separator];
            var full = root.ToUpperInvariant() switch
            {
                "HKLM" => "HKEY_LOCAL_MACHINE",
                "HKCU" => "HKEY_CURRENT_USER",
                "HKCR" => "HKEY_CLASSES_ROOT",
                "HKU" => "HKEY_USERS",
                "HKCC" => "HKEY_CURRENT_CONFIG",
                _ => root
            };
            return $"{full}{path[root.Length..]}\\{valueName.Trim()}";
        }

        private static object Normalize(object value) => value switch
        {
            uint number => unchecked((int)number),
            _ => value
        };

        internal static RegistryValueKind GetValueKind(object value) => value switch
        {
            int or uint => RegistryValueKind.DWord,
            long => RegistryValueKind.QWord,
            byte[] => RegistryValueKind.Binary,
            string[] => RegistryValueKind.MultiString,
            _ => RegistryValueKind.String
        };

        private static bool ValuesEqual(object? left, object? right)
        {
            if (left is null || right is null) return left is null && right is null;
            if (left is byte[] leftBytes && right is byte[] rightBytes) return leftBytes.SequenceEqual(rightBytes);
            if (left is string[] leftStrings && right is string[] rightStrings) return leftStrings.SequenceEqual(rightStrings);
            if (IsNumber(left) && IsNumber(right))
                return Convert.ToInt64(left, CultureInfo.InvariantCulture) == Convert.ToInt64(right, CultureInfo.InvariantCulture);
            return left.Equals(right);
        }

        private static bool IsNumber(object value) =>
            value is byte or sbyte or short or ushort or int or uint or long;

        private static string? Encode(object? value, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.MultiString => JsonSerializer.Serialize((string[])(value ?? Array.Empty<string>())),
            _ when kind is RegistryValueKind.Binary or RegistryValueKind.None or RegistryValueKind.Unknown => Convert.ToBase64String(value as byte[] ?? []),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };

        private static object Decode(RegistryBackup backup) => backup.Kind switch
        {
            RegistryValueKind.DWord => int.Parse(backup.Data ?? "0", CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(backup.Data ?? "0", CultureInfo.InvariantCulture),
            RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(backup.Data ?? "[]") ?? [],
            _ when backup.Kind is RegistryValueKind.Binary or RegistryValueKind.None or RegistryValueKind.Unknown => Convert.FromBase64String(backup.Data ?? string.Empty),
            _ => backup.Data ?? string.Empty
        };

        private static string FormatRelativeTime(TimeSpan delta)
        {
            if (delta.TotalSeconds < 10) return L.Get("UI:JustNow");
            if (delta.TotalMinutes < 1) return L.Get("UI:FewMomentsAgo");
            if (delta.TotalMinutes < 60) return L.Format("UI:MinutesAgo", (int)delta.TotalMinutes);
            if (delta.TotalHours < 24) return L.Format("UI:HoursAgo", (int)delta.TotalHours);
            return L.Format("UI:DaysAgo", (int)delta.TotalDays);
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed record RegistryValueChange(string KeyPath, string ValueName, object? Value, RegistryValueKind Kind = RegistryValueKind.DWord)
    {
        /// <summary>The equivalent reg.exe command, shown in previews so every change is visible before it runs.</summary>
        public string ToRegCommand() => Value is null
            ? $"reg delete \"{KeyPath}\" /v \"{ValueName}\" /f"
            : $"reg add \"{KeyPath}\" /v \"{ValueName}\" /t {Kind switch
            {
                RegistryValueKind.String => "REG_SZ",
                RegistryValueKind.QWord => "REG_QWORD",
                RegistryValueKind.Binary => "REG_BINARY",
                _ => "REG_DWORD"
            }} /d {(Value is byte[] bytes ? Convert.ToHexString(bytes) : Value)} /f";
    }

    internal sealed class RegistryBackup
    {
        public string KeyPath { get; set; } = string.Empty;
        public string ValueName { get; set; } = string.Empty;
        public bool Existed { get; set; }
        public RegistryValueKind Kind { get; set; }
        public string? Data { get; set; }
        public RegistryBackup? LastApplied { get; set; }
        public bool RollbackIncomplete { get; set; }
    }
}

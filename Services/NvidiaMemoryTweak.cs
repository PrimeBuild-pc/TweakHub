using Microsoft.Win32;

namespace TweakHub.Services;

internal static class NvidiaMemoryTweak
{
    internal const string Id = "nvidia_contiguous_system_memory";
    private const string ValueName = "PreferSystemMemoryContiguous";
    private const string SystemPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\";
    private const string ClassRoot = SystemPath + @"Control\Class\";
    private const string DisplayClass = @"{4d36e968-e325-11ce-bfc1-08002be10318}\";
    private const string NvidiaPciPrefix = @"PCI\VEN_10DE&";

    internal static IReadOnlyList<RegistryValueChange> Changes()
    {
        var registry = RegistryService.Instance;
        return DeviceTree.PresentIds()
            .Where(id => id.StartsWith(NvidiaPciPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(id =>
            {
                var path = SystemPath + @"Enum\" + id;
                return ChangeFor(id, registry.GetRegistryValue(path, "Driver") as string,
                    registry.GetRegistryValue(path, "Service") as string);
            })
            .OfType<RegistryValueChange>()
            .DistinctBy(change => change.KeyPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static RegistryValueChange? ChangeFor(string deviceId, string? driverKey, string? service) =>
        deviceId.StartsWith(NvidiaPciPrefix, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(service, "nvlddmkm", StringComparison.OrdinalIgnoreCase) &&
        driverKey is not null && IsDisplayDriverKey(driverKey)
            ? new(ClassRoot + driverKey, ValueName, 1, RegistryValueKind.DWord) : null;

    internal static IReadOnlyList<RegistryValueChange> BackedUpChanges() =>
        RegistryService.Instance.BackedUpValues
            .Where(value => value.ValueName.Equals(ValueName, StringComparison.OrdinalIgnoreCase) &&
                value.KeyPath.StartsWith(ClassRoot, StringComparison.OrdinalIgnoreCase) &&
                IsDisplayDriverKey(value.KeyPath[ClassRoot.Length..]))
            .Select(value => new RegistryValueChange(value.KeyPath, ValueName, null))
            .ToList();

    private static bool IsDisplayDriverKey(string key) =>
        key.StartsWith(DisplayClass, StringComparison.OrdinalIgnoreCase) &&
        key.Length == DisplayClass.Length + 4 &&
        key[DisplayClass.Length..].All(char.IsAsciiDigit);
}

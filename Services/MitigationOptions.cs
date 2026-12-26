using Microsoft.Win32;

namespace TweakHub.Services;

/// <summary>
/// Reads and edits the MitigationOptions value of a program or of the whole system. It uses the bit layout of
/// PROCESS_CREATION_MITIGATION_POLICY_*: four bits for each protection, where 2 means "always off" and 0 "Windows decides".
/// </summary>
internal static class MitigationOptions
{
    internal const string ValueName = "MitigationOptions";
    internal const int HeapTerminate = 12, BottomUpAslr = 16, HighEntropyAslr = 20, ControlFlowGuard = 40;
    internal static readonly int[] SystemWide = [HeapTerminate, BottomUpAslr, HighEntropyAslr, ControlFlowGuard];
    private const int AlwaysOff = 2;

    internal static bool IsOff(object? value, params int[] protections) =>
        Bytes(value) is { } bytes && protections.Any(shift => Read(bytes, shift) == AlwaysOff);

    /// <summary>Hands the given protections back to Windows when they are off, and leaves every other bit as it is.</summary>
    internal static RegistryValueChange ToDefault(string keyPath, object value, params int[] protections)
    {
        var bytes = Bytes(value) ?? throw new ArgumentException("Unsupported mitigation value.", nameof(value));
        foreach (var shift in protections.Where(shift => Read(bytes, shift) == AlwaysOff)) Write(bytes, shift, 0);
        return bytes.All(part => part == 0) ? new(keyPath, ValueName, null) : value switch
        {
            int => new(keyPath, ValueName, BitConverter.ToInt32(bytes), RegistryValueKind.DWord),
            long => new(keyPath, ValueName, BitConverter.ToInt64(bytes), RegistryValueKind.QWord),
            _ => new(keyPath, ValueName, bytes, RegistryValueKind.Binary)
        };
    }

    /// <summary>
    /// Turns one protection off and leaves every other bit as it is. A new value uses the 24-byte binary form that
    /// Set-ProcessMitigation writes.
    /// </summary>
    internal static RegistryValueChange ToOff(string keyPath, object? value, int protection)
    {
        var bytes = value is null ? new byte[24] : Bytes(value) ?? throw new ArgumentException("Unsupported mitigation value.", nameof(value));
        // An older DWORD value is too short for this protection.
        if (bytes.Length <= protection / 8) Array.Resize(ref bytes, 24);
        Write(bytes, protection, AlwaysOff);
        return value is long ? new(keyPath, ValueName, BitConverter.ToInt64(bytes), RegistryValueKind.QWord)
            : new(keyPath, ValueName, bytes, RegistryValueKind.Binary);
    }

    private static byte[]? Bytes(object? value) => value switch
    {
        byte[] bytes => (byte[])bytes.Clone(),
        long number => BitConverter.GetBytes(number),
        int number => BitConverter.GetBytes(number),
        _ => null
    };

    private static int Read(byte[] bytes, int shift) => shift / 8 < bytes.Length ? bytes[shift / 8] >> shift % 8 & 0xF : 0;

    private static void Write(byte[] bytes, int shift, int option) =>
        bytes[shift / 8] = (byte)(bytes[shift / 8] & ~(0xF << shift % 8) | option << shift % 8);
}

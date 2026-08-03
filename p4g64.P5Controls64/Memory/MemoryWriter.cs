using System.ComponentModel;
using System.Runtime.InteropServices;

namespace p4g64.P5Controls64.Memory;

internal static class MemoryWriter
{
    private const uint PageExecuteReadWrite = 0x40;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtect(
        nint lpAddress,
        nuint dwSize,
        uint flNewProtect,
        out uint lpflOldProtect);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushInstructionCache(
        nint hProcess,
        nint lpBaseAddress,
        nuint dwSize);

    public static byte[] Read(nint address, int length)
    {
        var result = new byte[length];
        Marshal.Copy(address, result, 0, length);
        return result;
    }

    public static void Write(nint address, ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return;

        if (!VirtualProtect(address, (nuint)bytes.Length, PageExecuteReadWrite, out uint oldProtect))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualProtect failed before write.");

        try
        {
            byte[] copy = bytes.ToArray();
            Marshal.Copy(copy, 0, address, copy.Length);
            if (!FlushInstructionCache(GetCurrentProcess(), address, (nuint)copy.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "FlushInstructionCache failed.");
        }
        finally
        {
            VirtualProtect(address, (nuint)bytes.Length, oldProtect, out _);
        }
    }
}

using System.Runtime.InteropServices;

namespace p4g64.P5Controls64.Memory;

internal static unsafe class GuardedNativeMemory
{
    private static readonly nint CurrentProcess = unchecked((nint)(-1));

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(
        nint process,
        nint baseAddress,
        void* buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteProcessMemory(
        nint process,
        nint baseAddress,
        void* buffer,
        nuint size,
        out nuint bytesWritten);

    public static bool TryAdd(nint baseAddress, int offset, out nint address)
    {
        address = 0;
        if (baseAddress == 0)
            return false;

        long result;
        try
        {
            result = checked(baseAddress.ToInt64() + offset);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (result < 0x10000 || (ulong)result > 0x00007FFF_FFFF_FFFFUL)
            return false;

        address = (nint)result;
        return true;
    }

    public static bool TryRead<T>(nint baseAddress, int offset, out T value)
        where T : unmanaged
    {
        value = default;
        if (!TryAdd(baseAddress, offset, out nint address))
            return false;

        T local = default;
        nuint size = (nuint)sizeof(T);
        if (!ReadProcessMemory(CurrentProcess, address, &local, size, out nuint read) ||
            read != size)
        {
            return false;
        }

        value = local;
        return true;
    }

    public static bool TryWrite<T>(nint baseAddress, int offset, T value)
        where T : unmanaged
    {
        if (!TryAdd(baseAddress, offset, out nint address))
            return false;

        T local = value;
        nuint size = (nuint)sizeof(T);
        return WriteProcessMemory(CurrentProcess, address, &local, size, out nuint written) &&
               written == size;
    }
}

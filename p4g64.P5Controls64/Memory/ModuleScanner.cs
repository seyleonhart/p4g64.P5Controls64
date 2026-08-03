using System.Diagnostics;
using System.Runtime.InteropServices;

namespace p4g64.P5Controls64.Memory;

public sealed class ModuleScanner
{
    public nint BaseAddress { get; }
    public int ModuleSize { get; }

    public ModuleScanner(ProcessModule module)
    {
        BaseAddress = module.BaseAddress;
        ModuleSize = module.ModuleMemorySize;
    }

    public nint ResolveDataRva(string name, int rva, int minimumLength = 4)
    {
        ValidateRange(name, rva, minimumLength);
        return BaseAddress + rva;
    }

    public nint ResolveRva(string name, int rva, ReadOnlySpan<byte> expected)
    {
        ValidateRange(name, rva, expected.Length);

        byte[] actual = new byte[expected.Length];
        Marshal.Copy(BaseAddress + rva, actual, 0, actual.Length);

        if (!actual.AsSpan().SequenceEqual(expected))
        {
            throw new InvalidOperationException(
                $"Expected bytes for '{name}' do not match at RVA 0x{rva:X}. " +
                $"Expected {Convert.ToHexString(expected)}, got {Convert.ToHexString(actual)}.");
        }

        return BaseAddress + rva;
    }

    private void ValidateRange(string name, int rva, int length)
    {
        if (rva < 0 || length < 0 || rva > ModuleSize - length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rva),
                $"RVA 0x{rva:X} for '{name}' is outside the P4G module.");
        }
    }
}

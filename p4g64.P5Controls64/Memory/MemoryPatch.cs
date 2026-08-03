namespace p4g64.P5Controls64.Memory;

public sealed class MemoryPatch : IDisposable
{
    private readonly object _sync = new();
    private readonly nint _address;
    private readonly byte[] _original;
    private readonly byte[] _replacement;
    private bool _enabled;

    public string Name { get; }
    public bool IsEnabled
    {
        get
        {
            lock (_sync)
                return _enabled;
        }
    }

    public bool OwnershipLost { get; private set; }

    public MemoryPatch(string name, nint address, byte[] expectedOriginal, byte[] replacement)
    {
        if (expectedOriginal.Length != replacement.Length)
            throw new ArgumentException("Original and replacement byte arrays must have equal length.");

        Name = name;
        _address = address;
        _original = expectedOriginal;
        _replacement = replacement;

        byte[] actual = MemoryWriter.Read(address, expectedOriginal.Length);
        if (!actual.SequenceEqual(expectedOriginal))
        {
            throw new InvalidOperationException(
                $"Cannot create patch '{name}' at 0x{address:X}: expected " +
                $"{Convert.ToHexString(expectedOriginal)}, got {Convert.ToHexString(actual)}.");
        }
    }

    public void Enable()
    {
        lock (_sync)
        {
            if (_enabled)
                return;

            byte[] actual = MemoryWriter.Read(_address, _original.Length);
            if (!actual.SequenceEqual(_original))
            {
                OwnershipLost = true;
                throw new InvalidOperationException(
                    $"Cannot enable patch '{Name}' at 0x{_address:X}: bytes are not " +
                    $"the expected original. Expected {Convert.ToHexString(_original)}, " +
                    $"got {Convert.ToHexString(actual)}.");
            }

            MemoryWriter.Write(_address, _replacement);
            _enabled = true;
            OwnershipLost = false;
        }
    }

    public void Disable()
    {
        lock (_sync)
        {
            if (!_enabled)
                return;

            byte[] actual = MemoryWriter.Read(_address, _original.Length);
            if (actual.SequenceEqual(_original))
            {
                _enabled = false;
                OwnershipLost = false;
                return;
            }

            if (actual.SequenceEqual(_replacement))
            {
                MemoryWriter.Write(_address, _original);
                _enabled = false;
                OwnershipLost = false;
                return;
            }

            _enabled = false;
            OwnershipLost = true;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled)
            Enable();
        else
            Disable();
    }

    public void Dispose() => Disable();
}

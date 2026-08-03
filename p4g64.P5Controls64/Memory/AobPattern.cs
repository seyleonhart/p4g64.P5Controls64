namespace p4g64.P5Controls64.Memory;

public sealed class AobPattern
{
    private readonly byte[] _bytes;
    private readonly bool[] _wildcards;

    public int Length => _bytes.Length;

    private AobPattern(byte[] bytes, bool[] wildcards)
    {
        _bytes = bytes;
        _wildcards = wildcards;
    }

    public static AobPattern Parse(string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        string[] tokens = pattern.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var bytes = new byte[tokens.Length];
        var wildcards = new bool[tokens.Length];

        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (token is "?" or "??")
            {
                wildcards[i] = true;
                continue;
            }

            if (!byte.TryParse(token, System.Globalization.NumberStyles.HexNumber, null, out bytes[i]))
                throw new FormatException($"Invalid AoB token '{token}' in '{pattern}'.");
        }

        return new AobPattern(bytes, wildcards);
    }

    public bool Matches(ReadOnlySpan<byte> data)
    {
        if (data.Length < Length)
            return false;

        for (int i = 0; i < Length; i++)
        {
            if (!_wildcards[i] && data[i] != _bytes[i])
                return false;
        }

        return true;
    }
}

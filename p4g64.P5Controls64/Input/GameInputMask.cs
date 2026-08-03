namespace p4g64.P5Controls64.Input;

/// <summary>
/// Masks read from P4G.exe+1E3FD8E4 in the confirmed x64 build.
/// </summary>
[Flags]
public enum GameInputMask : uint
{
    None = 0,
    Select = 0x0001,
    Start = 0x0008,
    Up = 0x0010,
    Down = 0x0040,
    L1 = 0x0400,
    R1 = 0x0800,
    Triangle = 0x1000,
    Cross = 0x2000,
    Circle = 0x4000,
    Square = 0x8000,
}

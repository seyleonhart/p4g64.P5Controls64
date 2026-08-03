namespace p4g64.P5Controls64.Input;

[Flags]
public enum InputLibraryAction : int
{
    None = 0,
    Select = 0x0001,
    Start = 0x0008,
    Up = 0x0010,
    Down = 0x0040,
    L1 = 0x0400,
    R1 = 0x0800,
    Triangle = 0x1000,
    Circle = 0x2000,
    Cross = 0x4000,
    Square = 0x8000,
}

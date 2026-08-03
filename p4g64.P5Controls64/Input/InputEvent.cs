namespace p4g64.P5Controls64.Input;

public readonly record struct InputEvent(
    InputLibraryAction Action,
    bool RisingEdge,
    InputDevice Device);

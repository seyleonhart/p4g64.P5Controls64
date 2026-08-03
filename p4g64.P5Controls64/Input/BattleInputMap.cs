namespace p4g64.P5Controls64.Input;

/// <summary>
/// Fixed Persona 5-style attack-screen layout. Device identity is part of
/// the command semantics; keyboard inputs must not be treated as anonymous
/// emulated controller inputs.
/// </summary>
public static class BattleInputMap
{
    public static BattleCommand ResolveAttackShortcut(InputDevice device, InputLibraryAction action)
    {
        return (device, action) switch
        {
            (InputDevice.Keyboard, InputLibraryAction.L1) => BattleCommand.Analyze,      // Q
            (InputDevice.Controller, InputLibraryAction.L1) => BattleCommand.Analyze,    // LB

            (InputDevice.Keyboard, InputLibraryAction.R1) => BattleCommand.Persona,      // E
            (InputDevice.Controller, InputLibraryAction.R1) => BattleCommand.None,       // RB reserved

            (_, InputLibraryAction.Select) => BattleCommand.Escape,                      // Z / Select

            (InputDevice.Keyboard, InputLibraryAction.Start) => BattleCommand.None,      // X
            (InputDevice.Controller, InputLibraryAction.Start) => BattleCommand.Rush,    // Start/Options

            (_, InputLibraryAction.Circle) => BattleCommand.Guard,                       // C / Circle
            (_, InputLibraryAction.Cross) => BattleCommand.Attack,                       // Space / Cross
            (_, InputLibraryAction.Square) => BattleCommand.Item,                        // F / Square

            (InputDevice.Keyboard, InputLibraryAction.Triangle) => BattleCommand.Rush,   // Tab
            (InputDevice.Controller, InputLibraryAction.Triangle) => BattleCommand.Persona,

            (_, InputLibraryAction.Up) => BattleCommand.Tactics,
            (_, InputLibraryAction.Down) => BattleCommand.Next,
            _ => BattleCommand.None,
        };
    }
}

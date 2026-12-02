using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Mod.Interfaces;
using IReloadedHooks = Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks;

namespace p4g64.P5Controls64.Hooks;

/// <summary>
/// Completes an interrupted opening animation before the native battle window
/// starts closing. Mirrors the tested CE V2 hook; RCX is resolved by the game.
/// </summary>
internal sealed class BattleWindowAnimationFix : IDisposable
{
    private readonly IAsmHook _hook;
    private readonly ILogger _logger;
    private readonly string _prefix;
    private bool _activated;
    private bool _active;
    private bool _failed;
    private bool _disposed;

    private BattleWindowAnimationFix(IReloadedHooks hooks, ILogger logger, string prefix, nint address)
    {
        _logger = logger;
        _prefix = prefix;
        _hook = hooks.CreateAsmHook(
            [
                "use64",
                "pushfq",
                "test byte [rcx+0CCh], 1",
                "jne battleWindowAnimationDone",
                // Same unsigned comparison as CE V2. The native opening timer
                // is nonnegative; 41980000h is the float representation of 19.
                "cmp dword [rcx+0D0h], 41980000h",
                "jae battleWindowAnimationDone",
                "mov dword [rcx+0D0h], 41980000h",
                "battleWindowAnimationDone:",
                "popfq",
                // ExecuteFirst replays OR dword [RCX+CCh], 1.
            ],
            (long)address, AsmHookBehaviour.ExecuteFirst);
    }

    public static BattleWindowAnimationFix? TryCreate(
        IReloadedHooks hooks, ILogger logger, string prefix, nint address)
    {
        if (address == 0)
            return null;

        try { return new BattleWindowAnimationFix(hooks, logger, prefix, address); }
        catch (Exception ex)
        {
            logger.WriteLine($"{prefix} Battle window animation fix unavailable: {ex.Message}");
            return null;
        }
    }

    public void Start()
    {
        if (_disposed || _active || _failed)
            return;

        try
        {
            if (!_activated)
            {
                _hook.Activate();
                _activated = true;
            }
            else
            {
                _hook.Enable();
            }
            _active = true;
            _logger.WriteLine($"{_prefix} Battle window animation fix active.");
        }
        catch (Exception ex)
        {
            _failed = true;
            // Activation may have been partial. Attempt to disable the hook.
            try { _hook.Disable(); }
            catch (Exception disableEx)
            {
                _logger.WriteLine($"{_prefix} Could not disable battle window animation hook: {disableEx.Message}");
            }
            _logger.WriteLine($"{_prefix} Battle window animation fix activation failed: {ex.Message}");
        }
    }

    public void Suspend()
    {
        if (!_active)
            return;

        _hook.Disable();
        _active = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Suspend();
        _disposed = true;
    }
}

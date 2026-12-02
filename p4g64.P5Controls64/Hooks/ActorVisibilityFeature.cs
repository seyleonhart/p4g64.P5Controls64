using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Mod.Interfaces;
using IReloadedHooks = Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks;

namespace p4g64.P5Controls64.Hooks;

/// <summary>
/// Native-camera visibility override, matching the tested CE prototype.
/// No managed calls are made from the actor fade routine (live SIMD registers).
/// </summary>
internal sealed class ActorVisibilityFeature : IDisposable
{
    private const int EnabledOffset = 8;
    private const int StateSize = 16;

    private readonly object _sync = new();
    private readonly ILogger _logger;
    private readonly string _prefix;
    private readonly nint _nativeState;
    private readonly IAsmHook _opacityHook;
    private bool _configured = true;
    private bool _active;
    private bool _activated;
    private bool _failed;
    private bool _disposed;

    private ActorVisibilityFeature(IReloadedHooks hooks, ILogger logger, string prefix, nint address)
    {
        _logger = logger;
        _prefix = prefix;
        _nativeState = Marshal.AllocHGlobal(StateSize);
        Marshal.Copy(new byte[StateSize], 0, _nativeState, StateSize);
        try
        {
            _opacityHook = hooks.CreateAsmHook(
                BuildOpacityHook(), (long)address, AsmHookBehaviour.ExecuteFirst);
        }
        catch
        {
            // No capture hook has been created yet, and this hook was not activated.
            Marshal.FreeHGlobal(_nativeState);
            throw;
        }
    }

    public static ActorVisibilityFeature? TryCreate(
        IReloadedHooks hooks, ILogger logger, string prefix, nint address)
    {
        if (address == 0)
            return null;

        try { return new ActorVisibilityFeature(hooks, logger, prefix, address); }
        catch (Exception ex)
        {
            logger.WriteLine($"{prefix} Active character visibility unavailable: {ex.Message}");
            return null;
        }
    }

    // Called inside BattleHooksFeature.PreservedCall, after R10 has been saved.
    // Deliberately capture the raw native RAX just like the tested CE hook,
    // independently of the managed controls snapshot and its invalidation rules.
    public string[] CaptureInstructions =>
    [
        $"mov r10, 0{(ulong)_nativeState:X}h",
        "mov [r10], rax",
    ];

    private string[] BuildOpacityHook() =>
    [
        "use64",
        "pushfq",
        "push rax",
        $"mov rax, 0{(ulong)_nativeState:X}h",
        $"cmp byte [rax+{EnabledOffset:X}h], 1",
        "jne activeCharacterOpacityDone",
        "cmp qword [rax], rbx",
        "jne activeCharacterOpacityDone",
        "mov byte [rbx+37h], 0FFh",
        "activeCharacterOpacityDone:",
        "pop rax",
        "popfq",
        // ExecuteFirst replays the original OR dword [RBX+98h], 04h.
    ];

    public void ApplyConfiguration(bool enabled)
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _configured = enabled;
            WriteEnabled(_active && enabled);
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _active || _failed)
                return;

            try
            {
                if (!_activated)
                {
                    _opacityHook.Activate();
                    _activated = true;
                }
                else
                {
                    _opacityHook.Enable();
                }
                _active = true;
                WriteEnabled(_configured);
                _logger.WriteLine($"{_prefix} Active character visibility ready: enabled={_configured}, native camera.");
            }
            catch (Exception ex)
            {
                WriteEnabled(false);
                _active = false;
                _failed = true;
                // Even if activation was partial, the native hook is now a no-op.
                try { _opacityHook.Disable(); }
                catch (Exception disableEx)
                {
                    _logger.WriteLine($"{_prefix} Could not disable optional opacity hook: {disableEx.Message}");
                }
                _logger.WriteLine($"{_prefix} Active character visibility activation failed: {ex.Message}");
            }
        }
    }

    public void Suspend()
    {
        lock (_sync)
        {
            WriteEnabled(false);
            if (_active)
                _opacityHook.Disable();
            _active = false;
            Marshal.WriteIntPtr(_nativeState, IntPtr.Zero);
        }
    }

    public void ClearCapturedActor()
        => Marshal.WriteIntPtr(_nativeState, IntPtr.Zero);

    public void Resume() => Start();

    private void WriteEnabled(bool enabled)
        => Marshal.WriteByte(_nativeState, EnabledOffset, enabled ? (byte)1 : (byte)0);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            Suspend();
            _disposed = true;
            // Retain these 16 bytes until process exit. Reloaded disable does not
            // establish that an in-flight native trampoline has finished reading
            // the absolute address embedded in either hook. Never free it early.
        }
    }
}

using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using IReloadedHooks = Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks;
using Reloaded.Mod.Interfaces;
using p4g64.P5Controls64.Battle;
using p4g64.P5Controls64.Configuration;
using p4g64.P5Controls64.Input;
using p4g64.P5Controls64.Memory;

namespace p4g64.P5Controls64.Hooks;

/// <summary>
/// Complete battle-panel SPR switching for Attack only.
///
/// The base p4p_com01x2.spr is used everywhere outside Attack targeting,
/// including Skill. Two normally unused native resource-table slots load the
/// keyboard and configured controller Attack SPRs through P4G's ordinary
/// resource-loading path.
/// </summary>
public sealed class PanelSprFeature : IDisposable
{
    private const int PanelResourceIndex = 9;
    private const int PanelResourceOffset = 0x78;

    private const int AttackKeyboardResourceIndex = 1;
    private const int AttackControllerResourceIndex = 4;
    private const int AttackKeyboardResourceOffset = 0x38;
    private const int AttackControllerResourceOffset = 0x50;

    private const int UnusedSlotStoreRva = 0x0DD608;
    private const int PanelStoreRva = 0x0DD63D;
    private const int RuntimeReadRva = 0x0DBCEC;
    private const int NativeLoadPathRva = 0x0DD630;

    private const int NativeSlotCount = 2;
    private const int NativeSlotSize = 0x28;
    private const int NativeTableOffset = 0x00;
    private const int NativeBaseOffset = 0x08;
    private const int NativeAttackKeyboardOffset = 0x10;
    private const int NativeAttackControllerOffset = 0x18;
    private const int NativeAttackModeOffset = 0x20;
    private const int NativeInputDeviceOffset = 0x21;
    private const int NativeReplacementIndexOffset =
        NativeSlotCount * NativeSlotSize;
    private const int NativeStateSize =
        NativeReplacementIndexOffset + 0x08;

    private readonly object _sync = new();
    private readonly ILogger _logger;
    private readonly string _prefix;
    private readonly BattleRuntime _runtime;

    private readonly IAsmHook _unusedSlotHook;
    private readonly IAsmHook _panelStoreHook;
    private readonly IAsmHook _runtimeHook;

    private readonly nint _nativeState;
    private readonly nint _attackKeyboardFilename;
    private readonly nint _attackXboxFilename;
    private readonly nint _attackXbox360Filename;
    private readonly nint _attackPs4Filename;
    private readonly nint _attackPs5Filename;
    private readonly nint _attackSwitchFilename;
    private readonly nint _attackSteamFilename;
    private readonly nint _controllerFilenamePointer;

    private bool _active;
    private bool _disposed;

    public PanelSprFeature(
        IReloadedHooks hooks,
        ILogger logger,
        string prefix,
        nint moduleBase,
        BattleRuntime runtime)
    {
        _logger = logger;
        _prefix = prefix;
        _runtime = runtime;

        nint unusedSlotStore = ResolveHookAddress(
            moduleBase,
            UnusedSlotStoreRva,
            "Battle panel unused resource store",
            [0x4D, 0x89, 0x64, 0xFF, 0x30]);
        nint panelStore = ResolveHookAddress(
            moduleBase,
            PanelStoreRva,
            "Battle panel base resource store",
            [0x49, 0x89, 0x44, 0xFF, 0x30]);
        nint runtimeRead = ResolveHookAddress(
            moduleBase,
            RuntimeReadRva,
            "Battle panel runtime read",
            [0x48, 0x8B, 0x54, 0xDE, 0x30]);

        _nativeState = Marshal.AllocHGlobal(NativeStateSize);
        Marshal.Copy(new byte[NativeStateSize], 0, _nativeState, NativeStateSize);

        _attackKeyboardFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_keyboard.spr");
        _attackXboxFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_xbox.spr");
        _attackXbox360Filename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_xbox360.spr");
        _attackPs4Filename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_ps4.spr");
        _attackPs5Filename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_ps5.spr");
        _attackSwitchFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_switch.spr");
        _attackSteamFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_steam.spr");
        _controllerFilenamePointer = Marshal.AllocHGlobal(IntPtr.Size);
        Marshal.WriteIntPtr(
            _controllerFilenamePointer,
            _attackPs4Filename);

        _unusedSlotHook = hooks.CreateAsmHook(
            BuildUnusedSlotHook(moduleBase + NativeLoadPathRva),
            (long)unusedSlotStore,
            AsmHookBehaviour.ExecuteFirst);

        _panelStoreHook = hooks.CreateAsmHook(
            BuildPanelStoreHook(),
            (long)panelStore,
            AsmHookBehaviour.ExecuteFirst);

        _runtimeHook = hooks.CreateAsmHook(
            BuildRuntimeHook(),
            (long)runtimeRead,
            AsmHookBehaviour.DoNotExecuteOriginal);

        _runtime.AttackTargetActiveChanged += OnAttackTargetActiveChanged;
        WriteAttackMode(_runtime.AttackTargetActive);
        WriteInputDevice(InputDevice.Controller);
    }

    public void Start(PanelControllerStyle controllerStyle)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_active)
                return;

            ApplyControllerStyle(controllerStyle);

            try
            {
                _unusedSlotHook.Activate();
                _panelStoreHook.Activate();
                _runtimeHook.Activate();
                _active = true;
            }
            catch
            {
                _runtimeHook.Disable();
                _panelStoreHook.Disable();
                _unusedSlotHook.Disable();
                throw;
            }

            _logger.WriteLine(
                $"{_prefix} Battle panel SPR switching activated: controller={controllerStyle}.");
            _logger.WriteLine(
                $"{_prefix} Battle panel SPR mode: base for Skill and other menus; Attack switches automatically by input device.");
        }
    }

    public void ApplyConfiguration(PanelControllerStyle controllerStyle)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ApplyControllerStyle(controllerStyle);
        }
    }

    public void OnInputEvent(InputEvent input)
    {
        if (input.Action != InputLibraryAction.None)
            WriteInputDevice(input.Device);
    }

    private void OnAttackTargetActiveChanged(bool active)
        => WriteAttackMode(active);

    private void ApplyControllerStyle(PanelControllerStyle controllerStyle)
    {
        nint filename = controllerStyle switch
        {
            PanelControllerStyle.Xbox => _attackXboxFilename,
            PanelControllerStyle.Xbox360 => _attackXbox360Filename,
            PanelControllerStyle.PS4 => _attackPs4Filename,
            PanelControllerStyle.PS5 => _attackPs5Filename,
            PanelControllerStyle.Switch => _attackSwitchFilename,
            PanelControllerStyle.Steam => _attackSteamFilename,
            _ => _attackPs4Filename,
        };

        Marshal.WriteIntPtr(_controllerFilenamePointer, filename);
    }

    private void WriteAttackMode(bool active)
        => WriteByteForAllSlots(
            NativeAttackModeOffset,
            active ? (byte)1 : (byte)0);

    private void WriteInputDevice(InputDevice device)
        => WriteByteForAllSlots(
            NativeInputDeviceOffset,
            (byte)device);

    private void WriteByteForAllSlots(int fieldOffset, byte value)
    {
        for (int slot = 0; slot < NativeSlotCount; slot++)
        {
            Marshal.WriteByte(
                _nativeState,
                (slot * NativeSlotSize) + fieldOffset,
                value);
        }
    }

    public void Suspend()
    {
        lock (_sync)
        {
            if (!_active)
                return;

            _runtimeHook.Disable();
            RestoreBaseSlots();
            _panelStoreHook.Disable();
            _unusedSlotHook.Disable();
            _active = false;
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_active)
                return;

            WriteAttackMode(_runtime.AttackTargetActive);
            _unusedSlotHook.Enable();
            _panelStoreHook.Enable();
            _runtimeHook.Enable();
            _active = true;
        }
    }

    private string[] BuildUnusedSlotHook(nint nativeLoadPath)
    {
        return
        [
            "use64",
            "pushfq",

            $"cmp edi, {AttackKeyboardResourceIndex}",
            "je panelSprLoadAttackKeyboard",

            $"cmp edi, {AttackControllerResourceIndex}",
            "je panelSprLoadAttackController",

            "popfq",
            "jmp panelSprUnusedSlotDone",

            "panelSprLoadAttackKeyboard:",
            "popfq",
            "mov rcx, [rbx]",
            $"mov rdx, {(ulong)_attackKeyboardFilename:X}h",
            "xor r8d, r8d",
            "mov rcx, [rcx+98h]",
            $"mov rax, {(ulong)nativeLoadPath:X}h",
            "jmp rax",

            "panelSprLoadAttackController:",
            "popfq",
            "mov rcx, [rbx]",
            $"mov rax, {(ulong)_controllerFilenamePointer:X}h",
            "mov rdx, [rax]",
            "xor r8d, r8d",
            "mov rcx, [rcx+98h]",
            $"mov rax, {(ulong)nativeLoadPath:X}h",
            "jmp rax",

            "panelSprUnusedSlotDone:",
        ];
    }

    private string[] BuildPanelStoreHook()
    {
        return
        [
            "use64",
            "pushfq",
            $"cmp edi, {PanelResourceIndex}",
            "jne panelSprStoreDone",

            "push r10",
            "push r11",

            $"mov r10, {(ulong)_nativeState:X}h",
            "mov r11, r10",
            "cmp qword [r11], r15",
            "je panelSprStoreSlotSelected",
            "cmp qword [r11], 0",
            "je panelSprStoreSlotSelected",

            $"lea r11, [r10+{NativeSlotSize:X}h]",
            "cmp qword [r11], r15",
            "je panelSprStoreSlotSelected",
            "cmp qword [r11], 0",
            "je panelSprStoreSlotSelected",

            // Both entries belong to older tables. Replace them round-robin so
            // later battles can always publish their new heap table.
            $"cmp byte [r10+{NativeReplacementIndexOffset:X}h], 0",
            "je panelSprStoreReplaceFirst",

            $"lea r11, [r10+{NativeSlotSize:X}h]",
            $"mov byte [r10+{NativeReplacementIndexOffset:X}h], 0",
            "jmp panelSprStoreSlotSelected",

            "panelSprStoreReplaceFirst:",
            "mov r11, r10",
            $"mov byte [r10+{NativeReplacementIndexOffset:X}h], 1",

            "panelSprStoreSlotSelected:",
            "mov [r11], r15",
            "mov [r11+08h], rax",

            $"mov r10, [r15+{AttackKeyboardResourceOffset:X}h]",
            "mov [r11+10h], r10",

            $"mov r10, [r15+{AttackControllerResourceOffset:X}h]",
            "mov [r11+18h], r10",

            "panelSprStoreRestore:",
            "pop r11",
            "pop r10",

            "panelSprStoreDone:",
            "popfq",
        ];
    }

    private string[] BuildRuntimeHook()
    {
        return
        [
            "use64",

            // First overwritten instruction.
            "mov rdx, [rsi+rbx*8+30h]",

            // Preserve state that the overwritten MOV/LEA did not alter.
            "pushfq",
            "push rax",

            $"cmp ebx, {PanelResourceIndex}",
            "jne panelSprRuntimeDone",

            $"mov rax, {(ulong)_nativeState:X}h",
            "cmp qword [rax], rsi",
            "je panelSprRuntimeSlotFound",

            $"add rax, {NativeSlotSize:X}h",
            "cmp qword [rax], rsi",
            "jne panelSprRuntimeDone",

            "panelSprRuntimeSlotFound:",
            "cmp byte [rax+20h], 0",
            "je panelSprRuntimeUseBase",

            $"cmp byte [rax+21h], {(byte)InputDevice.Keyboard}",
            "je panelSprRuntimeUseKeyboard",

            "cmp qword [rax+18h], 0",
            "je panelSprRuntimeUseBase",
            "mov rdx, [rax+18h]",
            "jmp panelSprRuntimeSelect",

            "panelSprRuntimeUseKeyboard:",
            "cmp qword [rax+10h], 0",
            "je panelSprRuntimeUseBase",
            "mov rdx, [rax+10h]",
            "jmp panelSprRuntimeSelect",

            "panelSprRuntimeUseBase:",
            "cmp qword [rax+08h], 0",
            "je panelSprRuntimeDone",
            "mov rdx, [rax+08h]",

            "panelSprRuntimeSelect:",
            "mov [rsi+rbx*8+30h], rdx",

            "panelSprRuntimeDone:",
            "pop rax",
            "popfq",

            // Second overwritten instruction.
            "lea rcx, [rsi+90h]",
        ];
    }

    private void RestoreBaseSlots()
    {
        for (int slot = 0; slot < NativeSlotCount; slot++)
        {
            int offset = slot * NativeSlotSize;
            nint table = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeTableOffset);
            nint baseSpr = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeBaseOffset);
            nint attackKeyboard = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeAttackKeyboardOffset);
            nint attackController = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeAttackControllerOffset);

            if (table == 0 || baseSpr == 0)
                continue;

            if (!GuardedNativeMemory.TryRead(
                    table,
                    PanelResourceOffset,
                    out nint current))
            {
                continue;
            }

            if (current != baseSpr &&
                current != attackKeyboard &&
                current != attackController)
            {
                continue;
            }

            GuardedNativeMemory.TryWrite(
                table,
                PanelResourceOffset,
                baseSpr);
        }
    }

    private static nint ResolveHookAddress(
        nint moduleBase,
        int rva,
        string name,
        byte[] expected)
    {
        nint address = moduleBase + rva;
        var actual = new byte[expected.Length];
        Marshal.Copy(address, actual, 0, actual.Length);

        if (!actual.AsSpan().SequenceEqual(expected))
        {
            throw new InvalidOperationException(
                $"{name} bytes did not match at 0x{address:X}. " +
                $"Expected {Convert.ToHexString(expected)}, got {Convert.ToHexString(actual)}.");
        }

        return address;
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _runtime.AttackTargetActiveChanged -= OnAttackTargetActiveChanged;
            Suspend();

            Marshal.FreeHGlobal(_controllerFilenamePointer);
            Marshal.FreeHGlobal(_attackSteamFilename);
            Marshal.FreeHGlobal(_attackSwitchFilename);
            Marshal.FreeHGlobal(_attackPs5Filename);
            Marshal.FreeHGlobal(_attackPs4Filename);
            Marshal.FreeHGlobal(_attackXbox360Filename);
            Marshal.FreeHGlobal(_attackXboxFilename);
            Marshal.FreeHGlobal(_attackKeyboardFilename);
            Marshal.FreeHGlobal(_nativeState);

            _disposed = true;
        }
    }
}

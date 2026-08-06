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
/// Diagnostic for delayed native loading after battle-panel initialization.
/// </summary>
public sealed class PanelSprFeature : IDisposable
{
    private const int PanelResourceIndex = 9;
    private const int PanelResourceOffset = 0x78;

    private const int InitStoreRva = 0x0DD63D;
    private const int RuntimeReadRva = 0x0DBCEC;
    private const int FindArchiveEntryRva = 0x50CED0;
    private const int CreateResourceRva = 0x533BA0;

    private const int NativeSlotCount = 2;
    private const int NativeSlotSize = 0x40;
    private const int NativeTableOffset = 0x00;
    private const int NativeOriginalOffset = 0x08;
    private const int NativeNormalOffset = 0x10;
    private const int NativeAttackKeyboardOffset = 0x18;
    private const int NativeAttackControllerOffset = 0x20;
    private const int NativeArchiveContextOffset = 0x28;
    private const int NativeAttackModeOffset = 0x30;
    private const int NativeInputDeviceOffset = 0x31;
    private const int NativeControllerLoadStateOffset = 0x32;
    private const int NativeStateSize = NativeSlotCount * NativeSlotSize;

    private readonly object _sync = new();
    private readonly ILogger _logger;
    private readonly string _prefix;
    private readonly BattleRuntime _runtime;
    private readonly IAsmHook _initHook;
    private readonly IAsmHook _runtimeHook;
    private readonly nint _nativeState;
    private readonly nint _controllerFilenameState;
    private readonly nint _normalFilename;
    private readonly nint _attackKeyboardFilename;
    private readonly nint _attackPlayStationFilename;
    private readonly nint _attackXboxFilename;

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

        nint initStore = ResolveHookAddress(
            moduleBase,
            InitStoreRva,
            "Battle panel SPR resource store",
            [0x49, 0x89, 0x44, 0xFF, 0x30]);
        nint runtimeRead = ResolveHookAddress(
            moduleBase,
            RuntimeReadRva,
            "Battle panel SPR runtime read",
            [0x48, 0x8B, 0x54, 0xDE, 0x30]);

        _nativeState = Marshal.AllocHGlobal(NativeStateSize);
        Marshal.Copy(new byte[NativeStateSize], 0, _nativeState, NativeStateSize);
        _controllerFilenameState = Marshal.AllocHGlobal(IntPtr.Size);
        Marshal.WriteIntPtr(_controllerFilenameState, 0, 0);

        _normalFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_normal.spr");
        _attackKeyboardFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_keyboard.spr");
        _attackPlayStationFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_ps4.spr");
        _attackXboxFilename = Marshal.StringToHGlobalAnsi(
            "p4p_com01x2_attack_xbox.spr");

        _initHook = hooks.CreateAsmHook(
            BuildInitHook(
                moduleBase + FindArchiveEntryRva,
                moduleBase + CreateResourceRva),
            (long)initStore,
            AsmHookBehaviour.ExecuteFirst);

        _runtimeHook = hooks.CreateAsmHook(
            BuildRuntimeHook(
                moduleBase + FindArchiveEntryRva,
                moduleBase + CreateResourceRva),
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

            WriteControllerFilename(controllerStyle);
            _initHook.Activate();
            _runtimeHook.Activate();
            _active = true;

            _logger.WriteLine(
                $"{_prefix} Battle panel SPR switching activated: controller={controllerStyle}.");
            _logger.WriteLine(
                $"{_prefix} Battle panel SPR diagnostic: controller SPR loads lazily after Attack opens.");
        }
    }

    public void ApplyConfiguration(PanelControllerStyle controllerStyle)
        => WriteControllerFilename(controllerStyle);

    public void OnInputEvent(InputEvent input)
    {
        if (input.Action != InputLibraryAction.None)
            WriteInputDevice(input.Device);
    }

    private void OnAttackTargetActiveChanged(bool active)
    {
        WriteAttackMode(active);
        LogLoadState(active);
    }

    private void WriteControllerFilename(PanelControllerStyle controllerStyle)
    {
        nint filename = controllerStyle == PanelControllerStyle.Xbox
            ? _attackXboxFilename
            : _attackPlayStationFilename;
        Marshal.WriteIntPtr(_controllerFilenameState, filename);
    }

    private void WriteAttackMode(bool active)
        => WriteByteForAllSlots(
            NativeAttackModeOffset,
            active ? (byte)1 : (byte)0);

    private void WriteInputDevice(InputDevice device)
        => WriteByteForAllSlots(NativeInputDeviceOffset, (byte)device);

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

    private void LogLoadState(bool attackActive)
    {
        for (int slot = 0; slot < NativeSlotCount; slot++)
        {
            int offset = slot * NativeSlotSize;
            nint table = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeTableOffset);
            if (table == 0)
                continue;

            nint original = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeOriginalOffset);
            nint normal = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeNormalOffset);
            nint attackKeyboard = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeAttackKeyboardOffset);
            nint attackController = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeAttackControllerOffset);
            byte loadState = Marshal.ReadByte(
                _nativeState,
                offset + NativeControllerLoadStateOffset);

            _logger.WriteLine(
                $"{_prefix} Battle panel SPR lazy state " +
                $"(AttackTargetActive={attackActive}): table=0x{table:X}, " +
                $"original=0x{original:X}, normal=0x{normal:X}, " +
                $"attackKeyboard=0x{attackKeyboard:X}, " +
                $"attackController=0x{attackController:X}, loadState={loadState}.");
        }
    }

    public void Suspend()
    {
        lock (_sync)
        {
            if (!_active)
                return;

            _runtimeHook.Disable();
            _initHook.Disable();
            RestoreOriginalSlots();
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
            _initHook.Enable();
            _runtimeHook.Enable();
            _active = true;
        }
    }

    private string[] BuildInitHook(
        nint findArchiveEntry,
        nint createResource)
    {
        return
        [
            "use64",
            "pushfq",
            $"cmp edi, {PanelResourceIndex}",
            "jne panelSprInitSkip",

            // Complete the original store before the two known-safe loads.
            "mov [r15+rdi*8+30h], rax",

            "push rax",
            "push rcx",
            "push rdx",
            "push rbx",
            "push rbp",
            "push rsi",
            "push rdi",
            "push r8",
            "push r9",
            "push r10",
            "push r11",
            "push r12",
            "push r13",
            "push r14",
            "push r15",
            "sub rsp, 80h",
            "movdqu [rsp+20h], xmm0",
            "movdqu [rsp+30h], xmm1",
            "movdqu [rsp+40h], xmm2",
            "movdqu [rsp+50h], xmm3",
            "movdqu [rsp+60h], xmm4",
            "movdqu [rsp+70h], xmm5",

            $"mov r12, {(ulong)_nativeState:X}h",
            "cmp qword [r12], r15",
            "je panelSprInitSlotSelected",
            "cmp qword [r12], 0",
            "je panelSprInitClaimSlot",
            $"add r12, {NativeSlotSize:X}h",
            "cmp qword [r12], r15",
            "je panelSprInitSlotSelected",
            "cmp qword [r12], 0",
            "je panelSprInitClaimSlot",
            $"mov r12, {(ulong)_nativeState:X}h",

            "panelSprInitClaimSlot:",
            "mov [r12], r15",

            "panelSprInitSlotSelected:",
            "mov [r12+08h], rax",
            "mov qword [r12+10h], 0",
            "mov qword [r12+18h], 0",
            "mov qword [r12+20h], 0",
            "mov byte [r12+32h], 0",

            // Preserve the archive lookup context for the delayed load.
            "mov rcx, [rbx]",
            "mov rcx, [rcx+98h]",
            "mov [r12+28h], rcx",

            // Load Normal.
            $"mov rdx, {(ulong)_normalFilename:X}h",
            "xor r8d, r8d",
            $"mov rax, {(ulong)findArchiveEntry:X}h",
            "call rax",
            "test rax, rax",
            "jz panelSprInitLoadAttackKeyboard",
            "mov rcx, rax",
            $"mov rax, {(ulong)createResource:X}h",
            "call rax",
            "test rax, rax",
            "jz panelSprInitLoadAttackKeyboard",
            "mov [r12+10h], rax",

            // Load Attack Keyboard.
            "panelSprInitLoadAttackKeyboard:",
            "mov rcx, [r12+28h]",
            $"mov rdx, {(ulong)_attackKeyboardFilename:X}h",
            "xor r8d, r8d",
            $"mov rax, {(ulong)findArchiveEntry:X}h",
            "call rax",
            "test rax, rax",
            "jz panelSprInitRestore",
            "mov rcx, rax",
            $"mov rax, {(ulong)createResource:X}h",
            "call rax",
            "test rax, rax",
            "jz panelSprInitRestore",
            "mov [r12+18h], rax",

            "panelSprInitRestore:",
            "movdqu xmm0, [rsp+20h]",
            "movdqu xmm1, [rsp+30h]",
            "movdqu xmm2, [rsp+40h]",
            "movdqu xmm3, [rsp+50h]",
            "movdqu xmm4, [rsp+60h]",
            "movdqu xmm5, [rsp+70h]",
            "add rsp, 80h",
            "pop r15",
            "pop r14",
            "pop r13",
            "pop r12",
            "pop r11",
            "pop r10",
            "pop r9",
            "pop r8",
            "pop rdi",
            "pop rsi",
            "pop rbp",
            "pop rbx",
            "pop rdx",
            "pop rcx",
            "pop rax",

            "panelSprInitSkip:",
            "popfq",
        ];
    }

    private string[] BuildRuntimeHook(
        nint findArchiveEntry,
        nint createResource)
    {
        return
        [
            "use64",
            "mov rdx, [rsi+rbx*8+30h]",

            // The delayed controller load is attempted once, only after the
            // Attack screen is active and the panel is already rendering.
            "pushfq",
            "push rax",
            "push rcx",
            "push rdx",
            "push rbx",
            "push rbp",
            "push rsi",
            "push rdi",
            "push r8",
            "push r9",
            "push r10",
            "push r11",
            "push r12",
            "push r13",
            "push r14",
            "push r15",
            "sub rsp, 80h",
            "movdqu [rsp+20h], xmm0",
            "movdqu [rsp+30h], xmm1",
            "movdqu [rsp+40h], xmm2",
            "movdqu [rsp+50h], xmm3",
            "movdqu [rsp+60h], xmm4",
            "movdqu [rsp+70h], xmm5",

            $"cmp ebx, {PanelResourceIndex}",
            "jne panelSprLazyRestore",
            $"mov r12, {(ulong)_nativeState:X}h",
            "cmp qword [r12], rsi",
            "je panelSprLazySlotFound",
            $"add r12, {NativeSlotSize:X}h",
            "cmp qword [r12], rsi",
            "jne panelSprLazyRestore",

            "panelSprLazySlotFound:",
            "cmp byte [r12+30h], 0",
            "je panelSprLazyRestore",
            "cmp qword [r12+20h], 0",
            "jne panelSprLazyRestore",
            "cmp byte [r12+32h], 0",
            "jne panelSprLazyRestore",
            "cmp qword [r12+28h], 0",
            "je panelSprLazyMarkFailed",

            // Mark before calling so a recursive render path cannot repeat it.
            "mov byte [r12+32h], 1",
            "mov rcx, [r12+28h]",
            $"mov r13, {(ulong)_controllerFilenameState:X}h",
            "mov rdx, [r13]",
            "test rdx, rdx",
            "jz panelSprLazyMarkFailed",
            "xor r8d, r8d",
            $"mov rax, {(ulong)findArchiveEntry:X}h",
            "call rax",
            "test rax, rax",
            "jz panelSprLazyMarkFailed",
            "mov rcx, rax",
            $"mov rax, {(ulong)createResource:X}h",
            "call rax",
            "test rax, rax",
            "jz panelSprLazyMarkFailed",
            "mov [r12+20h], rax",
            "mov byte [r12+32h], 2",
            "jmp panelSprLazyRestore",

            "panelSprLazyMarkFailed:",
            "mov byte [r12+32h], 3",

            "panelSprLazyRestore:",
            "movdqu xmm0, [rsp+20h]",
            "movdqu xmm1, [rsp+30h]",
            "movdqu xmm2, [rsp+40h]",
            "movdqu xmm3, [rsp+50h]",
            "movdqu xmm4, [rsp+60h]",
            "movdqu xmm5, [rsp+70h]",
            "add rsp, 80h",
            "pop r15",
            "pop r14",
            "pop r13",
            "pop r12",
            "pop r11",
            "pop r10",
            "pop r9",
            "pop r8",
            "pop rdi",
            "pop rsi",
            "pop rbp",
            "pop rbx",
            "pop rdx",
            "pop rcx",
            "pop rax",
            "popfq",

            // Select the already-loaded pointer.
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
            "cmp byte [rax+30h], 0",
            "je panelSprRuntimeTryNormal",
            "cmp byte [rax+31h], 1",
            "jne panelSprRuntimeTryAttackController",
            "cmp qword [rax+18h], 0",
            "je panelSprRuntimeTryNormal",
            "mov rdx, [rax+18h]",
            "jmp panelSprRuntimeSelect",

            "panelSprRuntimeTryAttackController:",
            "cmp qword [rax+20h], 0",
            "je panelSprRuntimeTryAttackKeyboard",
            "mov rdx, [rax+20h]",
            "jmp panelSprRuntimeSelect",

            "panelSprRuntimeTryAttackKeyboard:",
            "cmp qword [rax+18h], 0",
            "je panelSprRuntimeTryNormal",
            "mov rdx, [rax+18h]",
            "jmp panelSprRuntimeSelect",

            "panelSprRuntimeTryNormal:",
            "cmp qword [rax+10h], 0",
            "je panelSprRuntimeDone",
            "mov rdx, [rax+10h]",

            "panelSprRuntimeSelect:",
            "mov [rsi+rbx*8+30h], rdx",

            "panelSprRuntimeDone:",
            "pop rax",
            "popfq",
            "lea rcx, [rsi+90h]",
        ];
    }

    private void RestoreOriginalSlots()
    {
        for (int slot = 0; slot < NativeSlotCount; slot++)
        {
            int offset = slot * NativeSlotSize;
            nint table = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeTableOffset);
            nint original = Marshal.ReadIntPtr(
                _nativeState,
                offset + NativeOriginalOffset);

            if (table == 0 || original == 0)
                continue;

            if (!GuardedNativeMemory.TryRead(
                    table,
                    PanelResourceOffset,
                    out nint current))
            {
                continue;
            }

            if (!IsKnownResource(offset, current))
                continue;

            GuardedNativeMemory.TryWrite(
                table,
                PanelResourceOffset,
                original);
        }
    }

    private bool IsKnownResource(int offset, nint resource)
    {
        int[] resourceOffsets =
        [
            NativeOriginalOffset,
            NativeNormalOffset,
            NativeAttackKeyboardOffset,
            NativeAttackControllerOffset,
        ];

        foreach (int resourceOffset in resourceOffsets)
        {
            nint known = Marshal.ReadIntPtr(
                _nativeState,
                offset + resourceOffset);
            if (known != 0 && resource == known)
                return true;
        }

        return false;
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
            Marshal.FreeHGlobal(_attackXboxFilename);
            Marshal.FreeHGlobal(_attackPlayStationFilename);
            Marshal.FreeHGlobal(_attackKeyboardFilename);
            Marshal.FreeHGlobal(_normalFilename);
            Marshal.FreeHGlobal(_controllerFilenameState);
            Marshal.FreeHGlobal(_nativeState);
            _disposed = true;
        }
    }
}

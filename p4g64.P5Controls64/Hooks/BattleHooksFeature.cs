using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using IReloadedHooks = Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks;
using Reloaded.Mod.Interfaces;
using p4g64.P5Controls64.Battle;
using p4g64.P5Controls64.Game;
using p4g64.P5Controls64.Input;

namespace p4g64.P5Controls64.Hooks;

public sealed class BattleHooksFeature : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void MenuSelectionCallback(nint menuObject);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate ushort PersonaStateCallback(ushort nativeState);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate ushort SkillStateCallback(nint skillStateObject, ushort nativeState);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate ushort CombinedBattleCallback(nint menuObject, ushort nativeState);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint AttackInputCallback();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ActorCaptureCallback(nint battleContext, nint actor);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ActionStateCallback(nint actionObject, ushort newAction);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void MergedInputCallback(uint inputMask);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint SkillBaseInputCallback();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void SpecialConfirmPromptCallback();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint RushInputCallback();

    private readonly ILogger _logger;
    private readonly string _prefix;
    private readonly BattleRuntime _runtime;
    private readonly ActorVisibilityFeature? _actorVisibility;
    private readonly BattleWindowAnimationFix? _windowAnimationFix;

    private readonly IAsmHook _menuSelectionHook;
    private readonly IAsmHook _personaStateHook;
    private readonly IAsmHook _skillStateHook;
    private readonly IAsmHook _combinedBattleHook;
    private readonly IAsmHook _attackInputHook;
    private readonly IAsmHook _actorCaptureHook;
    private readonly IAsmHook _actionStateHook;
    private readonly IAsmHook _mergedInputHook;
    private readonly IAsmHook _skillBaseInputHook;
    private readonly IAsmHook _specialConfirmPromptHook;
    private readonly IAsmHook _rushCombinedInputHook;
    private readonly IAsmHook _rushPrimaryInputHook;

    private readonly IReverseWrapper<MenuSelectionCallback> _menuSelectionWrapper;
    private readonly IReverseWrapper<PersonaStateCallback> _personaStateWrapper;
    private readonly IReverseWrapper<SkillStateCallback> _skillStateWrapper;
    private readonly IReverseWrapper<CombinedBattleCallback> _combinedBattleWrapper;
    private readonly IReverseWrapper<AttackInputCallback> _attackInputWrapper;
    private readonly IReverseWrapper<ActorCaptureCallback> _actorCaptureWrapper;
    private readonly IReverseWrapper<ActionStateCallback> _actionStateWrapper;
    private readonly IReverseWrapper<MergedInputCallback> _mergedInputWrapper;
    private readonly IReverseWrapper<SkillBaseInputCallback> _skillBaseInputWrapper;
    private readonly IReverseWrapper<SpecialConfirmPromptCallback> _specialConfirmPromptWrapper;
    private readonly IReverseWrapper<RushInputCallback> _rushCombinedInputWrapper;
    private readonly IReverseWrapper<RushInputCallback> _rushPrimaryInputWrapper;

    private bool _active;
    private bool _disposed;

    public BattleHooksFeature(
        IReloadedHooks hooks,
        ILogger logger,
        string prefix,
        GameAddresses addresses,
        BattleRuntime runtime)
    {
        _logger = logger;
        _prefix = prefix;
        _runtime = runtime;

        string menuCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnMenuSelection,
            out _menuSelectionWrapper);
        _menuSelectionHook = hooks.CreateAsmHook(
            PreservedCall(
                ["mov rcx, rbx"],
                menuCall),
            (long)addresses.MenuSelectionRead,
            AsmHookBehaviour.ExecuteFirst);

        string personaCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnPersonaState,
            out _personaStateWrapper);
        _personaStateHook = hooks.CreateAsmHook(
            PreservedCall(
                ["movzx ecx, ax"],
                personaCall,
                ["mov word [rsp+30h], ax"]),
            (long)addresses.PersonaStateDispatcher,
            AsmHookBehaviour.ExecuteFirst);

        string skillCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnSkillState,
            out _skillStateWrapper);
        _skillStateHook = hooks.CreateAsmHook(
            PreservedCall(
                ["mov rcx, rbx", "movzx edx, ax"],
                skillCall,
                ["mov word [rsp+30h], ax"]),
            (long)addresses.SkillStateDispatcher,
            AsmHookBehaviour.ExecuteFirst);

        string combinedCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnCombinedBattle,
            out _combinedBattleWrapper);
        _combinedBattleHook = hooks.CreateAsmHook(
            PreservedCall(
                ["mov rcx, rbx", "movzx edx, ax"],
                combinedCall,
                ["mov word [rsp+30h], ax"]),
            (long)addresses.CombinedBattleHook,
            AsmHookBehaviour.ExecuteFirst);

        string attackCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnAttackInput,
            out _attackInputWrapper);
        var attackAssembly = PreservedCall(
            [],
            attackCall,
            ["mov [rsp+30h], rax"])
            .Concat(["bt eax, 0Eh"])
            .ToArray();
        _attackInputHook = hooks.CreateAsmHook(
            attackAssembly,
            (long)addresses.AttackTargetInput,
            AsmHookBehaviour.DoNotExecuteOriginal);

        _actorVisibility = ActorVisibilityFeature.TryCreate(hooks, logger, prefix, addresses.ActorOpacityHook);
        _windowAnimationFix = BattleWindowAnimationFix.TryCreate(hooks, logger, prefix, addresses.BattleWindowCloseHook);

        string actorCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnActorCapture,
            out _actorCaptureWrapper);
        _actorCaptureHook = hooks.CreateAsmHook(
            PreservedCall(
                (_actorVisibility?.CaptureInstructions ?? Array.Empty<string>())
                    .Concat(["mov rcx, rdi", "mov rdx, rax"]).ToArray(),
                actorCall),
            (long)addresses.ActorAvailabilityHook,
            AsmHookBehaviour.ExecuteFirst);

        string actionCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnActionState,
            out _actionStateWrapper);
        _actionStateHook = hooks.CreateAsmHook(
            PreservedCall(
                ["mov rcx, rdi", "movzx edx, bx"],
                actionCall),
            (long)addresses.ActionStateHook,
            AsmHookBehaviour.ExecuteFirst);

        string mergedCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnMergedInput,
            out _mergedInputWrapper);
        _mergedInputHook = hooks.CreateAsmHook(
            PreservedCall(
                ["mov ecx, r9d"],
                mergedCall),
            (long)addresses.MergedInputWriter,
            AsmHookBehaviour.DoNotExecuteOriginal);

        string skillBaseCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnSkillBaseInput,
            out _skillBaseInputWrapper);
        var skillBaseAssembly = PreservedCall(
            [],
            skillBaseCall,
            ["mov [rsp+28h], rax"])
            .Concat(["bt ecx, 0Dh"])
            .ToArray();
        _skillBaseInputHook = hooks.CreateAsmHook(
            skillBaseAssembly,
            (long)addresses.SkillBaseInputReader,
            AsmHookBehaviour.DoNotExecuteOriginal);

        string specialConfirmPromptCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            OnSpecialConfirmPromptPoll,
            out _specialConfirmPromptWrapper);
        _specialConfirmPromptHook = hooks.CreateAsmHook(
            PreservedCall([], specialConfirmPromptCall),
            (long)addresses.SpecialConfirmReader + 4,
            AsmHookBehaviour.ExecuteFirst);

        string rushCombinedCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            ReadSourceFilteredRushInput,
            out _rushCombinedInputWrapper);
        var rushCombinedAssembly = PreservedCall(
            [],
            rushCombinedCall,
            ["mov [rsp+30h], rax"])
            .Concat(["test eax, 5008h"])
            .ToArray();
        _rushCombinedInputHook = hooks.CreateAsmHook(
            rushCombinedAssembly,
            (long)addresses.RushCombinedInputTest,
            AsmHookBehaviour.DoNotExecuteOriginal);

        string rushPrimaryCall = hooks.Utilities.GetAbsoluteCallMnemonics(
            ReadSourceFilteredRushInput,
            out _rushPrimaryInputWrapper);
        var rushPrimaryAssembly = PreservedCall(
            [],
            rushPrimaryCall,
            ["mov [rsp+30h], rax"])
            .Concat(["test eax, 1008h"])
            .ToArray();
        _rushPrimaryInputHook = hooks.CreateAsmHook(
            rushPrimaryAssembly,
            (long)addresses.RushPrimaryInputTest,
            AsmHookBehaviour.DoNotExecuteOriginal);

    }

    public BattleRuntime Runtime => _runtime;

    public void SetShowActiveCharacter(bool enabled)
        => _actorVisibility?.ApplyConfiguration(enabled);

    public void Start()
    {
        ThrowIfDisposed();
        if (_active)
            return;

        _specialConfirmPromptHook.Activate();
        _rushCombinedInputHook.Activate();
        _rushPrimaryInputHook.Activate();
        _menuSelectionHook.Activate();
        _personaStateHook.Activate();
        _skillStateHook.Activate();
        _combinedBattleHook.Activate();
        _attackInputHook.Activate();
        _actorCaptureHook.Activate();
        _actionStateHook.Activate();
        _mergedInputHook.Activate();
        _skillBaseInputHook.Activate();
        _active = true;
        _actorVisibility?.Start();
        _windowAnimationFix?.Start();

        _logger.WriteLine($"{_prefix} Battle hooks activated.");
    }

    public void OnInputEvent(InputEvent input) => _runtime.OnInputEvent(input);

    public void Suspend()
    {
        if (!_active)
            return;

        _windowAnimationFix?.Suspend();
        _actorVisibility?.Suspend();
        _skillBaseInputHook.Disable();
        _rushPrimaryInputHook.Disable();
        _rushCombinedInputHook.Disable();
        _specialConfirmPromptHook.Disable();
        _mergedInputHook.Disable();
        _actionStateHook.Disable();
        _actorCaptureHook.Disable();
        _actorVisibility?.ClearCapturedActor();
        _attackInputHook.Disable();
        _combinedBattleHook.Disable();
        _skillStateHook.Disable();
        _personaStateHook.Disable();
        _menuSelectionHook.Disable();
        _runtime.OnHooksSuspended();
        _active = false;

        _logger.WriteLine($"{_prefix} Battle hooks suspended; cached native pointers cleared.");
    }

    public void Resume()
    {
        ThrowIfDisposed();
        if (_active)
            return;

        _specialConfirmPromptHook.Enable();
        _rushCombinedInputHook.Enable();
        _rushPrimaryInputHook.Enable();
        _menuSelectionHook.Enable();
        _personaStateHook.Enable();
        _skillStateHook.Enable();
        _combinedBattleHook.Enable();
        _attackInputHook.Enable();
        _actorVisibility?.ClearCapturedActor();
        _actorCaptureHook.Enable();
        _actionStateHook.Enable();
        _mergedInputHook.Enable();
        _skillBaseInputHook.Enable();
        _active = true;
        _actorVisibility?.Resume();
        _windowAnimationFix?.Start();

        _logger.WriteLine($"{_prefix} Battle hooks resumed.");
    }

    private void OnMenuSelection(nint menuObject)
    {
        try { _runtime.OnMenuSelection(menuObject); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnMenuSelection), ex); }
    }

    private ushort OnPersonaState(ushort nativeState)
    {
        try { return _runtime.OnPersonaState(nativeState); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnPersonaState), ex); return nativeState; }
    }

    private ushort OnSkillState(nint skillStateObject, ushort nativeState)
    {
        try { return _runtime.OnSkillState(skillStateObject, nativeState); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnSkillState), ex); return nativeState; }
    }

    private ushort OnCombinedBattle(nint menuObject, ushort nativeState)
    {
        try { return _runtime.OnCombinedBattle(menuObject, nativeState); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnCombinedBattle), ex); return nativeState; }
    }

    private uint OnAttackInput()
    {
        try { return _runtime.OnAttackTargetInput(); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnAttackInput), ex); return _runtime.ReadProcessedInput(); }
    }

    private void OnActorCapture(nint battleContext, nint actor)
    {
        try { _runtime.OnActorCapture(battleContext, actor); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnActorCapture), ex); }
    }

    private void OnActionState(nint actionObject, ushort newAction)
    {
        try { _runtime.OnActionState(actionObject, newAction); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnActionState), ex); }
    }

    private void OnMergedInput(uint inputMask)
    {
        try { _runtime.OnMergedInput(inputMask); }
        catch (Exception ex)
        {
            LogCallbackFailure(nameof(OnMergedInput), ex);
            unsafe { *(uint*)_runtime.MergedInputTargetAddress = inputMask; }
        }
    }

    private uint OnSkillBaseInput()
    {
        try { return _runtime.OnSkillBaseInput(); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnSkillBaseInput), ex); return _runtime.ReadProcessedInput(); }
    }

    private void OnSpecialConfirmPromptPoll()
    {
        try { _runtime.OnSpecialConfirmPromptPoll(); }
        catch (Exception ex) { LogCallbackFailure(nameof(OnSpecialConfirmPromptPoll), ex); }
    }

    private uint ReadSourceFilteredRushInput()
    {
        try { return _runtime.ReadSourceFilteredRushInput(); }
        catch (Exception ex)
        {
            LogCallbackFailure(nameof(ReadSourceFilteredRushInput), ex);
            return _runtime.ReadProcessedInput();
        }
    }

    private void LogCallbackFailure(string callback, Exception ex)
    {
        _logger.WriteLine($"{_prefix} Native callback {callback} failed: {ex}");
    }

    private static string[] PreservedCall(
        IReadOnlyList<string> arguments,
        string callMnemonic,
        IReadOnlyList<string>? afterCall = null)
    {
        var result = new List<string>(32)
        {
            "use64",
            "pushfq",
            "push rax",
            "push rcx",
            "push rdx",
            "push r8",
            "push r9",
            "push r10",
            "push r11",
        };

        result.AddRange(arguments);
        result.Add("sub rsp, 20h");
        result.Add(callMnemonic);
        result.Add("add rsp, 20h");

        if (afterCall is not null)
            result.AddRange(afterCall);

        result.AddRange(
        [
            "pop r11",
            "pop r10",
            "pop r9",
            "pop r8",
            "pop rdx",
            "pop rcx",
            "pop rax",
            "popfq",
        ]);

        return result.ToArray();
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed)
            return;

        Suspend();
        _windowAnimationFix?.Dispose();
        _actorVisibility?.Dispose();
        _disposed = true;
    }
}

using Reloaded.Mod.Interfaces;
using p4g64.P5Controls64.Configuration;
using p4g64.P5Controls64.Game;
using p4g64.P5Controls64.Input;
using p4g64.P5Controls64.Memory;

namespace p4g64.P5Controls64.Battle;

public unsafe sealed class BattleRuntime
{
    private const byte NoPendingCommand = 0xFF;

    private const byte CommandTactics = 1;
    private const byte CommandGuard = 2;
    private const byte CommandAttack = 3;
    private const byte CommandSkill = 4;
    private const byte CommandPersona = 5;
    private const byte CommandItem = 6;
    private const byte CommandEscape = 7;

    private const uint SelectMask = 0x0001;
    private const uint StartMask = 0x0008;
    private const uint UpMask = 0x0010;
    private const uint DownMask = 0x0040;
    private const uint L1Mask = 0x0400;
    private const uint R1Mask = 0x0800;
    private const uint TriangleMask = 0x1000;
    private const uint CrossMask = 0x2000;
    private const uint CircleMask = 0x4000;
    private const uint SquareMask = 0x8000;

    private const uint AttackShortcutReleaseMask =
        TriangleMask | SquareMask | CircleMask | UpMask | SelectMask;

    private readonly GameAddresses _addresses;
    private readonly ILogger _logger;
    private readonly string _prefix;

    private int _keyboardInput;
    private int _controllerInput;

    private long _specialConfirmPromptBlockUntil;
    private Func<bool>? _specialPromptGlyphHeartbeatReader;
    private long _battleInputContextUntil;

    private bool _attackForegroundConfirmed;
    private bool _attackTargetActive;

    public event Action<bool>? AttackTargetActiveChanged;

    private int _personaSwitchRules;
    private int _switchFaceButtonLayout;
    private bool _debugLogging;

    private long _lastGuardedAccessWarningAt;
    public uint GuardedReadRejectCount;
    public uint GuardedWriteRejectCount;

    private nint _pendingMainCommandContext;
    private nint _returnToAttackAfterItemContext;
    private nint _returnToAttackAfterTacticsContext;
    private nint _personaRequestContext;
    private nint _personaTransitionContext;
    private nint _autoAttackContext;

    // Persona 5 policy state. P4G's native Persona permission bit is kept
    // consumed after a confirmed change and therefore doubles as the
    // authoritative next-turn reset signal. The separate one-More grant is
    // grandfathered only for the currently active 1 More.
    private bool _persona5ChangedThisTurn;
    private bool _persona5CurrentOneMoreUnlocked;
    private bool _persona5TemporaryPermissionGrant;
    private bool _persona5EquipConfirmationRecorded;
    private uint _persona5CommandPhaseSerial;

    public BattleRuntime(
        GameAddresses addresses,
        ILogger logger,
        string prefix,
        bool debugLogging,
        PersonaSwitchRules personaSwitchRules)
    {
        _addresses = addresses;
        _logger = logger;
        _prefix = prefix;
        _debugLogging = debugLogging;
        _personaSwitchRules = (int)personaSwitchRules;
        PendingMainCommand = NoPendingCommand;
        ActiveActorStatus = 0xFF;
        SkillActorStatus = 0xFF;
        AutoAttackEnabled = true;
        ReserveNativeNextEnabled = true;
    }

    public void SetDebugLogging(bool enabled) => _debugLogging = enabled;

    public void SetSwitchFaceButtonLayout(bool enabled)
    {
        bool previous = Volatile.Read(ref _switchFaceButtonLayout) != 0;
        Volatile.Write(ref _switchFaceButtonLayout, enabled ? 1 : 0);

        if (_debugLogging && previous != enabled)
        {
            _logger.WriteLine(
                $"{_prefix} Switch controller face-button layout: " +
                $"{(enabled ? "Square=Persona, Triangle=Item" : "disabled")}.");
        }
    }

    private bool UseSwitchFaceButtonLayout
        => Volatile.Read(ref _switchFaceButtonLayout) != 0;

    public PersonaSwitchRules CurrentPersonaSwitchRules
        => (PersonaSwitchRules)System.Threading.Volatile.Read(ref _personaSwitchRules);

    public void SetPersonaSwitchRules(PersonaSwitchRules rules)
    {
        PersonaSwitchRules previous = CurrentPersonaSwitchRules;
        System.Threading.Volatile.Write(ref _personaSwitchRules, (int)rules);

        if (previous != rules)
            ResetPersona5PolicyState();

        if (_debugLogging && previous != rules)
        {
            _logger.WriteLine(
                $"{_prefix} Persona switching policy changed: {previous} -> {rules}.");
        }
    }

    public nint MergedInputTargetAddress => _addresses.MergedInputTarget;
    public uint ReadProcessedInput() => ReadUInt32(_addresses.ProcessedInput);

    public void SetSpecialPromptGlyphHeartbeatReader(Func<bool> reader)
    {
        _specialPromptGlyphHeartbeatReader = reader
            ?? throw new ArgumentNullException(nameof(reader));
    }

    private bool IsSpecialConfirmPromptActive()
        => Environment.TickCount64 <=
           Volatile.Read(ref _specialConfirmPromptBlockUntil);

    public void OnSpecialConfirmPromptPoll()
    {
        MarkBattleInputContext();
        MarkSpecialConfirmPromptActive();
    }

    private void MarkBattleInputContext()
        => Volatile.Write(
            ref _battleInputContextUntil,
            Environment.TickCount64 + 150);

    private bool IsBattleInputContextActive()
        => Environment.TickCount64 <=
           Volatile.Read(ref _battleInputContextUntil);

    private void MarkSpecialConfirmPromptActive()
    {
        MarkBattleInputContext();

        Volatile.Write(
            ref _specialConfirmPromptBlockUntil,
            Environment.TickCount64 + 500);
    }

    public uint ReadSourceFilteredRushInput()
    {
        MarkBattleInputContext();

        if (_specialPromptGlyphHeartbeatReader?.Invoke() == true)
            MarkSpecialConfirmPromptActive();

        uint input = ReadProcessedInput();

        if (IsSpecialConfirmPromptActive())
            return input & ~(TriangleMask | StartMask);

        int keyboard = Volatile.Read(ref _keyboardInput);
        int controller = Volatile.Read(ref _controllerInput);

        bool keyboardTabHeld =
            (keyboard & (int)InputLibraryAction.Triangle) != 0;
        bool controllerOptionsHeld =
            (controller & (int)InputLibraryAction.Start) != 0;

        if (!keyboardTabHeld)
            input &= ~TriangleMask;

        if (!controllerOptionsHeld)
            input &= ~StartMask;

        return input;
    }

    public nint MenuObjectPtr;
    public nint BattleUiRootPtr;
    public nint BattleCommandMenuPtr;
    public nint SkillMenuPtr;
    public nint ItemMenuPtr;
    public nint TacticsMenuPtr;
    public nint PersonaMenuPtr;

    public nint SkillStateObjectPtr;
    public nint SkillBattleContextPtr;
    public nint SkillActorPtr;
    public ushort SkillActorId;
    public byte SkillActorStatus;

    public nint ActiveBattleContextPtr;
    public nint ActiveActorPtr;
    public ushort ActiveActorId;
    public byte ActiveActorStatus;

    public nint ActionObjectPtr;
    public ushort PreviousActionId;
    public ushort LastActionId;

    public uint MergedInputCurrent;
    public uint MergedInputLast;
    public uint MergedInputPressed;

    public bool SkillInputActive;
    public byte SkillSubmenuDepth;
    public byte AnalysisInputState;
    public bool PersonaEntryShoulderBlock;
    public bool ItemInputActive;
    public byte ItemSubmenuDepth;

    public bool PersonaRequestPending;
    public byte PersonaRequestDirection;
    public uint PersonaRequestCount;
    public uint PersonaRequestLastState;
    public uint PersonaRequestLastActor;

    public uint SkillR1BlockCount;
    public uint SkillR1LastOriginalInput;
    public uint SkillR1LastFilteredInput;
    public uint AnalysisEnterCount;
    public uint AnalysisR1PassCount;
    public uint AnalysisCloseCount;

    public bool AttackTargetActive
    {
        get => _attackTargetActive;
        set
        {
            if (_attackTargetActive == value)
                return;

            _attackTargetActive = value;
            AttackTargetActiveChanged?.Invoke(value);
        }
    }
    public uint MergedDownMapCount;
    public uint MergedDownLastOriginalInput;
    public uint MergedDownLastMappedInput;

    public byte ForcedPersonaState;
    public bool PersonaEquipEnabled;
    public byte ControllerState;
    public byte PersonaDirection;
    public byte PersonaStableTicks;
    public ushort PersonaTarget;
    public uint LastPersonaInput;

    public byte ForcedSkillState;
    public uint LastSkillInput;
    public uint PersonaEquipFinalizeCount;
    public byte PersonaEquipFinalizeLastOneMore;
    public byte PersonaRequestLastOneMore;
    public byte PersonaPermissionContextSource;
    public uint PersonaOneMoreBlockCount;

    public uint PersonaPolicyAllowedCount;
    public uint PersonaPolicyBlockedCount;
    public byte PersonaPolicyLastOneMore;
    public byte PersonaPolicyLastDecision;

    public bool ForceConfirm;
    public bool QueuePersonaAfterSkillExit;
    public bool QueueSkillAfterPersonaExit;
    public byte QueuedPersonaEntryState;
    public byte PendingMainCommand;
    public bool ReturnToAttackAfterItem;
    public bool ReturnToAttackAfterTactics;
    public bool AutoAttackPending;
    public byte AutoAttackDelay;

    public bool ForceAttackCancel;
    public bool AttackShortcutReady;

    public uint AttackShortcutBlockedMask;
    public uint AttackShortcutCarryRecoveryCount;
    public uint AttackForegroundRecoveryCount;
    public uint AttackForegroundRecoveryLastFlags;

    public uint AttackLastPhysicalInput;
    public uint SelectEscapeQueueCount;
    public bool ReserveNativeNextEnabled;
    public bool NextRequestedFromDown;
    public uint ReservedR1BlockCount;
    public uint ReservedR1LastInput;
    public uint AuthorizedDownR1Count;

    public bool AutoAttackEnabled;
    public bool AutoAttackInitialized;
    public byte AutoAttackSource;
    public byte AutoAttackLastSource;

    public void OnInputEvent(InputEvent input)
    {
        int current = (int)input.Action;
        int previous;

        if (input.Device == InputDevice.Keyboard)
            previous = Interlocked.Exchange(ref _keyboardInput, current);
        else
            previous = Interlocked.Exchange(ref _controllerInput, current);

        if (_debugLogging && current != previous)
        {
            int pressed = current & ~previous;
            int released = previous & ~current;

            _logger.WriteLine(
                $"{_prefix} InputLibrary snapshot: device={input.Device}, " +
                $"current=0x{current:X4}, previous=0x{previous:X4}, " +
                $"pressed=0x{pressed:X4}, released=0x{released:X4}, " +
                $"reportedEdge={input.RisingEdge}.");
        }
    }

    public void OnMergedInput(uint originalInput)
    {
        if (_specialPromptGlyphHeartbeatReader?.Invoke() == true)
            MarkSpecialConfirmPromptActive();

        ObservePersona5BattleHeartbeat("merged input");

        if (!IsBattleInputContextActive())
        {
            MergedInputCurrent = originalInput;
            MergedInputLast = originalInput;
            MergedInputPressed = 0;
            WriteUInt32(_addresses.MergedInputTarget, originalInput);
            return;
        }

        uint current = originalInput;
        MergedInputCurrent = current;

        if (PersonaEntryShoulderBlock && (current & (L1Mask | R1Mask)) == 0)
            PersonaEntryShoulderBlock = false;

        uint previous = MergedInputLast;
        MergedInputLast = current;
        uint pressed = current & ~previous;
        MergedInputPressed = pressed;

        RecoverConfirmedAttackForegroundIfNeeded();

        if (AnalysisInputState == 2 && (current & CircleMask) == 0)
            AnalysisInputState = 0;

        if (pressed != 0)
            RouteForegroundInput(pressed);

        uint filtered = originalInput;

        if ((originalInput & DownMask) == 0)
            NextRequestedFromDown = false;

        if (AnalysisInputState == 0 && ControllerState is not (2 or 4))
            filtered = ApplyContextualR1Reservation(filtered);

        if (AttackTargetActive && (filtered & DownMask) != 0)
        {
            NextRequestedFromDown = true;
            MergedDownLastOriginalInput = filtered;
            filtered &= ~DownMask;
            filtered |= R1Mask;
            MergedDownLastMappedInput = filtered;
            MergedDownMapCount++;
        }

        if (PersonaEntryShoulderBlock)
        {
            if ((filtered & (L1Mask | R1Mask)) != 0)
            {
                SkillR1LastOriginalInput = filtered;
                filtered &= ~(L1Mask | R1Mask);
                SkillR1LastFilteredInput = filtered;
                SkillR1BlockCount++;
            }
        }
        else if (ControllerState is not (2 or 4) &&
                 (PersonaRequestPending || QueuePersonaAfterSkillExit) &&
                 (filtered & R1Mask) != 0)
        {
            SkillR1LastOriginalInput = filtered;
            filtered &= ~R1Mask;
            SkillR1LastFilteredInput = filtered;
            SkillR1BlockCount++;
        }

        WriteUInt32(_addresses.MergedInputTarget, filtered);
    }

    private void RouteForegroundInput(uint pressed)
    {
        if (ControllerState is 2 or 4)
        {
            if ((pressed & CircleMask) != 0)
            {
                BlockAttackShortcutsUntilRelease(CircleMask);
                ArmQueueSkillAfterPersonaExit();
                ControllerState = 5;
                ForcedPersonaState = 1;
            }
            else if (ControllerState == 2 && (pressed & CrossMask) != 0)
            {
                MarkPersona5EquipConfirmed();
                ArmQueueSkillAfterPersonaExit();
                ControllerState = 3;
                ForcedPersonaState = 2;
            }

            return;
        }

        if (AnalysisInputState != 0)
        {
            if ((pressed & CircleMask) != 0)
            {
                BlockAttackShortcutsUntilRelease(CircleMask);
                AnalysisInputState = 2;
                AttackShortcutReady = false;
                AttackTargetActive = false;
                AnalysisCloseCount++;

                if (ItemInputActive && ItemSubmenuDepth == 2)
                    ItemSubmenuDepth = 1;
                else if (SkillInputActive && SkillSubmenuDepth == 2)
                    SkillSubmenuDepth = 1;
            }
            else if ((pressed & R1Mask) != 0)
            {
                AnalysisR1PassCount++;
            }

            return;
        }

        if (AttackTargetActive && (pressed & L1Mask) != 0)
        {
            LeaveConfirmedAttackForeground();
            AnalysisInputState = 1;
            AttackTargetActive = false;
            AnalysisEnterCount++;
            return;
        }

        if (ItemInputActive)
        {
            if ((pressed & CircleMask) != 0)
            {
                BlockAttackShortcutsUntilRelease(CircleMask);
                AttackShortcutReady = false;
                AttackTargetActive = false;

                if (ItemSubmenuDepth == 0)
                {
                    ItemInputActive = false;
                    ItemSubmenuDepth = 0;
                    ArmReturnToAttackAfterItem();
                }
                else
                {
                    ItemSubmenuDepth--;
                }
            }
            else if ((pressed & CrossMask) != 0 && ItemSubmenuDepth == 0)
            {
                ItemSubmenuDepth = 1;
            }
            else if ((pressed & L1Mask) != 0 && ItemSubmenuDepth != 0)
            {
                ItemSubmenuDepth = 2;
                AnalysisInputState = 1;
                AnalysisEnterCount++;
            }

            return;
        }

        if (!SkillInputActive || SkillSubmenuDepth == 0)
            return;

        if ((pressed & CircleMask) != 0 && SkillSubmenuDepth == 1)
        {
            BlockAttackShortcutsUntilRelease(CircleMask);
            SkillSubmenuDepth = 0;
            return;
        }

        if ((pressed & L1Mask) != 0 && SkillSubmenuDepth == 1)
        {
            SkillSubmenuDepth = 2;
            AnalysisInputState = 1;
            AttackTargetActive = false;
            AnalysisEnterCount++;
        }
    }

    private uint ApplyContextualR1Reservation(uint input)
    {
        bool reserve = AttackTargetActive || SkillInputActive || (ItemInputActive && ItemSubmenuDepth != 0);
        if (!reserve || (input & R1Mask) == 0)
            return input;

        ReservedR1LastInput = input;
        ReservedR1BlockCount++;
        return input & ~R1Mask;
    }

    public uint OnSkillBaseInput()
    {
        MarkBattleInputContext();
        DropStaleContextBoundWork();
        uint processed = ReadUInt32(_addresses.ProcessedInput);

        if (AnalysisInputState != 0 || SkillSubmenuDepth != 0)
            return processed;

        if ((processed & CircleMask) != 0)
        {
            BlockAttackShortcutsUntilRelease(CircleMask);
            PersonaRequestPending = false;
            PersonaRequestDirection = 0;
            SkillInputActive = false;
            SkillSubmenuDepth = 0;
            AnalysisInputState = 0;
            AttackShortcutReady = false;
            AttackTargetActive = false;
            ArmAutoAttack(3);
            return processed;
        }

        uint shoulders = MergedInputCurrent & (L1Mask | R1Mask);
        if (shoulders == 0)
        {
            PersonaEntryShoulderBlock = false;
            return processed;
        }

        processed &= ~(L1Mask | R1Mask);

        if (PersonaEntryShoulderBlock || ControllerState != 0)
            return processed;

        PersonaEntryShoulderBlock = true;
        if (PersonaRequestPending)
            return processed;

        PersonaRequestDirection = (shoulders & L1Mask) != 0 ? (byte)2 : (byte)1;
        ArmPersonaRequest();
        PersonaRequestCount++;
        return processed;
    }

    public void OnMenuSelection(nint menuObject)
    {
        MarkBattleInputContext();

        if (menuObject == 0)
            return;

        if (menuObject == SkillMenuPtr || menuObject == ItemMenuPtr ||
            menuObject == TacticsMenuPtr || menuObject == PersonaMenuPtr)
            return;

        CaptureMainMenu(menuObject);
    }

    public ushort OnPersonaState(ushort nativeState)
    {
        MarkBattleInputContext();
        DropStaleContextBoundWork();
        uint current = ReadUInt32(_addresses.ProcessedInput);
        uint pressed = current & ~LastPersonaInput;
        LastPersonaInput = current;

        switch (ControllerState)
        {
            case 1:
                WaitForPersonaDetails();
                break;
            case 2:
                if ((pressed & CircleMask) != 0)
                {
                    ArmQueueSkillAfterPersonaExit();
                    ControllerState = 5;
                    ForcedPersonaState = 1;
                }
                else if (PersonaEquipEnabled && (pressed & CrossMask) != 0)
                {
                    MarkPersona5EquipConfirmed();
                    ArmQueueSkillAfterPersonaExit();
                    ControllerState = 3;
                    ForcedPersonaState = 2;
                }
                break;
            case 4:
                if ((pressed & CircleMask) != 0)
                {
                    ArmQueueSkillAfterPersonaExit();
                    ControllerState = 5;
                    ForcedPersonaState = 1;
                }
                break;
            case 5:
                if (QueueSkillAfterPersonaExit && ForcedPersonaState == 0)
                    ForcedPersonaState = 1;
                break;
        }

        byte forced = ForcedPersonaState;
        ForcedPersonaState = 0;
        return forced is >= 1 and <= 3 ? forced : nativeState;
    }

    private void WaitForPersonaDetails()
    {
        nint menu = PersonaMenuPtr;
        if (!IsCurrentPersonaMenu(menu))
        {
            PersonaStableTicks = 0;
            return;
        }

        if (!TryReadDynamic(menu, 0x50, out uint signature, "Persona details signature") ||
            !TryReadDynamic(menu, 0x54, out uint mode, "Persona details mode") ||
            !TryReadDynamic(menu, 0x08, out ushort count, "Persona count"))
        {
            PersonaStableTicks = 0;
            InvalidateBattleUiSnapshot("Persona details read rejected");
            return;
        }

        if (signature != 0x08000400 || mode != 0 || count == 0)
        {
            PersonaStableTicks = 0;
            return;
        }

        if (PersonaStableTicks == 0)
        {
            if (PersonaDirection == 2)
                PersonaTarget = (ushort)(count - 1);
            else
                PersonaTarget = count <= 1 ? (ushort)0 : (ushort)1;

            if (!TryWriteDynamic(menu, 0x04, PersonaTarget, "Persona target index"))
            {
                PersonaStableTicks = 0;
                InvalidateBattleUiSnapshot("Persona target write rejected");
                return;
            }

            if (PersonaDirection == 2 &&
                (!TryWriteDynamic(menu, 0x02, (byte)4, "Persona previous state") ||
                 !TryWriteDynamic(menu, 0x86, (byte)4, "Persona previous mirror state")))
            {
                PersonaStableTicks = 0;
                InvalidateBattleUiSnapshot("Persona previous-state write rejected");
                return;
            }

            PersonaStableTicks = 1;
        }

        ControllerState = 2;
    }

    public ushort OnSkillState(nint skillStateObject, ushort nativeState)
    {
        MarkBattleInputContext();
        DropStaleContextBoundWork();

        SkillStateObjectPtr = skillStateObject;
        SkillBattleContextPtr = ActiveBattleContextPtr;

        if (!SkillInputActive)
        {
            SkillSubmenuDepth = 0;
            AnalysisInputState = 0;
        }
        SkillInputActive = true;

        SkillActorPtr = ActiveActorPtr;
        if (SkillActorPtr != 0)
        {
            SkillActorStatus = ActiveActorStatus;
            SkillActorId = ActiveActorId;
        }
        else
        {
            SkillActorStatus = 0xFF;
            SkillActorId = 0;
        }

        if (ControllerState == 3)
            FinalizePersonaEquip(SkillBattleContextPtr);

        if (PersonaRequestPending && ControllerState == 0)
            ConsumePersonaRequest(SkillBattleContextPtr);

        if (nativeState == 2 && ControllerState == 0)
        {
            SkillSubmenuDepth = 1;
            AnalysisInputState = 0;
        }

        if (nativeState == 1)
            HandleNaturalSkillExit();

        byte forced = ForcedSkillState;
        ForcedSkillState = 0;
        return forced is >= 1 and <= 3 ? forced : nativeState;
    }

    private void FinalizePersonaEquip(nint fallbackContext)
    {
        PersonaEquipFinalizeCount++;
        QueueSkillAfterPersonaExit = false;
        QueuePersonaAfterSkillExit = false;
        QueuedPersonaEntryState = 0;
        ForcedPersonaState = 0;
        ForcedSkillState = 0;
        PersonaRequestPending = false;
        PersonaRequestDirection = 0;
        ControllerState = 0;
        PersonaDirection = 0;
        PersonaStableTicks = 0;
        PersonaTarget = 0;

        nint context = ActiveBattleContextPtr;
        if (context == 0)
        {
            context = fallbackContext;
            PersonaPermissionContextSource = 2;
        }
        else if (context != fallbackContext)
        {
            PersonaPermissionContextSource = 1;
        }

        byte oneMore = 0;
        if (context != 0 &&
            !TryReadDynamic(context, 0x30, out oneMore, "Persona equip 1 More state"))
        {
            if (context == ActiveBattleContextPtr)
                InvalidateActiveBattleSnapshot("Persona equip context read rejected");
            context = 0;
        }

        PersonaEquipFinalizeLastOneMore = oneMore;

        PersonaSwitchRules rules = CurrentPersonaSwitchRules;
        if (rules == PersonaSwitchRules.Persona5)
        {
            MarkPersona5EquipConfirmed();
            _persona5TemporaryPermissionGrant = false;

            if (context != 0)
                SetPersonaPermission(context, false);

        }
        else if (context != 0 && rules == PersonaSwitchRules.Persona4)
        {
            SetPersonaPermission(context, false);
        }
        else if (context != 0 && rules == PersonaSwitchRules.Infinite)
        {
            SetPersonaPermission(context, true);
        }

        ResetPersonaSelection();
    }

    private void ConsumePersonaRequest(nint fallbackContext)
    {
        ushort actorId = SkillActorId != 0 ? SkillActorId : ActiveActorId;
        if (actorId == 0 || PersonaRequestDirection == 0)
            return;

        PersonaRequestLastActor = actorId;
        PersonaDirection = PersonaRequestDirection;
        PersonaRequestPending = false;
        PersonaRequestDirection = 0;
        SkillInputActive = false;
        SkillSubmenuDepth = 0;
        AnalysisInputState = 0;

        if (actorId != 1)
        {
            ControllerState = 4;
            QueuedPersonaEntryState = 0;
            ArmQueuePersonaAfterSkillExit();
            ForcedSkillState = 1;
            PersonaRequestLastState = 4;
            return;
        }

        nint context = ActiveBattleContextPtr;
        if (context == 0)
        {
            context = SkillBattleContextPtr != 0 ? SkillBattleContextPtr : fallbackContext;
            PersonaPermissionContextSource = 2;
        }
        else
        {
            PersonaPermissionContextSource = 1;
        }

        byte oneMore = 1;
        if (context != 0 &&
            !TryReadDynamic(context, 0x30, out oneMore, "Persona request 1 More state"))
        {
            if (context == ActiveBattleContextPtr)
                InvalidateActiveBattleSnapshot("Persona request context read rejected");
            context = 0;
            oneMore = 1;
        }

        PersonaRequestLastOneMore = oneMore;

        if (CurrentPersonaSwitchRules == PersonaSwitchRules.Persona5)
            _persona5EquipConfirmationRecorded = false;

        if (!CanSwitchPersona(context, oneMore))
        {
            if (CurrentPersonaSwitchRules == PersonaSwitchRules.Persona5)
            {
                _persona5TemporaryPermissionGrant = false;
                if (context != 0)
                    SetPersonaPermission(context, false);
            }

            ControllerState = 0;
            QueuedPersonaEntryState = 0;
            QueuePersonaAfterSkillExit = false;
            QueueSkillAfterPersonaExit = false;
            ForcedSkillState = 0;
            ForcedPersonaState = 0;
            ForceConfirm = false;
            AutoAttackPending = false;
            AutoAttackDelay = 0;
            SkillInputActive = true;
            PersonaRequestLastState = 6;
            PersonaPolicyBlockedCount++;
            if (CurrentPersonaSwitchRules == PersonaSwitchRules.Persona5 && oneMore != 0)
                PersonaOneMoreBlockCount++;

            if (_debugLogging)
            {
                _logger.WriteLine(
                    $"{_prefix} Persona request blocked: policy={CurrentPersonaSwitchRules}, " +
                    $"actor={actorId}, oneMore={oneMore}, " +
                    $"nativePermission={HasNativePersonaPermission(context)}.");
            }

            return;
        }

        PersonaPolicyAllowedCount++;

        if (context != 0 &&
            CurrentPersonaSwitchRules != PersonaSwitchRules.Persona4)
        {
            if (CurrentPersonaSwitchRules == PersonaSwitchRules.Persona5)
                _persona5TemporaryPermissionGrant = true;

            SetPersonaPermission(context, true);
        }
        PersonaStableTicks = 0;
        PersonaTarget = 0;
        ControllerState = 1;
        QueuedPersonaEntryState = 3;
        ArmQueuePersonaAfterSkillExit();
        ForcedSkillState = 1;
        PersonaRequestLastState = 1;
    }

    private void HandleNaturalSkillExit()
    {
        SkillInputActive = false;
        SkillSubmenuDepth = 0;
        AnalysisInputState = 0;

        if (ControllerState != 0)
            return;

        PersonaRequestPending = false;
        PersonaRequestDirection = 0;

        if (QueuePersonaAfterSkillExit || QueueSkillAfterPersonaExit || !AutoAttackEnabled)
            return;

        ArmAutoAttack(3);
    }

    public ushort OnCombinedBattle(nint menuObject, ushort nativeState)
    {
        MarkBattleInputContext();
        DropStaleContextBoundWork();
        CaptureMainMenu(menuObject);

        if (QueuePersonaAfterSkillExit)
        {
            if (!IsMainMenu(menuObject))
                return nativeState;

            QueuePersonaAfterSkillExit = false;
            AutoAttackPending = false;
            AutoAttackDelay = 0;
            LeaveConfirmedAttackForeground();
            if (!TryWriteMainMenuCommand(menuObject, CommandPersona, "queued Persona dispatch"))
                return nativeState;

            byte entry = QueuedPersonaEntryState;
            QueuedPersonaEntryState = 0;
            if (entry != 0)
                ForcedPersonaState = entry;

            return 2;
        }

        if (QueueSkillAfterPersonaExit)
        {
            if (!IsMainMenu(menuObject))
                return nativeState;

            QueueSkillAfterPersonaExit = false;
            AutoAttackPending = false;
            AutoAttackDelay = 0;
            LeaveConfirmedAttackForeground();
            if (!TryWriteMainMenuCommand(menuObject, CommandSkill, "queued Skill dispatch"))
                return nativeState;

            nint personaReturnContext =
                ActiveBattleContextPtr != 0
                    ? ActiveBattleContextPtr
                    : SkillBattleContextPtr;

            PersonaSwitchRules returnRules = CurrentPersonaSwitchRules;
            if (returnRules == PersonaSwitchRules.Persona5)
            {
                if (ControllerState == 3)
                    MarkPersona5EquipConfirmed();

                _persona5TemporaryPermissionGrant = false;
                if (personaReturnContext != 0 && _persona5ChangedThisTurn)
                    SetPersonaPermission(personaReturnContext, false);

            }
            else if (returnRules == PersonaSwitchRules.Infinite &&
                     ControllerState == 3 &&
                     personaReturnContext != 0)
            {
                SetPersonaPermission(personaReturnContext, true);
            }

            ControllerState = 0;
            PersonaDirection = 0;
            PersonaStableTicks = 0;
            PersonaTarget = 0;
            ResetPersonaSelection();
            return 2;
        }

        if (PendingMainCommand != NoPendingCommand)
        {
            if (!IsMainMenu(menuObject))
                return nativeState;

            byte command = PendingMainCommand;
            PendingMainCommand = NoPendingCommand;
            AutoAttackPending = false;
            AutoAttackDelay = 0;
            AttackShortcutReady = false;
            SetConfirmedMainCommand(command);
            if (!TryWriteMainMenuCommand(menuObject, command, "queued main-command dispatch"))
                return nativeState;
            return 2;
        }

        if (ReturnToAttackAfterItem)
        {
            if (!IsMainMenu(menuObject))
                return nativeState;

            ReturnToAttackAfterItem = false;
            ItemInputActive = false;
            ItemSubmenuDepth = 0;
            AutoAttackPending = false;
            AutoAttackDelay = 0;
            AutoAttackSource = 0;
            AutoAttackLastSource = 4;
            ConfirmAttackForeground();
            if (!TryWriteMainMenuCommand(menuObject, CommandAttack, "return-to-Attack dispatch"))
                return nativeState;
            return 2;
        }

        if (ReturnToAttackAfterTactics)
        {
            if (!IsMainMenu(menuObject))
                return nativeState;

            ReturnToAttackAfterTactics = false;
            AutoAttackPending = false;
            AutoAttackDelay = 0;
            AutoAttackSource = 0;
            AutoAttackLastSource = 5;
            ConfirmAttackForeground();
            if (!TryWriteMainMenuCommand(menuObject, CommandAttack, "return-to-Attack dispatch"))
                return nativeState;
            return 2;
        }

        if (AutoAttackPending)
        {
            if (!IsMainMenu(menuObject))
                return nativeState;

            if (AutoAttackDelay != 0)
            {
                AutoAttackDelay--;
                return nativeState;
            }

            AutoAttackPending = false;
            AttackShortcutReady = false;
            AutoAttackLastSource = AutoAttackSource;
            AutoAttackSource = 0;
            ConfirmAttackForeground();
            if (!TryWriteMainMenuCommand(menuObject, CommandAttack, "return-to-Attack dispatch"))
                return nativeState;
            return 2;
        }

        if (ForceConfirm && IsMainMenu(menuObject))
        {
            ForceConfirm = false;
            return 2;
        }

        if (IsMainMenu(menuObject) && nativeState == 2)
        {
            if (!TryReadMainMenuCommand(menuObject, out ushort nativeCommand))
                return nativeState;

            if (nativeCommand is >= CommandTactics and <= CommandEscape)
                SetConfirmedMainCommand((byte)nativeCommand);
        }

        return nativeState;
    }

    public uint OnAttackTargetInput()
    {
        MarkBattleInputContext();
        DropStaleContextBoundWork();
        uint nativeInput = ReadUInt32(_addresses.ProcessedInput);
        AttackLastPhysicalInput = nativeInput;

        uint input = BuildSourceAwareAttackInput(nativeInput);

        if (ReserveNativeNextEnabled && (input & R1Mask) != 0)
        {
            if (NextRequestedFromDown)
            {
                AuthorizedDownR1Count++;
            }
            else
            {
                ReservedR1LastInput = input;
                input &= ~R1Mask;
                ReservedR1BlockCount++;
            }
        }

        RecoverConfirmedAttackForegroundIfNeeded();

        AttackTargetActive =
            AnalysisInputState == 0 &&
            !SkillInputActive &&
            !ItemInputActive &&
            ControllerState == 0;

        if (AttackTargetActive &&
            PendingMainCommand == NoPendingCommand)
        {
            input = RunAaAttackShortcutRouter(input);
        }

        if (ForceAttackCancel)
        {
            ForceAttackCancel = false;
            input |= CircleMask;
        }

        return input;
    }

    private uint BuildSourceAwareAttackInput(uint nativeInput)
    {
        uint input = nativeInput;

        int keyboard = Volatile.Read(ref _keyboardInput);
        int controller = Volatile.Read(ref _controllerInput);

        bool keyboardPersona =
            (keyboard & (int)InputLibraryAction.R1) != 0;
        bool controllerTriangle =
            (controller & (int)InputLibraryAction.Triangle) != 0;

        if (UseSwitchFaceButtonLayout)
        {
            input &= ~(StartMask | TriangleMask | SquareMask | R1Mask);

            bool keyboardItem =
                (keyboard & (int)InputLibraryAction.Square) != 0;
            bool controllerSquare =
                (controller & (int)InputLibraryAction.Square) != 0;

            if (keyboardPersona || controllerSquare)
                input |= TriangleMask;

            if (keyboardItem || controllerTriangle)
                input |= SquareMask;
        }
        else
        {
            input &= ~(StartMask | TriangleMask | R1Mask);

            if (keyboardPersona || controllerTriangle)
                input |= TriangleMask;
        }

        if (NextRequestedFromDown && (nativeInput & R1Mask) != 0)
            input |= R1Mask;

        return input;
    }

    private uint RunAaAttackShortcutRouter(uint input)
    {
        uint held = input & AttackShortcutReleaseMask;

        AttackShortcutBlockedMask &= held;
        uint blocked = AttackShortcutBlockedMask;
        input &= ~blocked;
        uint eligible = held & ~blocked;

        if (!AttackShortcutReady)
        {
            AttackShortcutReady = true;

            if (blocked != 0)
            {
                AttackShortcutCarryRecoveryCount++;

                if (_debugLogging)
                {
                    _logger.WriteLine(
                        $"{_prefix} Attack shortcut carry guard armed: " +
                        $"blocked=0x{blocked:X4}, eligible=0x{eligible:X4}.");
                }
            }
        }

        if (eligible == 0)
            return input;

        byte command = NoPendingCommand;

        if ((eligible & TriangleMask) != 0)
        {
            command = CommandSkill;

            int keyboard = Volatile.Read(ref _keyboardInput);
            if ((keyboard & (int)InputLibraryAction.R1) != 0)
                PersonaEntryShoulderBlock = true;
        }
        else if ((eligible & SquareMask) != 0)
        {
            ItemInputActive = true;
            ItemSubmenuDepth = 0;
            ReturnToAttackAfterItem = false;
            command = CommandItem;
        }
        else if ((eligible & CircleMask) != 0)
        {
            command = CommandGuard;
        }
        else if ((eligible & UpMask) != 0)
        {
            ArmReturnToAttackAfterTactics();
            command = CommandTactics;
        }
        else if ((eligible & SelectMask) != 0)
        {
            command = CommandEscape;
            SelectEscapeQueueCount++;

            ClearProcessedInputBit(SelectMask);
            input &= ~SelectMask;
        }

        if (command == NoPendingCommand)
            return input;

        ArmPendingMainCommand(command);
        LeaveConfirmedAttackForeground();

        BlockAttackShortcutsUntilRelease(held);
        AttackShortcutReady = false;

        input |= CircleMask;

        if (_debugLogging)
        {
            _logger.WriteLine(
                $"{_prefix} AA shortcut queued command {command}; " +
                $"input=0x{input:X4}, blocked=0x{AttackShortcutBlockedMask:X4}.");
        }

        return input;
    }

    private void BlockAttackShortcutsUntilRelease(uint mask)
        => AttackShortcutBlockedMask |= mask & AttackShortcutReleaseMask;

    private void SetConfirmedMainCommand(byte command)
    {
        if (command == CommandAttack)
            ConfirmAttackForeground();
        else
            LeaveConfirmedAttackForeground();
    }

    private void LeaveConfirmedAttackForeground()
    {
        _attackForegroundConfirmed = false;
        AttackTargetActive = false;
    }

    private void ConfirmAttackForeground()
    {
        bool newlyConfirmed = !_attackForegroundConfirmed;
        _attackForegroundConfirmed = true;
        AttackTargetActive = false;

        RecoverConfirmedAttackForegroundIfNeeded();

        if (newlyConfirmed)
        {
            uint carried =
                BuildSourceAwareAttackInput(ReadProcessedInput()) &
                AttackShortcutReleaseMask;

            BlockAttackShortcutsUntilRelease(carried);
            AttackShortcutReady = false;
        }
    }

    private void RecoverConfirmedAttackForegroundIfNeeded()
    {
        if (!_attackForegroundConfirmed)
            return;

        uint stale = 0;
        if (SkillInputActive)
            stale |= 0x01;
        if (ItemInputActive)
            stale |= 0x02;
        if (AnalysisInputState != 0)
            stale |= 0x04;
        if (ControllerState != 0)
            stale |= 0x08;
        if (PersonaRequestPending || QueuePersonaAfterSkillExit ||
            QueueSkillAfterPersonaExit)
            stale |= 0x10;

        if (stale == 0)
            return;

        SkillInputActive = false;
        SkillSubmenuDepth = 0;
        ItemInputActive = false;
        ItemSubmenuDepth = 0;
        AnalysisInputState = 0;
        ControllerState = 0;
        PersonaEntryShoulderBlock = false;
        PersonaRequestPending = false;
        PersonaRequestDirection = 0;
        QueuePersonaAfterSkillExit = false;
        QueueSkillAfterPersonaExit = false;
        QueuedPersonaEntryState = 0;
        ForcedSkillState = 0;
        ForcedPersonaState = 0;

        AttackForegroundRecoveryLastFlags = stale;
        AttackForegroundRecoveryCount++;

        if (_debugLogging)
        {
            _logger.WriteLine(
                $"{_prefix} Recovered stale Attack foreground ownership: " +
                $"flags=0x{stale:X2}, count={AttackForegroundRecoveryCount}.");
        }
    }

    public void OnActorCapture(nint battleContext, nint actor)
    {
        MarkBattleInputContext();

        if (battleContext == 0)
        {
            InvalidateActiveBattleSnapshot("actor hook supplied a null context");
            return;
        }

        if (actor == 0)
        {
            InvalidateActiveActorSnapshot();
            return;
        }

        if (!TryReadDynamic(actor, 0xA2, out byte actorStatus, "actor status") ||
            !TryReadDynamic(actor, 0xA4, out ushort actorId, "actor id"))
        {
            InvalidateActiveActorSnapshot();
            return;
        }

        bool actorChanged = ActiveActorId != 0 && ActiveActorId != actorId;
        if (CurrentPersonaSwitchRules == PersonaSwitchRules.Persona5 && actorChanged)
        {
            if (_debugLogging)
            {
                _logger.WriteLine(
                    $"{_prefix} Persona 5 turn state reset: active actor changed " +
                    $"{ActiveActorId} -> {actorId}.");
            }

            ResetPersona5PolicyState();
        }

        bool contextChanged = ActiveBattleContextPtr != battleContext;

        if (contextChanged)
        {
            ActiveBattleContextPtr = battleContext;
            DropStaleContextBoundWork();

            bool protectedTransition =
                SkillInputActive || PersonaRequestPending || ControllerState != 0 ||
                QueuePersonaAfterSkillExit || QueueSkillAfterPersonaExit;

            if (!protectedTransition)
                ResetIdleContextState();
        }

        ActiveActorPtr = actor;
        ActiveActorStatus = actorStatus;
        ActiveActorId = actorId;

        ObservePersona5BattleHeartbeat("actor capture");

        if (AutoAttackEnabled && !AutoAttackInitialized && ActiveActorStatus == 0 && ActiveActorId != 0)
        {
            AutoAttackInitialized = true;
            ArmAutoAttack(1);
        }
    }

    public void OnActionState(nint actionObject, ushort newAction)
    {
        MarkBattleInputContext();

        if (actionObject == 0)
            return;

        if (!TryReadDynamic(actionObject, 0x0C, out ushort previous, "action state"))
        {
            ActionObjectPtr = 0;
            return;
        }

        PreviousActionId = previous;
        ActionObjectPtr = actionObject;
        LastActionId = newAction;

        ObservePersona5BattleHeartbeat("action state");

        if (newAction == 5 && previous != 5)
        {
            bool personaReturnInProgress =
                previous == 30 ||
                ControllerState != 0 ||
                PersonaRequestPending ||
                QueuePersonaAfterSkillExit ||
                QueueSkillAfterPersonaExit ||
                _persona5TemporaryPermissionGrant;

            if (!personaReturnInProgress)
            {
                OnPersona5CommandPhaseStart(previous);
            }
            else if (_debugLogging &&
                     CurrentPersonaSwitchRules == PersonaSwitchRules.Persona5 &&
                     _persona5ChangedThisTurn)
            {
                _logger.WriteLine(
                    $"{_prefix} Persona 5 action-5 transition ignored as Persona return: " +
                    $"previousAction={previous}, controllerState={ControllerState}, " +
                    $"requestPending={PersonaRequestPending}, " +
                    $"queuePersona={QueuePersonaAfterSkillExit}, " +
                    $"queueSkill={QueueSkillAfterPersonaExit}, " +
                    $"temporaryGrant={_persona5TemporaryPermissionGrant}.");
            }
        }

        if (previous != newAction)
        {
            AttackShortcutReady = false;
            AttackTargetActive = false;
        }

        if (!AutoAttackEnabled || newAction != 5 || previous == 5)
            return;

        SkillInputActive = false;
        SkillSubmenuDepth = 0;
        AnalysisInputState = 0;
        ItemInputActive = false;
        ItemSubmenuDepth = 0;
        ControllerState = 0;
        PersonaEntryShoulderBlock = false;
        PersonaRequestPending = false;
        PersonaRequestDirection = 0;
        PersonaDirection = 0;
        PersonaStableTicks = 0;
        PersonaTarget = 0;
        QueuePersonaAfterSkillExit = false;
        QueueSkillAfterPersonaExit = false;
        QueuedPersonaEntryState = 0;
        ForcedSkillState = 0;
        ForcedPersonaState = 0;
        ForceConfirm = false;
        ReturnToAttackAfterItem = false;
        ReturnToAttackAfterTactics = false;
        PendingMainCommand = NoPendingCommand;
        AttackShortcutBlockedMask = 0;
        AttackShortcutReady = false;
        LeaveConfirmedAttackForeground();
        NextRequestedFromDown = false;
        AutoAttackInitialized = true;
        ArmAutoAttack(2);
    }

    private void ArmPendingMainCommand(byte command)
    {
        PendingMainCommand = command;
        _pendingMainCommandContext = ActiveBattleContextPtr;
    }

    private void ArmReturnToAttackAfterItem()
    {
        ReturnToAttackAfterItem = true;
        _returnToAttackAfterItemContext = ActiveBattleContextPtr;
    }

    private void ArmReturnToAttackAfterTactics()
    {
        ReturnToAttackAfterTactics = true;
        _returnToAttackAfterTacticsContext = ActiveBattleContextPtr;
    }

    private void ArmPersonaRequest()
    {
        PersonaRequestPending = true;
        _personaRequestContext = ActiveBattleContextPtr;
    }

    private void ArmQueuePersonaAfterSkillExit()
    {
        QueuePersonaAfterSkillExit = true;
        _personaTransitionContext = ActiveBattleContextPtr;
    }

    private void ArmQueueSkillAfterPersonaExit()
    {
        QueueSkillAfterPersonaExit = true;
        _personaTransitionContext = ActiveBattleContextPtr;
    }

    private void ArmAutoAttack(byte source, byte delay = 0)
    {
        AutoAttackPending = true;
        AutoAttackDelay = delay;
        AutoAttackSource = source;
        _autoAttackContext = ActiveBattleContextPtr;
    }

    private bool IsContextStampCurrent(nint stamp)
        => stamp != 0 &&
           ActiveBattleContextPtr != 0 &&
           stamp == ActiveBattleContextPtr;

    private void DropStaleContextBoundWork()
    {
        uint dropped = 0;

        if (PendingMainCommand != NoPendingCommand &&
            !IsContextStampCurrent(_pendingMainCommandContext))
        {
            PendingMainCommand = NoPendingCommand;
            _pendingMainCommandContext = 0;
            dropped |= 0x01;
        }

        if (ReturnToAttackAfterItem &&
            !IsContextStampCurrent(_returnToAttackAfterItemContext))
        {
            ReturnToAttackAfterItem = false;
            _returnToAttackAfterItemContext = 0;
            dropped |= 0x02;
        }

        if (ReturnToAttackAfterTactics &&
            !IsContextStampCurrent(_returnToAttackAfterTacticsContext))
        {
            ReturnToAttackAfterTactics = false;
            _returnToAttackAfterTacticsContext = 0;
            dropped |= 0x04;
        }

        if (PersonaRequestPending &&
            !IsContextStampCurrent(_personaRequestContext))
        {
            PersonaRequestPending = false;
            PersonaRequestDirection = 0;
            _personaRequestContext = 0;
            dropped |= 0x08;
        }

        if ((QueuePersonaAfterSkillExit || QueueSkillAfterPersonaExit) &&
            !IsContextStampCurrent(_personaTransitionContext))
        {
            QueuePersonaAfterSkillExit = false;
            QueueSkillAfterPersonaExit = false;
            QueuedPersonaEntryState = 0;
            ForcedSkillState = 0;
            ForcedPersonaState = 0;
            ControllerState = 0;
            _personaTransitionContext = 0;
            dropped |= 0x10;
        }

        if (AutoAttackPending &&
            !IsContextStampCurrent(_autoAttackContext))
        {
            AutoAttackPending = false;
            AutoAttackDelay = 0;
            AutoAttackSource = 0;
            _autoAttackContext = 0;
            dropped |= 0x20;
        }

        if (_debugLogging && dropped != 0)
        {
            _logger.WriteLine(
                $"{_prefix} Discarded stale context-bound work: flags=0x{dropped:X2}, " +
                $"activeContext=0x{ActiveBattleContextPtr:X}.");
        }
    }

    private bool TryReadDynamic<T>(
        nint baseAddress,
        int offset,
        out T value,
        string operation)
        where T : unmanaged
    {
        if (GuardedNativeMemory.TryRead(baseAddress, offset, out value))
            return true;

        GuardedReadRejectCount++;
        ReportRejectedNativeAccess("read", baseAddress, offset, operation);
        return false;
    }

    private bool TryWriteDynamic<T>(
        nint baseAddress,
        int offset,
        T value,
        string operation)
        where T : unmanaged
    {
        if (GuardedNativeMemory.TryWrite(baseAddress, offset, value))
            return true;

        GuardedWriteRejectCount++;
        ReportRejectedNativeAccess("write", baseAddress, offset, operation);
        return false;
    }

    private void ReportRejectedNativeAccess(
        string kind,
        nint baseAddress,
        int offset,
        string operation)
    {
        if (!_debugLogging)
            return;

        long now = Environment.TickCount64;
        long previous = Volatile.Read(ref _lastGuardedAccessWarningAt);
        if (now - previous < 1000)
            return;

        if (Interlocked.CompareExchange(
                ref _lastGuardedAccessWarningAt,
                now,
                previous) != previous)
        {
            return;
        }

        _logger.WriteLine(
            $"{_prefix} Rejected dynamic native {kind}: {operation}; " +
            $"base=0x{baseAddress:X}, offset=0x{offset:X}; " +
            $"readRejects={GuardedReadRejectCount}, " +
            $"writeRejects={GuardedWriteRejectCount}.");
    }

    private void InvalidateActiveActorSnapshot()
    {
        ActiveActorPtr = 0;
        ActiveActorId = 0;
        ActiveActorStatus = 0xFF;
        SkillActorPtr = 0;
        SkillActorId = 0;
        SkillActorStatus = 0xFF;
    }

    private void InvalidateActiveBattleSnapshot(string reason)
    {
        if (_debugLogging && ActiveBattleContextPtr != 0)
            _logger.WriteLine($"{_prefix} Invalidating battle snapshot: {reason}.");

        ActiveBattleContextPtr = 0;
        SkillBattleContextPtr = 0;
        InvalidateActiveActorSnapshot();
        DropStaleContextBoundWork();
    }

    private void InvalidateBattleUiSnapshot(string reason)
    {
        if (_debugLogging && BattleCommandMenuPtr != 0)
            _logger.WriteLine($"{_prefix} Invalidating battle UI snapshot: {reason}.");

        MenuObjectPtr = 0;
        BattleUiRootPtr = 0;
        BattleCommandMenuPtr = 0;
        SkillMenuPtr = 0;
        ItemMenuPtr = 0;
        TacticsMenuPtr = 0;
        PersonaMenuPtr = 0;
        SkillStateObjectPtr = 0;
    }

    public void OnHooksSuspended()
    {
        InvalidateBattleUiSnapshot("hooks suspended");
        ActiveBattleContextPtr = 0;
        SkillBattleContextPtr = 0;
        InvalidateActiveActorSnapshot();
        ActionObjectPtr = 0;
        PreviousActionId = 0;
        LastActionId = 0;
        ResetIdleContextState();

        PersonaRequestPending = false;
        PersonaRequestDirection = 0;
        QueuePersonaAfterSkillExit = false;
        QueueSkillAfterPersonaExit = false;
        QueuedPersonaEntryState = 0;
        ForcedPersonaState = 0;
        ForcedSkillState = 0;
        ControllerState = 0;
        ForceConfirm = false;
        ForceAttackCancel = false;
        AutoAttackInitialized = false;

        _pendingMainCommandContext = 0;
        _returnToAttackAfterItemContext = 0;
        _returnToAttackAfterTacticsContext = 0;
        _personaRequestContext = 0;
        _personaTransitionContext = 0;
        _autoAttackContext = 0;
        ResetPersona5PolicyState();
    }

    private void ResetPersona5PolicyState()
    {
        _persona5ChangedThisTurn = false;
        _persona5CurrentOneMoreUnlocked = false;
        _persona5TemporaryPermissionGrant = false;
        _persona5EquipConfirmationRecorded = false;
        _persona5CommandPhaseSerial = 0;
    }

    private void MarkPersona5EquipConfirmed()
    {
        if (CurrentPersonaSwitchRules != PersonaSwitchRules.Persona5 ||
            _persona5EquipConfirmationRecorded)
        {
            return;
        }

        _persona5EquipConfirmationRecorded = true;
        byte oneMore = PersonaRequestLastOneMore;

        if (!_persona5ChangedThisTurn && oneMore != 0)
            _persona5CurrentOneMoreUnlocked = true;

        _persona5ChangedThisTurn = true;

        if (oneMore == 0)
            _persona5CurrentOneMoreUnlocked = false;

        if (_debugLogging)
        {
            _logger.WriteLine(
                $"{_prefix} Persona 5 confirmed Persona change: " +
                $"oneMore={oneMore}, commandPhase={_persona5CommandPhaseSerial}, " +
                $"currentOneMoreUnlocked={_persona5CurrentOneMoreUnlocked}; " +
                "all later 1 Mores in this actor turn will lock.");
        }
    }

    private void ObservePersona5BattleHeartbeat(string source)
    {
        if (CurrentPersonaSwitchRules != PersonaSwitchRules.Persona5 ||
            !_persona5ChangedThisTurn ||
            _persona5TemporaryPermissionGrant)
        {
            return;
        }

        nint context = ActiveBattleContextPtr;
        if (context == 0)
            return;

        TryResetPersona5TurnFromNativePermission(context, source);
    }

    private bool TryResetPersona5TurnFromNativePermission(nint context, string source)
    {
        if (CurrentPersonaSwitchRules != PersonaSwitchRules.Persona5 ||
            !_persona5ChangedThisTurn ||
            _persona5TemporaryPermissionGrant ||
            context == 0 ||
            !HasNativePersonaPermission(context))
        {
            return false;
        }

        _persona5ChangedThisTurn = false;
        _persona5CurrentOneMoreUnlocked = false;
        _persona5EquipConfirmationRecorded = false;
        _persona5CommandPhaseSerial = 0;

        if (_debugLogging)
        {
            _logger.WriteLine(
                $"{_prefix} Persona 5 actor-turn reset from native Persona " +
                $"permission restore ({source}).");
        }

        return true;
    }

    private void OnPersona5CommandPhaseStart(ushort previousAction)
    {
        if (CurrentPersonaSwitchRules != PersonaSwitchRules.Persona5)
            return;

        unchecked { _persona5CommandPhaseSerial++; }

        nint context = ActiveBattleContextPtr;
        if (TryResetPersona5TurnFromNativePermission(context, "action 5 command phase"))
            return;

        if (!_persona5ChangedThisTurn)
            return;

        bool wasUnlocked = _persona5CurrentOneMoreUnlocked;
        _persona5CurrentOneMoreUnlocked = false;

        if (_debugLogging)
        {
            _logger.WriteLine(
                $"{_prefix} Persona 5 later command phase: " +
                $"previousAction={previousAction}, phase={_persona5CommandPhaseSerial}, " +
                $"clearedGrandfather={wasUnlocked}; later 1 Mores locked.");
        }
    }

    private bool CanSwitchPersona(nint context, byte oneMore)
    {
        PersonaSwitchRules rules = CurrentPersonaSwitchRules;

        bool nativePermission = false;
        bool allowed;

        if (rules == PersonaSwitchRules.Persona5)
        {
            TryResetPersona5TurnFromNativePermission(context, "Persona request");

            if (oneMore == 0)
            {
                allowed = true;
            }
            else if (!_persona5ChangedThisTurn)
            {
                _persona5CurrentOneMoreUnlocked = true;
                allowed = true;
            }
            else
            {
                allowed = _persona5CurrentOneMoreUnlocked;
            }
        }
        else
        {
            nativePermission = HasNativePersonaPermission(context);
            allowed = rules switch
            {
                PersonaSwitchRules.Persona4 => nativePermission,
                PersonaSwitchRules.Infinite => true,
                _ => false,
            };
        }

        PersonaPolicyLastOneMore = oneMore;
        PersonaPolicyLastDecision = allowed
            ? (byte)1
            : rules == PersonaSwitchRules.Persona5 && oneMore != 0
                ? (byte)2
                : (byte)3;

        if (_debugLogging && rules == PersonaSwitchRules.Persona5)
        {
            _logger.WriteLine(
                $"{_prefix} Persona 5 policy: oneMore={oneMore}, " +
                $"changedThisTurn={_persona5ChangedThisTurn}, " +
                $"currentOneMoreUnlocked={_persona5CurrentOneMoreUnlocked}, " +
                $"commandPhase={_persona5CommandPhaseSerial}, allowed={allowed}.");
        }

        return allowed;
    }

    private bool HasNativePersonaPermission(nint context)
    {
        if (context == 0)
            return false;

        if (!TryReadDynamic(
                context,
                0x1C,
                out uint permissions,
                "native Persona permission"))
        {
            if (context == ActiveBattleContextPtr)
                InvalidateActiveBattleSnapshot("Persona permission read rejected");
            return false;
        }

        return (permissions & L1Mask) != 0;
    }

    private void SetPersonaPermission(nint context, bool enabled)
    {
        if (context == 0)
            return;

        if (!TryReadDynamic(
                context,
                0x1C,
                out uint permissions,
                "Persona permission update read"))
        {
            if (context == ActiveBattleContextPtr)
                InvalidateActiveBattleSnapshot("Persona permission update read rejected");
            return;
        }

        permissions = enabled
            ? permissions | L1Mask
            : permissions & ~L1Mask;

        if (!TryWriteDynamic(
                context,
                0x1C,
                permissions,
                "Persona permission update") &&
            context == ActiveBattleContextPtr)
        {
            InvalidateActiveBattleSnapshot("Persona permission write rejected");
        }
    }

    private void CaptureMainMenu(nint menuObject)
    {
        if (menuObject == 0)
            return;

        if (menuObject == BattleCommandMenuPtr)
        {
            MenuObjectPtr = menuObject;
            return;
        }

        if (!TryReadDynamic(menuObject, 0x04, out ushort _, "main command selection probe"))
        {
            InvalidateBattleUiSnapshot("main-menu capture rejected");
            return;
        }

        if (!GuardedNativeMemory.TryAdd(menuObject, -0x78, out nint uiRoot) ||
            !GuardedNativeMemory.TryAdd(menuObject, 0x1C0, out nint skillMenu) ||
            !GuardedNativeMemory.TryAdd(menuObject, 0x380, out nint itemMenu) ||
            !GuardedNativeMemory.TryAdd(menuObject, 0x540, out nint tacticsMenu) ||
            !GuardedNativeMemory.TryAdd(menuObject, 0x8C0, out nint personaMenu))
        {
            InvalidateBattleUiSnapshot("main-menu derived pointer rejected");
            return;
        }

        BattleCommandMenuPtr = menuObject;
        MenuObjectPtr = menuObject;
        BattleUiRootPtr = uiRoot;
        SkillMenuPtr = skillMenu;
        ItemMenuPtr = itemMenu;
        TacticsMenuPtr = tacticsMenu;
        PersonaMenuPtr = personaMenu;
    }

    private bool IsMainMenu(nint menuObject)
        => menuObject != 0 &&
           BattleCommandMenuPtr != 0 &&
           menuObject == BattleCommandMenuPtr;

    private bool IsCurrentPersonaMenu(nint menu)
    {
        if (menu == 0 || BattleCommandMenuPtr == 0)
            return false;

        return GuardedNativeMemory.TryAdd(
                   BattleCommandMenuPtr,
                   0x8C0,
                   out nint expected) &&
               menu == expected;
    }

    private bool TryWriteMainMenuCommand(
        nint menuObject,
        ushort command,
        string operation)
    {
        if (!IsMainMenu(menuObject) ||
            !TryWriteDynamic(menuObject, 0x04, command, operation))
        {
            InvalidateBattleUiSnapshot($"{operation} rejected");
            return false;
        }

        return true;
    }

    private bool TryReadMainMenuCommand(nint menuObject, out ushort command)
    {
        command = 0;
        if (!IsMainMenu(menuObject) ||
            !TryReadDynamic(menuObject, 0x04, out command, "native main command"))
        {
            InvalidateBattleUiSnapshot("native main-command read rejected");
            return false;
        }

        return true;
    }

    private void ResetPersonaSelection()
    {
        nint menu = PersonaMenuPtr;
        if (!IsCurrentPersonaMenu(menu))
            return;

        if (!TryReadDynamic(menu, 0x02, out byte _, "Persona reset state probe") ||
            !TryReadDynamic(menu, 0x04, out ushort _, "Persona reset index probe") ||
            !TryReadDynamic(menu, 0x86, out ushort _, "Persona reset mirror probe"))
        {
            InvalidateBattleUiSnapshot("Persona reset preflight rejected");
            return;
        }

        if (!TryWriteDynamic(menu, 0x02, (byte)0, "Persona reset state") ||
            !TryWriteDynamic(menu, 0x04, (ushort)0, "Persona reset index") ||
            !TryWriteDynamic(menu, 0x86, (ushort)0, "Persona reset mirror"))
        {
            InvalidateBattleUiSnapshot("Persona reset write rejected");
        }
    }

    private void ResetIdleContextState()
    {
        AutoAttackInitialized = false;
        AutoAttackPending = false;
        AutoAttackDelay = 0;
        AutoAttackSource = 0;
        PendingMainCommand = NoPendingCommand;
        ReturnToAttackAfterItem = false;
        ReturnToAttackAfterTactics = false;
        PersonaRequestPending = false;
        PersonaRequestDirection = 0;
        QueuePersonaAfterSkillExit = false;
        QueueSkillAfterPersonaExit = false;
        QueuedPersonaEntryState = 0;
        ForcedPersonaState = 0;
        ForcedSkillState = 0;
        ControllerState = 0;
        MergedInputCurrent = 0;
        MergedInputLast = 0;
        MergedInputPressed = 0;
        _attackForegroundConfirmed = false;
        AttackTargetActive = false;
        AttackShortcutBlockedMask = 0;
        AttackShortcutReady = false;
        NextRequestedFromDown = false;
        PersonaEntryShoulderBlock = false;
        SkillInputActive = false;
        SkillSubmenuDepth = 0;
        SkillStateObjectPtr = 0;
        SkillBattleContextPtr = 0;
        SkillActorPtr = 0;
        SkillActorId = 0;
        SkillActorStatus = 0xFF;
        AnalysisInputState = 0;
        ItemInputActive = false;
        ItemSubmenuDepth = 0;
        ActionObjectPtr = 0;

        _pendingMainCommandContext = 0;
        _returnToAttackAfterItemContext = 0;
        _returnToAttackAfterTacticsContext = 0;
        _personaRequestContext = 0;
        _personaTransitionContext = 0;
        _autoAttackContext = 0;
    }

    private static void ClearInputBit(nint address, uint mask)
    {
        uint input = ReadUInt32(address);
        WriteUInt32(address, input & ~mask);
    }

    private void ClearProcessedInputBit(uint bit)
    {
        ClearInputBit(_addresses.ProcessedInput, bit);
    }

    private static uint ReadUInt32(nint address)
        => *(uint*)address;

    private static void WriteUInt32(nint address, uint value)
        => *(uint*)address = value;
}

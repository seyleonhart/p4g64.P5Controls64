using System.ComponentModel;
using System.Runtime.InteropServices;

namespace p4g64.P5Controls64.Memory;

public sealed class AaStyleGlyphPatch : IDisposable
{
    private const int CaveSize = 0x1000;
    private const int CodeStartOffset = 0x20;

    private const int SpecialGlyphEnabledOffset = 0;
    private const int SpecialPromptHeartbeatOffset = 1;
    private const int RushStartContextOffset = 2;
    private const int RushStopContextOffset = 3;
    private const int SpecialConfirmContextOffset = 4;

    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint PageExecuteReadWrite = 0x40;
    private const long AllocationGranularity = 0x10000;
    private const long MaximumRelativeDistance = 0x70000000;

    private readonly nint _cave;
    private readonly MemoryPatch _controllerSelectorPatch;
    private readonly MemoryPatch _keyboardCallPatch;
    private readonly MemoryPatch[] _rushStartCallPatches;
    private readonly MemoryPatch _rushStopCallPatch;
    private readonly MemoryPatch _specialConfirmCallPatch;

    private bool _enabled;
    private bool _disposed;

    public nint CaveAddress => _cave;
    public nint StateAddress => _cave;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAlloc(
        nint lpAddress,
        nuint dwSize,
        uint flAllocationType,
        uint flProtect);

    public AaStyleGlyphPatch(
        nint rushStartMainCall,
        nint rushStartAttackCall,
        nint rushStartItemCall,
        nint rushStartSkillCall,
        nint rushStartTacticsCall,
        nint rushStopCall,
        nint specialConfirmCall,
        nint keyboardGlyphCall,
        nint controllerGlyphSelector)
    {
        string[] rushStartNames =
        [
            "Rush Start main-menu render call",
            "Rush Start Attack render call",
            "Rush Start Item/Item Target render call",
            "Rush Start Skill/Skill Target render call",
            "Rush Start Tactics/Tactics Select render call"
        ];

        nint[] rushStartAddresses =
        [
            rushStartMainCall,
            rushStartAttackCall,
            rushStartItemCall,
            rushStartSkillCall,
            rushStartTacticsCall
        ];

        byte[][] rushStartExpected =
        [
            [0xE8, 0xE7, 0x0A, 0x17, 0x00],
            [0xE8, 0xC7, 0x06, 0x17, 0x00],
            [0xE8, 0x17, 0xDE, 0x16, 0x00],
            [0xE8, 0x67, 0xE7, 0x16, 0x00],
            [0xE8, 0x9C, 0xD7, 0x16, 0x00]
        ];

        byte[][] rushStartOriginals = new byte[rushStartAddresses.Length][];
        nint[] rushStartTargets = new nint[rushStartAddresses.Length];

        for (int index = 0; index < rushStartAddresses.Length; index++)
        {
            rushStartOriginals[index] = RequireBytes(
                rushStartNames[index],
                rushStartAddresses[index],
                rushStartExpected[index]);
            rushStartTargets[index] = DecodeRelativeTarget(
                rushStartAddresses[index],
                rushStartOriginals[index]);
        }

        byte[] rushStopOriginal = RequireBytes(
            "Rush Stop glyph render call",
            rushStopCall,
            [0xE8, 0x2D, 0x4F, 0x16, 0x00]);

        byte[] specialConfirmOriginal = RequireBytes(
            "AOA/Follow-Up glyph render call",
            specialConfirmCall,
            [0xE8, 0xD3, 0xD5, 0x15, 0x00]);

        byte[] keyboardOriginal = RequireBytes(
            "Keyboard glyph call",
            keyboardGlyphCall,
            [0xE8, 0x7C, 0x07, 0x00, 0x00]);

        byte[] controllerOriginal = RequireBytes(
            "Controller glyph selector",
            controllerGlyphSelector,
            [0xF3, 0x0F, 0x10, 0x05, 0xEB, 0xA7, 0x70, 0x00]);

        nint rushStopTarget = DecodeRelativeTarget(rushStopCall, rushStopOriginal);
        nint specialConfirmTarget = DecodeRelativeTarget(specialConfirmCall, specialConfirmOriginal);
        nint keyboardTarget = DecodeRelativeTarget(keyboardGlyphCall, keyboardOriginal);
        nint controllerDataTarget = DecodeRipRelativeTarget(
            controllerGlyphSelector,
            controllerOriginal,
            displacementOffset: 4,
            instructionLength: 8);

        _cave = AllocateNear(controllerGlyphSelector, CaveSize);
        MemoryWriter.Write(_cave, new byte[CaveSize]);

        int cursor = CodeStartOffset;
        nint[] rushStartHooks = new nint[rushStartAddresses.Length];

        for (int index = 0; index < rushStartAddresses.Length; index++)
        {
            cursor = Align(cursor, 0x10);
            rushStartHooks[index] = WriteFunction(
                ref cursor,
                BuildRushStartTailThunk(
                    _cave + cursor,
                    StateAddress + RushStartContextOffset,
                    rushStartTargets[index]));
        }

        cursor = Align(cursor, 0x10);
        nint rushStopHook = WriteFunction(
            ref cursor,
            BuildRushWrapper(
                _cave + cursor,
                StateAddress + RushStopContextOffset,
                contextValue: 1,
                rushStopTarget,
                rushStopCall + 5));

        cursor = Align(cursor, 0x10);
        nint specialConfirmHook = WriteFunction(
            ref cursor,
            BuildSpecialConfirmWrapper(
                _cave + cursor,
                StateAddress + SpecialConfirmContextOffset,
                StateAddress + SpecialPromptHeartbeatOffset,
                specialConfirmTarget,
                specialConfirmCall + 5));

        cursor = Align(cursor, 0x10);
        nint controllerSelectorHook = WriteFunction(
            ref cursor,
            BuildControllerSelector(
                _cave + cursor,
                StateAddress,
                controllerDataTarget,
                controllerGlyphSelector + 8));

        cursor = Align(cursor, 0x10);
        nint keyboardCallHook = WriteFunction(
            ref cursor,
            BuildKeyboardCall(
                _cave + cursor,
                StateAddress,
                keyboardTarget,
                keyboardGlyphCall + 5));

        for (int index = 0; index < rushStartAddresses.Length; index++)
            ValidateRelativeReach(rushStartAddresses[index], rushStartHooks[index]);
        ValidateRelativeReach(rushStopCall, rushStopHook);
        ValidateRelativeReach(specialConfirmCall, specialConfirmHook);
        ValidateRelativeReach(controllerGlyphSelector, controllerSelectorHook);
        ValidateRelativeReach(keyboardGlyphCall, keyboardCallHook);

        _rushStartCallPatches = new MemoryPatch[rushStartAddresses.Length];
        for (int index = 0; index < rushStartAddresses.Length; index++)
        {
            _rushStartCallPatches[index] = new MemoryPatch(
                $"AA-style {rushStartNames[index]}",
                rushStartAddresses[index],
                rushStartOriginals[index],
                BuildCallPatch(rushStartAddresses[index], rushStartHooks[index]));
        }

        _controllerSelectorPatch = new MemoryPatch(
            "AA-style controller glyph selector",
            controllerGlyphSelector,
            controllerOriginal,
            BuildJumpPatch(controllerGlyphSelector, controllerSelectorHook, 8));

        _keyboardCallPatch = new MemoryPatch(
            "AA-style keyboard glyph call",
            keyboardGlyphCall,
            keyboardOriginal,
            BuildJumpPatch(keyboardGlyphCall, keyboardCallHook, 5));

        _rushStopCallPatch = new MemoryPatch(
            "AA-style Rush Stop glyph call",
            rushStopCall,
            rushStopOriginal,
            BuildJumpPatch(rushStopCall, rushStopHook, 5));

        _specialConfirmCallPatch = new MemoryPatch(
            "AA-style AOA/Follow-Up glyph call",
            specialConfirmCall,
            specialConfirmOriginal,
            BuildJumpPatch(specialConfirmCall, specialConfirmHook, 5));
    }

    public void Enable()
    {
        ThrowIfDisposed();
        if (_enabled)
            return;

        _enabled = true;
        try
        {
            _controllerSelectorPatch.Enable();
            _keyboardCallPatch.Enable();
            foreach (MemoryPatch patch in _rushStartCallPatches)
                patch.Enable();
            _rushStopCallPatch.Enable();
            _specialConfirmCallPatch.Enable();
        }
        catch
        {
            Disable();
            throw;
        }
    }

    public void Disable()
    {
        if (!_enabled)
            return;

        _specialConfirmCallPatch.Disable();
        _rushStopCallPatch.Disable();
        for (int index = _rushStartCallPatches.Length - 1; index >= 0; index--)
            _rushStartCallPatches[index].Disable();
        _keyboardCallPatch.Disable();
        _controllerSelectorPatch.Disable();
        ClearTransientState();
        _enabled = false;
    }

    public void SetSpecialGlyphEnabled(bool enabled)
        => Marshal.WriteByte(
            StateAddress,
            SpecialGlyphEnabledOffset,
            enabled ? (byte)1 : (byte)0);

    public bool ConsumeSpecialPromptHeartbeat()
    {
        byte seen = Marshal.ReadByte(StateAddress, SpecialPromptHeartbeatOffset);
        if (seen == 0)
            return false;

        Marshal.WriteByte(StateAddress, SpecialPromptHeartbeatOffset, 0);
        return true;
    }

    public string ReadStateBytes()
        => $"{Marshal.ReadByte(StateAddress, 0):X2} " +
           $"{Marshal.ReadByte(StateAddress, 1):X2} " +
           $"{Marshal.ReadByte(StateAddress, 2):X2} " +
           $"{Marshal.ReadByte(StateAddress, 3):X2} " +
           $"{Marshal.ReadByte(StateAddress, 4):X2}";

    private nint WriteFunction(ref int cursor, byte[] code)
    {
        if (cursor + code.Length > CaveSize)
            throw new InvalidOperationException("AA-style glyph code cave is too small.");

        nint address = _cave + cursor;
        MemoryWriter.Write(address, code);
        cursor += code.Length;
        return address;
    }

    private static byte[] BuildRushStartTailThunk(
        nint functionAddress,
        nint contextAddress,
        nint originalCallTarget)
    {
        var code = new X64CodeBuilder(functionAddress);
        code.MovRipByte(contextAddress, 1);
        code.Jump(originalCallTarget);
        return code.Build();
    }

    private static byte[] BuildRushWrapper(
        nint functionAddress,
        nint contextAddress,
        byte contextValue,
        nint originalCallTarget,
        nint returnAddress)
    {
        var code = new X64CodeBuilder(functionAddress);
        code.MovRipByte(contextAddress, contextValue);
        code.Call(originalCallTarget);
        code.MovRipByte(contextAddress, 0);
        code.Jump(returnAddress);
        return code.Build();
    }

    private static byte[] BuildSpecialConfirmWrapper(
        nint functionAddress,
        nint contextAddress,
        nint heartbeatAddress,
        nint originalCallTarget,
        nint returnAddress)
    {
        var code = new X64CodeBuilder(functionAddress);
        code.MovRipByte(contextAddress, 1);
        code.MovRipByte(heartbeatAddress, 1);
        code.Call(originalCallTarget);
        code.MovRipByte(contextAddress, 0);
        code.Jump(returnAddress);
        return code.Build();
    }

    private static byte[] BuildControllerSelector(
        nint functionAddress,
        nint stateAddress,
        nint controllerDataTarget,
        nint returnAddress)
    {
        var code = new X64CodeBuilder(functionAddress);
        code.Emit(0x9C); // pushfq
        code.Emit(0x50); // push rax
        code.MovRax(stateAddress);

        code.CmpByteAtRax(RushStartContextOffset, 1);
        code.Je("rush_start");

        code.CmpByteAtRax(RushStopContextOffset, 1);
        code.Je("rush_stop");

        code.CmpByteAtRax(SpecialConfirmContextOffset, 1);
        code.Jne("done");
        code.CmpByteAtRax(SpecialGlyphEnabledOffset, 1);
        code.Jne("done");
        code.CmpEdi(0x0D);
        code.Jne("done");
        code.CmpEdx(0x00);
        code.Jne("done");
        code.MovEdx(0x03);
        code.Jump("done");

        code.Label("rush_start");
        code.MovByteAtRax(RushStartContextOffset, 0);
        code.CmpEdi(0x0C);
        code.Jne("done");
        code.CmpEdx(0x03);
        code.Jne("done");
        code.MovEdx(0x07);
        code.Jump("done");

        code.Label("rush_stop");
        code.CmpEdi(0x0C);
        code.Jne("done");
        code.CmpEdx(0x03);
        code.Jne("done");
        code.MovEdx(0x07);

        code.Label("done");
        code.Emit(0x58); // pop rax
        code.Emit(0x9D); // popfq
        code.MovssXmm0Rip(controllerDataTarget);
        code.Jump(returnAddress);
        return code.Build();
    }

    private static byte[] BuildKeyboardCall(
        nint functionAddress,
        nint stateAddress,
        nint originalCallTarget,
        nint returnAddress)
    {
        var code = new X64CodeBuilder(functionAddress);
        code.Emit(0x9C); // pushfq
        code.Emit(0x50); // push rax
        code.MovRax(stateAddress);

        code.CmpByteAtRax(SpecialConfirmContextOffset, 1);
        code.Jne("done");
        code.CmpByteAtRax(SpecialGlyphEnabledOffset, 1);
        code.Jne("done");
        code.CmpEdi(0x0D);
        code.Jne("done");
        code.CmpEcx(0x04);
        code.Jne("done");
        code.CmpR8d(0x39);
        code.Jne("done");
        code.MovR8d(0x0F);

        code.Label("done");
        code.Emit(0x58); // pop rax
        code.Emit(0x9D); // popfq
        code.Call(originalCallTarget);
        code.Jump(returnAddress);
        return code.Build();
    }

    private static byte[] RequireBytes(string name, nint address, byte[] expected)
    {
        byte[] actual = MemoryWriter.Read(address, expected.Length);
        if (!actual.SequenceEqual(expected))
        {
            throw new InvalidOperationException(
                $"Cannot install {name} at 0x{address:X}: expected " +
                $"{Convert.ToHexString(expected)}, got {Convert.ToHexString(actual)}.");
        }

        return actual;
    }

    private static nint DecodeRelativeTarget(nint instructionAddress, byte[] instruction)
    {
        if (instruction.Length != 5 || instruction[0] != 0xE8)
            throw new ArgumentException("Expected a five-byte relative CALL.", nameof(instruction));

        int displacement = BitConverter.ToInt32(instruction, 1);
        return instructionAddress + 5 + displacement;
    }

    private static nint DecodeRipRelativeTarget(
        nint instructionAddress,
        byte[] instruction,
        int displacementOffset,
        int instructionLength)
    {
        int displacement = BitConverter.ToInt32(instruction, displacementOffset);
        return instructionAddress + instructionLength + displacement;
    }

    private static byte[] BuildCallPatch(nint sourceAddress, nint targetAddress)
    {
        var bytes = new byte[5];
        bytes[0] = 0xE8;
        WriteInt32(bytes, 1, CalculateRel32(sourceAddress + 5, targetAddress));
        return bytes;
    }

    private static byte[] BuildJumpPatch(nint sourceAddress, nint targetAddress, int length)
    {
        if (length < 5)
            throw new ArgumentOutOfRangeException(nameof(length));

        var bytes = Enumerable.Repeat((byte)0x90, length).ToArray();
        bytes[0] = 0xE9;
        WriteInt32(bytes, 1, CalculateRel32(sourceAddress + 5, targetAddress));
        return bytes;
    }

    private static nint AllocateNear(nint target, int size)
    {
        long targetValue = target.ToInt64();
        long alignedTarget = targetValue & ~(AllocationGranularity - 1);

        for (long distance = AllocationGranularity;
             distance <= MaximumRelativeDistance;
             distance += AllocationGranularity)
        {
            long lower = alignedTarget - distance;
            if (lower > 0)
            {
                nint allocation = TryAllocate((nint)lower, size);
                if (allocation != 0 && IsRel32Reachable(target, allocation))
                    return allocation;
            }

            long upper = alignedTarget + distance;
            if (upper > 0)
            {
                nint allocation = TryAllocate((nint)upper, size);
                if (allocation != 0 && IsRel32Reachable(target, allocation))
                    return allocation;
            }
        }

        throw new Win32Exception(
            Marshal.GetLastWin32Error(),
            $"Could not allocate an executable AA-style code cave near 0x{target:X}.");
    }

    private static nint TryAllocate(nint address, int size)
        => VirtualAlloc(
            address,
            (nuint)size,
            MemReserve | MemCommit,
            PageExecuteReadWrite);

    private static bool IsRel32Reachable(nint source, nint target)
    {
        long delta = target.ToInt64() - source.ToInt64();
        return delta >= int.MinValue && delta <= int.MaxValue;
    }

    private static void ValidateRelativeReach(nint source, nint target)
        => _ = CalculateRel32(source + 5, target);

    private static int CalculateRel32(nint instructionEnd, nint target)
    {
        long delta = target.ToInt64() - instructionEnd.ToInt64();
        if (delta < int.MinValue || delta > int.MaxValue)
        {
            throw new InvalidOperationException(
                $"Relative branch from 0x{instructionEnd:X} to 0x{target:X} is out of range.");
        }

        return checked((int)delta);
    }

    private static int Align(int value, int alignment)
        => (value + alignment - 1) & ~(alignment - 1);

    private static void WriteInt32(byte[] destination, int offset, int value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        Buffer.BlockCopy(bytes, 0, destination, offset, 4);
    }

    private void ClearTransientState()
    {
        Marshal.WriteByte(StateAddress, SpecialPromptHeartbeatOffset, 0);
        Marshal.WriteByte(StateAddress, RushStartContextOffset, 0);
        Marshal.WriteByte(StateAddress, RushStopContextOffset, 0);
        Marshal.WriteByte(StateAddress, SpecialConfirmContextOffset, 0);
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed)
            return;

        Disable();
        SetSpecialGlyphEnabled(false);
        ClearTransientState();

        _disposed = true;
    }

    private sealed class X64CodeBuilder
    {
        private readonly nint _baseAddress;
        private readonly List<byte> _bytes = [];
        private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
        private readonly List<LabelFixup> _fixups = [];

        public X64CodeBuilder(nint baseAddress)
        {
            _baseAddress = baseAddress;
        }

        public void Emit(params byte[] bytes) => _bytes.AddRange(bytes);

        public void Label(string name)
        {
            if (!_labels.TryAdd(name, _bytes.Count))
                throw new InvalidOperationException($"Duplicate native-code label '{name}'.");
        }

        public void MovRax(nint value)
        {
            Emit(0x48, 0xB8);
            _bytes.AddRange(BitConverter.GetBytes(value.ToInt64()));
        }

        public void MovRipByte(nint address, byte value)
        {
            Emit(0xC6, 0x05);
            EmitRel32(address, instructionLengthAfterOpcode: 5);
            Emit(value);
        }

        public void CmpByteAtRax(int offset, byte value)
        {
            if (offset == 0)
            {
                Emit(0x80, 0x38, value);
                return;
            }

            if (offset is < sbyte.MinValue or > sbyte.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(offset));

            Emit(0x80, 0x78, unchecked((byte)(sbyte)offset), value);
        }

        public void MovByteAtRax(int offset, byte value)
        {
            if (offset == 0)
            {
                Emit(0xC6, 0x00, value);
                return;
            }

            if (offset is < sbyte.MinValue or > sbyte.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(offset));

            Emit(0xC6, 0x40, unchecked((byte)(sbyte)offset), value);
        }

        public void CmpEdi(byte value) => Emit(0x83, 0xFF, value);
        public void CmpEdx(byte value) => Emit(0x83, 0xFA, value);
        public void CmpEcx(byte value) => Emit(0x83, 0xF9, value);
        public void CmpR8d(byte value) => Emit(0x41, 0x83, 0xF8, value);

        public void MovEdx(int value)
        {
            Emit(0xBA);
            _bytes.AddRange(BitConverter.GetBytes(value));
        }

        public void MovR8d(int value)
        {
            Emit(0x41, 0xB8);
            _bytes.AddRange(BitConverter.GetBytes(value));
        }

        public void MovssXmm0Rip(nint address)
        {
            Emit(0xF3, 0x0F, 0x10, 0x05);
            EmitRel32(address, instructionLengthAfterOpcode: 4);
        }

        public void Call(nint target)
        {
            Emit(0xE8);
            EmitRel32(target, instructionLengthAfterOpcode: 4);
        }

        public void Jump(nint target)
        {
            Emit(0xE9);
            EmitRel32(target, instructionLengthAfterOpcode: 4);
        }

        public void Jump(string label) => AddLabelFixup(0xE9, null, label);
        public void Je(string label) => AddLabelFixup(0x0F, 0x84, label);
        public void Jne(string label) => AddLabelFixup(0x0F, 0x85, label);

        public byte[] Build()
        {
            byte[] result = _bytes.ToArray();

            foreach (LabelFixup fixup in _fixups)
            {
                if (!_labels.TryGetValue(fixup.Label, out int targetOffset))
                    throw new InvalidOperationException($"Undefined native-code label '{fixup.Label}'.");

                int displacement = targetOffset - fixup.InstructionEndOffset;
                WriteInt32(result, fixup.DisplacementOffset, displacement);
            }

            return result;
        }

        private void AddLabelFixup(byte firstOpcode, byte? secondOpcode, string label)
        {
            Emit(firstOpcode);
            if (secondOpcode.HasValue)
                Emit(secondOpcode.Value);

            int displacementOffset = _bytes.Count;
            Emit(0, 0, 0, 0);
            _fixups.Add(new LabelFixup(
                displacementOffset,
                _bytes.Count,
                label));
        }

        private void EmitRel32(nint target, int instructionLengthAfterOpcode)
        {
            nint instructionEnd = _baseAddress + _bytes.Count + instructionLengthAfterOpcode;
            int displacement = CalculateRel32(instructionEnd, target);
            _bytes.AddRange(BitConverter.GetBytes(displacement));
        }

        private readonly record struct LabelFixup(
            int DisplacementOffset,
            int InstructionEndOffset,
            string Label);
    }
}

using Reloaded.Mod.Interfaces;
using p4g64.P5Controls64.Configuration;
using p4g64.P5Controls64.Game;
using p4g64.P5Controls64.Memory;

namespace p4g64.P5Controls64.Hooks;

public sealed class PromptAndRushFeature : IDisposable
{
    private readonly object _sync = new();
    private readonly ILogger _logger;
    private readonly string _prefix;
    private readonly MemoryPatch _specialConfirmPatch;
    private readonly AaStyleGlyphPatch _glyphPatch;

    private bool _active;
    private bool _disposed;
    private SpecialConfirmStyle _style;

    public PromptAndRushFeature(
        ILogger logger,
        string prefix,
        GameAddresses addresses)
    {
        _logger = logger;
        _prefix = prefix;

        _specialConfirmPatch = new MemoryPatch(
            "AOA/Follow-Up confirm: Cross to Triangle",
            addresses.SpecialConfirmReader,
            [0x0F, 0xBA, 0xE0, 0x0D],
            [0x0F, 0xBA, 0xE0, 0x0C]);

        _glyphPatch = new AaStyleGlyphPatch(
            addresses.RushStartMainGlyphCall,
            addresses.RushStartAttackGlyphCall,
            addresses.RushStartItemGlyphCall,
            addresses.RushStartSkillGlyphCall,
            addresses.RushStartTacticsGlyphCall,
            addresses.RushStopGlyphCall,
            addresses.SpecialConfirmGlyphCall,
            addresses.KeyboardGlyphCall,
            addresses.ControllerGlyphSelector);
    }

    public void Start(SpecialConfirmStyle style)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            _style = style;
            ApplyRuntimeSettings();
            _glyphPatch.Enable();
            _active = true;

            _logger.WriteLine(
                $"{_prefix} Glyph scope implementation: return-preserving Rush CALL thunks + guarded native state.");
            _logger.WriteLine(
                $"{_prefix} Glyph code cave/state: 0x{_glyphPatch.CaveAddress:X}; " +
                $"initial bytes {_glyphPatch.ReadStateBytes()}.");
            LogCurrentMode();
        }
    }

    public void ApplyConfiguration(SpecialConfirmStyle style)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            _style = style;

            if (_active)
                ApplyRuntimeSettings();

            LogCurrentMode();
        }
    }

    private void ApplyRuntimeSettings()
    {
        bool persona5 = _style == SpecialConfirmStyle.Persona5;

        _specialConfirmPatch.SetEnabled(persona5);
        _glyphPatch.SetSpecialGlyphEnabled(persona5);
    }

    public void Suspend()
    {
        lock (_sync)
        {
            if (!_active)
                return;

            _glyphPatch.SetSpecialGlyphEnabled(false);
            _glyphPatch.Disable();
            _specialConfirmPatch.Disable();
            _active = false;

            _logger.WriteLine(
                $"{_prefix} Prompt input patch and AA-ported glyph patch suspended.");
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_active)
                return;

            ApplyRuntimeSettings();
            _glyphPatch.Enable();
            _active = true;
            LogCurrentMode();
        }
    }

    private void LogCurrentMode()
    {
        bool persona5 = _style == SpecialConfirmStyle.Persona5;
        string confirm = persona5 ? "Triangle/Tab" : "Cross/Space";

        _logger.WriteLine(
            $"{_prefix} AOA/Follow-Up confirmation input and glyphs: {confirm}.");
        _logger.WriteLine(
            $"{_prefix} Rush mapping: keyboard Tab; controller Start/Options; ");
    }

    public bool ConsumeSpecialPromptGlyphHeartbeat()
    {
        lock (_sync)
            return !_disposed && _glyphPatch.ConsumeSpecialPromptHeartbeat();
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            Suspend();
            _specialConfirmPatch.Dispose();
            _glyphPatch.Dispose();
            _disposed = true;
        }
    }
}

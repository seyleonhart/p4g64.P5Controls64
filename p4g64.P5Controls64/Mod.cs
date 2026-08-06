using System.Diagnostics;
using Reloaded.Hooks.ReloadedII.Interfaces;
using Reloaded.Mod.Interfaces;
using p4g64.P5Controls64.Battle;
using p4g64.P5Controls64.Configuration;
using p4g64.P5Controls64.Game;
using p4g64.P5Controls64.Hooks;
using p4g64.P5Controls64.Input;
using p4g64.P5Controls64.Memory;
using p4g64.P5Controls64.Template;

namespace p4g64.P5Controls64;
/// <summary>
/// Persona 5-style battle controls for Persona 4 Golden x64.
/// This build ports the complete confirmed v22.5.28a functional prototype
/// and adds Milestone 6 Persona-switch policies: Persona 5, Persona 4, and
/// Infinite. It includes automatic Attack, device-aware main shortcuts,
/// contextual R1/Next, Skill/Item/Analysis unwind, Persona switching, Rush,
/// and shared AOA/Follow-Up confirmation and prompts.
/// </summary>
public class Mod : ModBase
{
    private readonly IModLoader _modLoader;
    private readonly IReloadedHooks? _hooks;
    private readonly ILogger _logger;
    private readonly IModConfig _modConfig;
    private readonly string _prefix;
    private Config _configuration;
    private PromptAndRushFeature? _promptAndRush;
    private BattleHooksFeature? _battleHooks;
    private PanelSprFeature? _panelSpr;
    private InputLibraryBridge? _inputLibrary;
    private bool _disposed;

    public Mod(ModContext context)
    {
        _modLoader = context.ModLoader;
        _hooks = context.Hooks;
        _logger = context.Logger;
        _configuration = context.Configuration;
        _modConfig = context.ModConfig;
        _prefix = $"[{_modConfig.ModId}]";
        try
        {
            if (_hooks is null)
                throw new InvalidOperationException("Reloaded.SharedLib.Hooks is unavailable.");

            using Process process = Process.GetCurrentProcess();
            ProcessModule module = process.MainModule
                ?? throw new InvalidOperationException("The main process module is unavailable.");
            _logger.WriteLine(
                $"{_prefix} P4G module: {module.ModuleName} at 0x{module.BaseAddress:X}, " +
                $"size 0x{module.ModuleMemorySize:X}.");

            var scanner = new ModuleScanner(module);
            GameAddresses addresses = GameAddresses.Resolve(scanner, _logger, _prefix);
            var runtime = new BattleRuntime(
                addresses,
                _logger,
                _prefix,
                _configuration.DebugLogging,
                _configuration.PersonaSwitchRules);
            runtime.SetSwitchFaceButtonLayout(
                _configuration.PanelControllerStyle == PanelControllerStyle.Switch);

            _battleHooks = new BattleHooksFeature(
                _hooks,
                _logger,
                _prefix,
                addresses,
                runtime);
            _panelSpr = new PanelSprFeature(
                _hooks,
                _logger,
                _prefix,
                module.BaseAddress,
                runtime);
            _promptAndRush = new PromptAndRushFeature(
                _logger,
                _prefix,
                addresses);

            runtime.SetSpecialPromptGlyphHeartbeatReader(
                _promptAndRush.ConsumeSpecialPromptGlyphHeartbeat);
            // Install native state hooks before subscribing to input so every
            // source event has an initialized battle-state destination.
            _battleHooks.Start();
            _promptAndRush.Start(
                _configuration.SpecialConfirmStyle);
            _panelSpr.Start(
                _configuration.PanelControllerStyle);

            _inputLibrary = new InputLibraryBridge(_modLoader, _logger, _prefix);
            _inputLibrary.InputReceived += OnInputReceived;
            _inputLibrary.Start();
            _logger.WriteLine($"{_prefix} Milestones 1-6 initialized from confirmed AA v22.5.28a.");
            _logger.WriteLine($"{_prefix} Persona policy: {_configuration.PersonaSwitchRules}.");
        }
        catch (Exception ex)
        {
            _logger.WriteLine($"{_prefix} Initialization failed; disabling all partial hooks: {ex}");
            DisposeGameplayFeatures();
        }
    }
    private void OnInputReceived(InputEvent input)
    {
        _battleHooks?.OnInputEvent(input);
        _panelSpr?.OnInputEvent(input);
    }
    public override void ConfigurationUpdated(Config configuration)
    {
        _configuration = configuration;
        _promptAndRush?.ApplyConfiguration(
            configuration.SpecialConfirmStyle);
        _panelSpr?.ApplyConfiguration(
            configuration.PanelControllerStyle);
        _battleHooks?.Runtime.SetSwitchFaceButtonLayout(
            configuration.PanelControllerStyle == PanelControllerStyle.Switch);
        _battleHooks?.Runtime.SetDebugLogging(configuration.DebugLogging);
        _battleHooks?.Runtime.SetPersonaSwitchRules(configuration.PersonaSwitchRules);
        _logger.WriteLine(
            $"{_prefix} Configuration updated: confirm={configuration.SpecialConfirmStyle}, " +
            $"glyphs=automatic, rushGlyph=always Options, " +
            $"persona={configuration.PersonaSwitchRules}.");
    }
    public override bool CanSuspend() => true;
    public override bool CanUnload() => true;

    public override void Suspend()
    {
        _panelSpr?.Suspend();
        _battleHooks?.Suspend();
        _promptAndRush?.Suspend();
    }

    public override void Resume()
    {
        _battleHooks?.Resume();
        _promptAndRush?.Resume();
        _panelSpr?.Resume();
    }

    public override void Unload() => DisposeResources();
    public override void Disposing() => DisposeResources();
    private void DisposeGameplayFeatures()
    {
        _panelSpr?.Dispose();
        _panelSpr = null;

        _promptAndRush?.Dispose();
        _promptAndRush = null;

        _battleHooks?.Dispose();
        _battleHooks = null;
    }

    private void DisposeResources()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_inputLibrary is not null)
        {
            _inputLibrary.InputReceived -= OnInputReceived;
            _inputLibrary.Dispose();
            _inputLibrary = null;
        }
        DisposeGameplayFeatures();
        _logger.WriteLine($"{_prefix} Unloaded; hooks disabled and reversible patches restored.");
    }
#pragma warning disable CS8618
    public Mod() { }
#pragma warning restore CS8618
}

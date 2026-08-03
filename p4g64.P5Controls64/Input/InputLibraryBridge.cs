using System.Reflection;
using Reloaded.Mod.Interfaces;

namespace p4g64.P5Controls64.Input;

public sealed class InputLibraryBridge : IDisposable
{
    private const string InputLibraryModId = "p4g64.InputLibrary64";
    private const string InterfaceAssemblyName = "p4g64.InputLibrary64.Interfaces";
    private const string InterfaceTypeName = "p4g64.InputLibrary64.Interfaces.IInputHook";

    private readonly IModLoader _modLoader;
    private readonly ILogger _logger;
    private readonly string _logPrefix;

    private object? _weakController;
    private object? _target;
    private EventInfo? _inputEvent;
    private Delegate? _handler;
    private bool _subscribed;
    private bool _disposed;

    public event Action<InputEvent>? InputReceived;

    public bool IsAttached => _subscribed && _target is not null;

    public InputLibraryBridge(
        IModLoader modLoader,
        ILogger logger,
        string logPrefix)
    {
        _modLoader = modLoader;
        _logger = logger;
        _logPrefix = logPrefix;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_subscribed)
            return;

        MethodInfo getControllerDefinition = FindGetControllerMethod();

        Assembly[] loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies();
        var candidates = loadedAssemblies
            .Where(x => string.Equals(
                x.GetName().Name,
                InterfaceAssemblyName,
                StringComparison.OrdinalIgnoreCase))
            .Select(x => new
            {
                Assembly = x,
                Interface = x.GetType(
                    InterfaceTypeName,
                    throwOnError: false,
                    ignoreCase: false)
            })
            .Where(x => x.Interface is not null)
            .ToArray();

        if (candidates.Length == 0)
        {
            throw new InvalidOperationException(
                $"{InputLibraryModId} is loaded, but its runtime interface " +
                $"type '{InterfaceTypeName}' was not found.");
        }

        foreach (var candidate in candidates)
        {
            Type interfaceType = candidate.Interface!;

            _logger.WriteLine(
                $"{_logPrefix} Trying Input Library interface: " +
                $"{candidate.Assembly.FullName}; " +
                $"Location={GetSafeLocation(candidate.Assembly)}");

            MethodInfo closedGetController =
                getControllerDefinition.MakeGenericMethod(interfaceType);

            object? weakController =
                closedGetController.Invoke(_modLoader, null);

            if (weakController is null ||
                !TryGetWeakTarget(weakController, out object? target) ||
                target is null)
            {
                continue;
            }

            EventInfo? inputEvent =
                interfaceType.GetEvent("OnInput") ??
                interfaceType.GetEvent("OnInputEvent");

            if (inputEvent?.EventHandlerType is null)
            {
                throw new InvalidOperationException(
                    $"The registered {InterfaceTypeName} controller was found, " +
                    "but it exposes neither OnInput nor OnInputEvent.");
            }

            MethodInfo receiveMethod =
                typeof(InputLibraryBridge).GetMethod(
                    nameof(ReceiveInput),
                    BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(
                    nameof(InputLibraryBridge),
                    nameof(ReceiveInput));

            Delegate handler = Delegate.CreateDelegate(
                inputEvent.EventHandlerType,
                this,
                receiveMethod,
                throwOnBindFailure: true)
                ?? throw new InvalidOperationException(
                    "Input Library event delegate creation returned null.");

            inputEvent.AddEventHandler(target, handler);

            _weakController = weakController;
            _target = target;
            _inputEvent = inputEvent;
            _handler = handler;
            _subscribed = true;

            _logger.WriteLine(
                $"{_logPrefix} Connected to {InputLibraryModId}." +
                $"{inputEvent.Name} using provider runtime type " +
                $"{interfaceType.AssemblyQualifiedName}.");

            return;
        }

        throw new InvalidOperationException(
            $"The required {InputLibraryModId} controller is registered under " +
            "a different runtime interface identity, and no loaded interface " +
            "candidate returned a controller.");
    }

    private static MethodInfo FindGetControllerMethod()
    {
        // GetController<T>() is declared on the inherited IModLoaderV1
        // interface rather than directly on IModLoader. Interface reflection
        // does not reliably include inherited members when GetMethods() is
        // called only on the most-derived interface, so search the complete
        // interface hierarchy explicitly.
        IEnumerable<Type> loaderInterfaces =
            new[] { typeof(IModLoader) }
                .Concat(typeof(IModLoader).GetInterfaces());

        MethodInfo? method = loaderInterfaces
            .SelectMany(x => x.GetMethods())
            .FirstOrDefault(x =>
                x.Name == "GetController" &&
                x.IsGenericMethodDefinition &&
                x.GetGenericArguments().Length == 1 &&
                x.GetParameters().Length == 0);

        return method ?? throw new MissingMethodException(
            typeof(IModLoader).FullName,
            "GetController<T>() in IModLoader interface hierarchy");
    }

    private static bool TryGetWeakTarget(
        object weakController,
        out object? target)
    {
        MethodInfo? tryGetTarget = weakController
            .GetType()
            .GetMethod(
                "TryGetTarget",
                BindingFlags.Instance | BindingFlags.Public);

        if (tryGetTarget is null)
        {
            target = null;
            return false;
        }

        object?[] arguments = { null };
        object? result = tryGetTarget.Invoke(weakController, arguments);

        target = arguments[0];
        return result is true && target is not null;
    }

    private static string GetSafeLocation(Assembly assembly)
    {
        try
        {
            return string.IsNullOrWhiteSpace(assembly.Location)
                ? "<dynamic/shared>"
                : assembly.Location;
        }
        catch
        {
            return "<unavailable>";
        }
    }

    // InputLibrary64 uses true for keyboard and false for controller.
    private void ReceiveInput(
        int input,
        bool risingEdge,
        bool controlType)
    {
        InputDevice device = controlType
            ? InputDevice.Keyboard
            : InputDevice.Controller;

        InputReceived?.Invoke(
            new InputEvent(
                (InputLibraryAction)input,
                risingEdge,
                device));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_subscribed &&
            _inputEvent is not null &&
            _target is not null &&
            _handler is not null)
        {
            try
            {
                _inputEvent.RemoveEventHandler(_target, _handler);
            }
            catch (Exception ex)
            {
                _logger.WriteLine(
                    $"{_logPrefix} Failed to detach Input Library event: {ex}");
            }
        }

        _subscribed = false;
        _handler = null;
        _inputEvent = null;
        _target = null;
        _weakController = null;
    }
}

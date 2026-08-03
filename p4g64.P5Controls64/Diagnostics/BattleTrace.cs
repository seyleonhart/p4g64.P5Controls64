using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Reloaded.Mod.Interfaces;

namespace p4g64.P5Controls64.Diagnostics;

/// <summary>
/// Synchronous, auto-flushed battle trace used by diagnostic builds.
/// The file remains readable while P4G is running and should preserve the
/// final completed trace line even if the process terminates immediately.
/// </summary>
public sealed class BattleTrace : IDisposable
{
    private readonly object _sync = new();
    private readonly ILogger _logger;
    private readonly string _prefix;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly StreamWriter _writer;
    private bool _disposed;

    public BattleTrace(ILogger logger, string prefix)
    {
        _logger = logger;
        _prefix = prefix;

        string fileName =
            $"p4g64.P5Controls64-battle-trace-{Environment.ProcessId}-" +
            $"{DateTime.Now:yyyyMMdd-HHmmss}.log";
        FilePath = Path.Combine(Path.GetTempPath(), fileName);

        var stream = new FileStream(
            FilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.WriteThrough);

        _writer = new StreamWriter(stream, new UTF8Encoding(false))
        {
            AutoFlush = true,
        };

        AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        Write(
            $"TRACE START process={Environment.ProcessId} " +
            $"framework={RuntimeInformation.FrameworkDescription} " +
            $"os={RuntimeInformation.OSDescription}");
        _logger.WriteLine($"{_prefix} Battle trace file: {FilePath}");
    }

    public string FilePath { get; }

    public void Write(string message)
    {
        if (_disposed)
            return;

        try
        {
            lock (_sync)
            {
                if (_disposed)
                    return;

                _writer.WriteLine(
                    $"{DateTime.Now:O} " +
                    $"+{_clock.Elapsed.TotalMilliseconds,12:F3}ms " +
                    $"T{Environment.CurrentManagedThreadId:D2} " +
                    message);
                _writer.Flush();
            }
        }
        catch
        {
            // Diagnostic logging must never alter native callback behavior.
        }
    }

    private void OnFirstChanceException(object? sender, FirstChanceExceptionEventArgs args)
    {
        Exception ex = args.Exception;
        if (ex is AccessViolationException or SEHException or NullReferenceException)
        {
            Write(
                $"FIRST-CHANCE {ex.GetType().FullName}: {ex.Message} " +
                $"stack={ex.StackTrace ?? "<none>"}");
        }
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        Write(
            $"UNHANDLED terminating={args.IsTerminating} " +
            $"exception={args.ExceptionObject}");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;

        Write("TRACE STOP");

        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _writer.Dispose();
        }
    }
}

using System.ComponentModel;
using System.Diagnostics;
using ADHDWindows.Core.Logging;
using ADHDWindows.Core.Safety;

namespace ADHDWindows.Platform;

/// <summary>Запускает сторожевой процесс и перезапускает его, если он завершился раньше программы.</summary>
/// <param name="onLost">Сторожа больше нет и не будет: программа должна сама слушать аварийную клавишу. Вызывается один раз.</param>
public sealed class WatchdogProcess(string executable, WatchdogArguments arguments, ILog log, Action? onLost = null) : IDisposable
{
    private const int MaxRestarts = 5;

    /// <summary>Проработал столько — прошлые сбои забыты: за неделю работы пять случайных сбоев не должны лишать защиты.</summary>
    private static readonly TimeSpan StableAfter = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private Process? _process;
    private int _restarts;
    private long _launched;
    private bool _stopped;

    public bool Start()
    {
        lock (_lock)
        {
            return !_stopped && Launch();
        }
    }

    /// <summary>Перестаёт следить за сторожем. Сам он работает дальше: после выхода программы он завершится сам.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _stopped = true;
            _process?.Dispose();
            _process = null;
        }
    }

    private bool Launch()
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        foreach (var argument in arguments.ToList())
        {
            info.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.Exited += OnExited;
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
        {
            log.Error($"Не удалось запустить сторожевой процесс: {executable}", exception);
            process.Dispose();
            return false;
        }

        _process?.Dispose();
        _process = process;
        _launched = Stopwatch.GetTimestamp();
        log.Info($"Сторожевой процесс запущен: {process.Id}");
        return true;
    }

    private void OnExited(object? sender, EventArgs e)
    {
        if (!Restart(sender))
        {
            onLost?.Invoke();
        }
    }

    /// <summary>False — сторож потерян.</summary>
    private bool Restart(object? sender)
    {
        lock (_lock)
        {
            if (_stopped || !ReferenceEquals(sender, _process))
            {
                return true;
            }

            if (Stopwatch.GetElapsedTime(_launched) >= StableAfter)
            {
                _restarts = 0;
            }

            if (_restarts == MaxRestarts)
            {
                log.Error("Сторожевой процесс больше не перезапускается: слишком много сбоев");
                return false;
            }

            _restarts++;
            log.Warn($"Сторожевой процесс завершился, перезапуск {_restarts}");
            return Launch();
        }
    }
}

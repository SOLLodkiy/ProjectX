using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ADHDWindows.Core.Input;
using ADHDWindows.Core.Logging;

namespace ADHDWindows.Platform;

/// <summary>
/// Глобальный хук мыши. Система ждёт обработчик хука при каждом событии мыши, поэтому он работает
/// в отдельном потоке, только записывает событие в очередь и не зависит от загрузки интерфейса.
/// Подписчик вызывается из очереди, в отдельной задаче, и не влияет на задержку мыши.
/// </summary>
/// <param name="handler">Нажатия и отпускания кнопок.</param>
/// <param name="log">Журнал.</param>
/// <param name="wheel">Повороты колеса. Без обработчика колесо не читается.</param>
public sealed class MouseHook(Action<MouseButtonChanged> handler, ILog log, Action<MouseWheelTurned>? wheel = null) : IDisposable
{
    public const int LeftDown = 0x0201;
    public const int LeftUp = 0x0202;
    public const int RightDown = 0x0204;
    public const int RightUp = 0x0205;
    public const int MiddleDown = 0x0207;
    public const int MiddleUp = 0x0208;
    public const int Wheel = 0x020A;

    /// <summary>Поворот на одно деление, WHEEL_DELTA.</summary>
    public const int WheelDelta = 120;

    /// <summary>Флаг LLMHF_INJECTED.</summary>
    public const uint InjectedFlag = 0x01;

    /// <summary>Флаг LLMHF_LOWER_IL_INJECTED.</summary>
    public const uint LowerIntegrityInjectedFlag = 0x02;

    private const int MouseHookId = 14;

    // Поворот колеса — старшее слово mouseData.
    private const int WheelDeltaOffset = 10;

    // Смещение поля flags в MSLLHOOKSTRUCT: POINT занимает 8 байт, mouseData 4.
    private const int FlagsOffset = 12;

    // Очередь нужна на случай занятого подписчика. Устаревшие клики важны меньше, чем отсутствие задержки.
    private const int QueueCapacity = 1024;

    private readonly Channel<object> _queue = Channel.CreateBounded<object>(
        new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });

    /// <summary>Как часто проверяется, что хук жив.</summary>
    private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(10);

    private readonly HookHealth _health = new();
    private HookCallback? _callback;
    private volatile bool _unswap;
    private Thread? _thread;
    private Task? _dispatcher;
    private uint _threadId;
    private bool _stopped;

    /// <summary>Ставит хук. Если система отказала, пишет об этом в журнал и возвращает false: программа работает дальше без кликов.</summary>
    public bool Start()
    {
        ObjectDisposedException.ThrowIf(_stopped, this);
        if (_thread is not null)
        {
            return true;
        }

        using var ready = new ManualResetEventSlim();
        var installed = false;
        var thread = new Thread(() => Run(ready, value => installed = value))
        {
            IsBackground = true,
            Name = "MouseHook",
            Priority = ThreadPriority.AboveNormal,
        };
        thread.Start();
        ready.Wait();
        if (!installed)
        {
            thread.Join();
            return false;
        }

        _thread = thread;
        _dispatcher = Task.Run(DispatchAsync);
        return true;
    }

    public void Dispose()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        if (_thread is not null)
        {
            NativeMessages.PostQuit(_threadId);
            _thread.Join();
        }

        _queue.Writer.TryComplete();
        _dispatcher?.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Кнопки поменяны механикой (<see cref="MouseButtonsSwapped"/>): хук видит их поменянными и переводит обратно,
    /// чтобы событие называло физическую кнопку.
    /// </summary>
    public bool Unswap
    {
        get => _unswap;
        set => _unswap = value;
    }

    /// <summary>
    /// Переводит сообщение хука в событие. Возвращает null для сообщений без смены кнопки.
    /// <paramref name="unswap"/> меняет левую и правую кнопки местами.
    /// </summary>
    public static MouseButtonChanged? Translate(int message, uint flags, TimeSpan time, bool unswap = false)
    {
        var injected = (flags & (InjectedFlag | LowerIntegrityInjectedFlag)) != 0;
        if (unswap)
        {
            message = message switch
            {
                LeftDown => RightDown,
                LeftUp => RightUp,
                RightDown => LeftDown,
                RightUp => LeftUp,
                _ => message,
            };
        }

        return message switch
        {
            LeftDown => new MouseButtonChanged(MouseButton.Left, Pressed: true, injected, time),
            LeftUp => new MouseButtonChanged(MouseButton.Left, Pressed: false, injected, time),
            RightDown => new MouseButtonChanged(MouseButton.Right, Pressed: true, injected, time),
            RightUp => new MouseButtonChanged(MouseButton.Right, Pressed: false, injected, time),
            MiddleDown => new MouseButtonChanged(MouseButton.Middle, Pressed: true, injected, time),
            MiddleUp => new MouseButtonChanged(MouseButton.Middle, Pressed: false, injected, time),
            _ => null,
        };
    }

    /// <summary>Переводит поворот колеса в событие: направление не важно, важна длина поворота.</summary>
    public static MouseWheelTurned TranslateWheel(short delta, uint flags, TimeSpan time) =>
        new(Math.Abs((double)delta) / WheelDelta, (flags & (InjectedFlag | LowerIntegrityInjectedFlag)) != 0, time);

    private void Run(ManualResetEventSlim ready, Action<bool> report)
    {
        _threadId = NativeMessages.GetCurrentThreadId();
        NativeMessages.EnsureQueue();

        // Делегат хранится в поле: сборщик мусора не должен удалить его, пока им пользуется система.
        _callback = OnHook;
        var hook = SetWindowsHookExW(MouseHookId, _callback, GetModuleHandleW(null), 0);
        if (hook == IntPtr.Zero)
        {
            log.Error("Не удалось поставить хук мыши", new Win32Exception(Marshal.GetLastWin32Error()));
            report(false);
            ready.Set();
            return;
        }

        report(true);
        ready.Set();
        log.Info("Хук мыши поставлен");

        var timer = NativeMessages.StartTimer(HealthInterval);
        while (NativeMessages.GetMessageW(out var message, IntPtr.Zero, 0, 0) > 0)
        {
            if (message.Message == NativeMessages.TimerMessage)
            {
                if (_health.IsDead(CursorControl.Position()))
                {
                    hook = Reinstall(hook);
                }

                continue;
            }

            NativeMessages.DispatchMessageW(ref message);
        }

        NativeMessages.StopTimer(timer);
        UnhookWindowsHookEx(hook);
        log.Info("Хук мыши снят");
    }

    /// <summary>Windows молча снимает хук, который однажды ответил слишком поздно. Без проверки клики пропали бы до перезапуска.</summary>
    private IntPtr Reinstall(IntPtr old)
    {
        UnhookWindowsHookEx(old);
        var hook = SetWindowsHookExW(MouseHookId, _callback!, GetModuleHandleW(null), 0);
        if (hook == IntPtr.Zero)
        {
            log.Error("Хук мыши не восстановлен", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        else
        {
            log.Warn("Система перестала вызывать хук мыши: он поставлен заново");
        }

        return hook;
    }

    private IntPtr OnHook(int code, IntPtr message, IntPtr data)
    {
        _health.Beat();
        if (code >= 0)
        {
            var kind = (int)message;

            // Движение мыши идёт чаще всего, поэтому отсеивается до чтения данных.
            if (kind is >= LeftDown and <= MiddleUp)
            {
                var flags = (uint)Marshal.ReadInt32(data, FlagsOffset);
                if (Translate(kind, flags, Stopwatch.GetElapsedTime(0), _unswap) is { } change)
                {
                    _queue.Writer.TryWrite(change);
                }
            }
            else if (kind == Wheel && wheel is not null)
            {
                _queue.Writer.TryWrite(TranslateWheel(
                    Marshal.ReadInt16(data, WheelDeltaOffset),
                    (uint)Marshal.ReadInt32(data, FlagsOffset),
                    Stopwatch.GetElapsedTime(0)));
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private async Task DispatchAsync()
    {
        await foreach (var change in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if (change is MouseWheelTurned turn)
                {
                    wheel?.Invoke(turn);
                }
                else
                {
                    handler((MouseButtonChanged)change);
                }
            }
            catch (Exception exception)
            {
                log.Error("Обработчик событий мыши завершился с ошибкой", exception);
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int id, HookCallback callback, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    private delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);
}

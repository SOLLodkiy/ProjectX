using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ADHDWindows.App.Design;

/// <summary>
/// Перенос окна между мониторами с разным масштабом. Размер окна зависит от масштаба, а монитор окна — от его размера.
/// Если менять размер прямо на границе, окно без конца прыгает между мониторами. Поэтому во время перетаскивания
/// размер на экране постоянный, а после него меняется вокруг середины окна: она остаётся на выбранном мониторе.
/// Файл общий с установщиком.
/// </summary>
public sealed class MonitorDrag
{
    private const int WindowPosChanging = 0x0046;
    private const int DpiChanged = 0x02E0;
    private const int GetDpiScaledSize = 0x02E4;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint Nearest = 2;

    private readonly Window _window;
    private readonly Action _rescale;
    private Point? _center;

    /// <param name="window">Окно без системной рамки.</param>
    /// <param name="rescale">Пересчитывает размер содержимого. Пока <see cref="Dragging"/>, пиксель арта не меняется.</param>
    public MonitorDrag(Window window, Action rescale)
    {
        _window = window;
        _rescale = rescale;
        window.SourceInitialized += (_, _) => HwndSource.FromHwnd(Handle)?.AddHook(OnMessage);
    }

    public bool Dragging { get; private set; }

    private IntPtr Handle => new WindowInteropHelper(_window).Handle;

    /// <summary>Тащит окно, пока нажата левая кнопка мыши.</summary>
    public void Drag() => Drag(_window.DragMove);

    /// <param name="move">Двигает окно и возвращается, когда его отпустили.</param>
    public void Drag(Action move)
    {
        Dragging = true;
        try
        {
            move();
        }
        finally
        {
            Dragging = false;
            if (GetWindowRect(Handle, out var bounds))
            {
                KeepCenter(bounds);
            }

            _rescale();
        }
    }

    private void KeepCenter(Rect32 bounds)
    {
        _center = new Point((bounds.Left + bounds.Right) / 2.0, (bounds.Top + bounds.Bottom) / 2.0);

        // Размер меняется при раскладке, она идёт раньше этого приоритета.
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => _center = null));
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case GetDpiScaledSize when GetWindowRect(window, out var now):
                // Система не подгоняет размер сама: иначе окно сначала сожмётся, а потом вернётся к целым пикселям.
                Marshal.WriteInt32(lParam, 0, now.Right - now.Left);
                Marshal.WriteInt32(lParam, 4, now.Bottom - now.Top);
                handled = true;
                return new IntPtr(1);

            case DpiChanged when !Dragging && _window.IsLoaded:
                KeepCenter(Marshal.PtrToStructure<Rect32>(lParam));
                break;

            case WindowPosChanging when _center is { } center:
                var place = Marshal.PtrToStructure<WindowPos>(lParam);
                if ((place.Flags & NoSize) == 0 && place.Width > 0 && place.Height > 0)
                {
                    // Размер и место меняются одним действием, чтобы середина ни на миг не ушла на другой монитор.
                    place.X = (int)Math.Round(center.X - (place.Width / 2.0));
                    place.Y = Math.Max((int)Math.Round(center.Y - (place.Height / 2.0)), TopOfScreen(center));
                    place.Flags &= ~NoMove;
                    Marshal.StructureToPtr(place, lParam, false);
                }

                break;
        }

        return IntPtr.Zero;
    }

    /// <summary>Выше этой линии заголовок окна стал бы недоступен.</summary>
    private static int TopOfScreen(Point center)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        var monitor = MonitorFromPoint(new Point32 { X = (int)center.X, Y = (int)center.Y }, Nearest);
        return GetMonitorInfo(monitor, ref info) ? info.Work.Top : int.MinValue;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect32 bounds);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point32 point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Screen;
        public Rect32 Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr Window;
        public IntPtr After;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Flags;
    }
}

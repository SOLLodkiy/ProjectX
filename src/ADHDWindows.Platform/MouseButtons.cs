using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ADHDWindows.Platform;

/// <summary>Назначение кнопок мыши: левая и правая могут быть поменяны местами в настройках системы.</summary>
public static class MouseButtons
{
    private const int SwapButtonMetric = 23;
    private const uint LeftUp = 0x0004;
    private const uint RightUp = 0x0010;

    private static readonly TimeSpan ReleaseWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReleasePoll = TimeSpan.FromMilliseconds(10);

    /// <summary>Поменяны ли сейчас левая и правая кнопки.</summary>
    public static bool IsSwapped() => GetSystemMetrics(SwapButtonMetric) != 0;

    /// <summary>
    /// Меняет кнопки до перезагрузки, не записывая выбор в профиль пользователя.
    /// Глобальный хук мыши после этого тоже видит кнопки поменянными.
    /// </summary>
    /// <remarks>
    /// Зажатая в этот момент кнопка отпустилась бы уже под другим названием, и прежняя «залипла» бы в системе до
    /// следующего клика. Поэтому смена недолго ждёт отпускания, а если не дождалась, отпускает кнопки сама.
    /// </remarks>
    public static void SetSwapped(bool swapped)
    {
        if (swapped == IsSwapped())
        {
            return;
        }

        var deadline = Stopwatch.GetTimestamp() + (long)(ReleaseWait.TotalSeconds * Stopwatch.Frequency);
        while (CursorControl.AnyButtonDown() && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(ReleasePoll);
        }

        if (CursorControl.AnyButtonDown())
        {
            mouse_event(LeftUp, 0, 0, 0, IntPtr.Zero);
            mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        }

        SwapMouseButton(swapped);
    }

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SwapMouseButton([MarshalAs(UnmanagedType.Bool)] bool swap);
}

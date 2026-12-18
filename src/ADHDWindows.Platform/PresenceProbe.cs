using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ADHDWindows.Platform;

/// <summary>Счётчики Windows, по которым видно, был ли человек за компьютером, даже если часы переводили.</summary>
public static class PresenceProbe
{
    private const string BootKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters";
    private const int SystemExecutionState = 16;
    private const uint DisplayRequired = 0x2;

    /// <summary>Время с загрузки Windows вместе со сном и гибернацией.</summary>
    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Номер загрузки Windows. Null — прочитать не удалось.</summary>
    public static long? BootId()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(BootKey);
            return key?.GetValue("BootId") is int id ? id : null;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Какая-то программа не даёт экрану погаснуть: так делают плееры, пока идёт видео.</summary>
    public static bool IsDisplayHeld() =>
        CallNtPowerInformation(SystemExecutionState, IntPtr.Zero, 0, out var state, sizeof(uint)) == 0 && (state & DisplayRequired) != 0;

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputLength, out uint output, uint outputLength);
}

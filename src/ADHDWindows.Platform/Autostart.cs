using System;
using Microsoft.Win32;

namespace ADHDWindows.Platform
{
    /// <summary>
    /// Запуск вместе с Windows для текущего пользователя. Состояние хранит только реестр Windows: его же меняет Диспетчер задач.
    /// Файл подключён и к установщику, который собирается под .NET Framework, поэтому написан без новых возможностей .NET.
    /// </summary>
    public sealed class Autostart
    {
        public const string ValueName = "ADHDWindows";
        public const string WindowsRoot = @"Software\Microsoft\Windows\CurrentVersion";

        private readonly string _executable;
        private readonly string _runKey;
        private readonly string _approvedKey;

        /// <param name="root">Раздел реестра пользователя. Проверки задают свой.</param>
        public Autostart(string executable, string root = WindowsRoot)
        {
            _executable = executable;
            _runKey = root + @"\Run";
            _approvedKey = root + @"\Explorer\StartupApproved\Run";
        }

        private string Command => "\"" + _executable + "\"";

        /// <summary>False и тогда, когда запуск отключили в Диспетчере задач или он указывает на другую копию.</summary>
        public bool IsEnabled
        {
            get
            {
                using (var run = Registry.CurrentUser.OpenSubKey(_runKey))
                using (var approved = Registry.CurrentUser.OpenSubKey(_approvedKey))
                {
                    // Нечётный первый байт — запись отключена в Диспетчере задач.
                    var disabled = approved?.GetValue(ValueName) is byte[] state && state.Length > 0 && (state[0] & 1) == 1;
                    return IsOurs(run) && !disabled;
                }
            }
        }

        public void Enable()
        {
            using (var run = Registry.CurrentUser.CreateSubKey(_runKey))
            {
                run.SetValue(ValueName, Command);
            }

            ForgetApproval();
        }

        /// <summary>Убирает запись. Запись другой копии программы остаётся.</summary>
        public void Disable()
        {
            using (var run = Registry.CurrentUser.OpenSubKey(_runKey, true))
            {
                if (run == null || !IsOurs(run))
                {
                    return;
                }

                run.DeleteValue(ValueName, false);
            }

            ForgetApproval();
        }

        private bool IsOurs(RegistryKey? run) =>
            string.Equals(run?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);

        private void ForgetApproval()
        {
            using (var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, true))
            {
                approved?.DeleteValue(ValueName, false);
            }
        }
    }
}

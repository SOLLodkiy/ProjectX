using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace ADHDWindows.Setup.Engine
{
    /// <summary>Закрывает установленную копию программы. Копии из других папок не трогает.</summary>
    public static class AppControl
    {
        private const string AppProcess = "ADHDWindows";
        private const string WatchdogProcess = "ADHDWindows.Watchdog";
        private const string BridgeProcess = "ADHDWindows.BrowserHost";
        private const int HashLength = 16;

        private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(5);

        /// <summary>Сторож откатывает каждое изменение не дольше 10 секунд, обычно это доли секунды.</summary>
        private static readonly TimeSpan RollbackTimeout = TimeSpan.FromSeconds(30);

        /// <summary>За это время расширения в браузерах узнают, что программы нет, и открывают сайты.</summary>
        private static readonly TimeSpan BridgeGrace = TimeSpan.FromSeconds(2);

        /// <summary>Имя сигнала выхода. Повторяет <c>ScopedName.Quit</c> из ADHDWindows.Core, совпадение проверяет тест.</summary>
        public static string QuitSignal(string installDir)
        {
            var path = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
            using (var sha = SHA256.Create())
            {
                var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "");
                return @"Local\ADHDWindows.Quit." + hash.Substring(0, HashLength);
            }
        }

        /// <param name="removeNativeHosts">Вызывается до закрытия мостов, иначе браузер сразу запустит их снова.</param>
        public static void Stop(string installDir, Action removeNativeHosts)
        {
            if (IsRunning(installDir, AppProcess))
            {
                if (EventWaitHandle.TryOpenExisting(QuitSignal(installDir), out var signal))
                {
                    using (signal)
                    {
                        signal.Set();
                    }

                    WaitForExit(installDir, AppProcess, QuitTimeout);
                }

                Kill(installDir, AppProcess);
            }

            // После выхода программы сторож возвращает системе всё, что она не успела вернуть сама.
            WaitForExit(installDir, WatchdogProcess, RollbackTimeout);
            Kill(installDir, WatchdogProcess);

            if (IsRunning(installDir, BridgeProcess))
            {
                Thread.Sleep(BridgeGrace);
            }

            removeNativeHosts();
            Kill(installDir, BridgeProcess);
        }

        /// <summary>Откатывает изменения Windows, оставшиеся от прошлых запусков. False — вернуть удалось не всё.</summary>
        public static bool Restore(SetupTarget target)
        {
            if (!File.Exists(Path.Combine(target.UserDir, "recovery.json")) || !File.Exists(target.WatchdogPath))
            {
                return true;
            }

            var info = new ProcessStartInfo(target.WatchdogPath, "--restore " + Quote(target.InstallDir) + " " + Quote(target.UserDir))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var process = Process.Start(info)!)
            {
                if (!process.WaitForExit((int)RollbackTimeout.TotalMilliseconds))
                {
                    process.Kill();
                    process.WaitForExit((int)KillTimeout.TotalMilliseconds);
                    return false;
                }

                return process.ExitCode == 0;
            }
        }

        public static string Quote(string value) => "\"" + value.TrimEnd('\\') + "\"";

        private static bool IsRunning(string installDir, string name)
        {
            var found = Find(installDir, name);
            found.ForEach(process => process.Dispose());
            return found.Count > 0;
        }

        private static List<Process> Find(string installDir, string name)
        {
            var root = FileList.WithSlash(installDir);
            var found = new List<Process>();
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (process.MainModule?.FileName?.StartsWith(root, StringComparison.OrdinalIgnoreCase) == true)
                    {
                        found.Add(process);
                        continue;
                    }
                }
                catch (Exception exception) when (exception is Win32Exception || exception is InvalidOperationException)
                {
                    // Процесс уже завершился или запущен другим пользователем.
                }

                process.Dispose();
            }

            return found;
        }

        private static void WaitForExit(string installDir, string name, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            foreach (var process in Find(installDir, name))
            {
                using (process)
                {
                    process.WaitForExit((int)Math.Max(0, (timeout - watch.Elapsed).TotalMilliseconds));
                }
            }
        }

        private static void Kill(string installDir, string name)
        {
            foreach (var process in Find(installDir, name))
            {
                using (process)
                {
                    try
                    {
                        process.Kill();
                        process.WaitForExit((int)KillTimeout.TotalMilliseconds);
                    }
                    catch (InvalidOperationException)
                    {
                        // Уже завершился сам.
                    }
                    catch (Win32Exception exception)
                    {
                        throw new SetupException("Программа ещё работает, и закрыть её не получилось. Закройте её через трей и попробуйте снова.", exception);
                    }
                }
            }
        }
    }
}

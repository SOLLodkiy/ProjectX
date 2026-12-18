using System.Diagnostics;
using System.Windows;
using ADHDWindows.Setup.Engine;
using ADHDWindows.Setup.Ui;

namespace ADHDWindows.Setup
{
    /// <summary>Установщик. Тот же файл без архива программы лежит рядом с ней как Uninstall.exe и удаляет её.</summary>
    internal static class Program
    {
        private const int Failed = 1;
        private const string TempPrefix = "ADHDWindows-uninstall-";
        private const int ParentExitMilliseconds = 10_000;

        [STAThread]
        private static int Main(string[] args)
        {
            var options = new SetupOptions(args);
            try
            {
                if (options.IsUninstall && !options.IsRelocated)
                {
                    Relocate(options);
                    return 0;
                }

                WaitForParent(options);
                using (var single = new Mutex(true, @"Local\ADHDWindows.Setup", out var first))
                {
                    if (!first)
                    {
                        return Failed;
                    }

                    if (options.Silent)
                    {
                        RunSilently(options);
                    }
                    else
                    {
                        new Application().Run(new SetupWindow(options));
                    }

                    GC.KeepAlive(single);
                }

                return 0;
            }
            catch (Exception error)
            {
                SetupLog.Write(error);
                if (!options.Silent)
                {
                    MessageBox.Show(error.Message, "ADHDWindows", MessageBoxButton.OK, MessageBoxImage.Error);
                }

                return Failed;
            }
            finally
            {
                if (options.IsRelocated)
                {
                    DeleteSelf();
                }
            }
        }

        private static void RunSilently(SetupOptions options)
        {
            if (options.IsUninstall)
            {
                new Uninstaller(options.TargetFor(options.Dir)).Run(options.DeleteData, _ => { });
            }
            else
            {
                options.Install(options.Dir, options.DesktopShortcut, options.Autostart, _ => { });
            }
        }

        /// <summary>Работающий файл нельзя удалить, поэтому удаление продолжает его копия из временной папки.</summary>
        private static void Relocate(SetupOptions options)
        {
            if (!FileList.Exists(options.Dir))
            {
                throw new SetupException("Рядом с этим файлом нет установленной программы.");
            }

            var dir = Path.Combine(Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var copy = Path.Combine(dir, "Uninstall.exe");
            File.Copy(SetupOptions.SelfPath, copy);
            using (var current = Process.GetCurrentProcess())
            {
                var info = new ProcessStartInfo(copy, options.ForRelocated(current.Id)) { UseShellExecute = false, WorkingDirectory = dir };
                Process.Start(info)?.Dispose();
            }
        }

        private static void WaitForParent(SetupOptions options)
        {
            if (options.Parent is int id)
            {
                try
                {
                    using (var parent = Process.GetProcessById(id))
                    {
                        parent.WaitForExit(ParentExitMilliseconds);
                    }
                }
                catch (ArgumentException)
                {
                    // Уже завершился.
                }
            }
        }

        private static void DeleteSelf()
        {
            var dir = Path.GetDirectoryName(SetupOptions.SelfPath)!;
            if (!Path.GetFileName(dir).StartsWith(TempPrefix, StringComparison.Ordinal))
            {
                return;
            }

            // Пауза нужна, чтобы этот процесс успел завершиться.
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 3 127.0.0.1 >nul & rd /s /q " + AppControl.Quote(dir))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            })?.Dispose();
        }
    }
}

using ADHDWindows.Modules.Locks.Sites;

namespace ADHDWindows.Setup.Engine
{
    /// <summary>Удаляет программу и возвращает Windows в исходное состояние.</summary>
    public sealed class Uninstaller
    {
        private const int DeleteAttempts = 20;
        private static readonly TimeSpan DeleteDelay = TimeSpan.FromMilliseconds(250);

        /// <summary>Эти файлы программа пишет сама уже после установки.</summary>
        private static readonly string[] WrittenLater =
        {
            @"browser-host\" + NativeHostKeys.Name + ".chromium.json",
            @"browser-host\" + NativeHostKeys.Name + ".firefox.json",
        };

        private readonly SetupTarget _target;
        private readonly SystemEntries _entries;

        public Uninstaller(SetupTarget target)
        {
            _target = target;
            _entries = new SystemEntries(target);
        }

        /// <summary>
        /// Возвращает то, что осталось в папке программы: свои модули и другие файлы пользователя не удаляются.
        /// </summary>
        /// <param name="deleteUserData">Удалить и сохранение со статистикой. Вернуть их будет нельзя.</param>
        public IReadOnlyList<string> Run(bool deleteUserData, Action<double> progress)
        {
            var dir = _target.InstallDir;
            if (!FileList.Exists(dir))
            {
                throw new SetupException("В этой папке нет установленной программы: " + dir);
            }

            progress(0.05);
            AppControl.Stop(dir, _entries.RemoveNativeHosts);
            progress(0.3);
            if (!AppControl.Restore(_target))
            {
                // Без файлов программы откатывать будет нечем, поэтому удаление останавливается.
                throw new SetupException("Не удалось вернуть все настройки Windows. Программа не удалена, попробуйте ещё раз.");
            }

            progress(0.5);

            // Uninstall.exe, список файлов и запись в «Приложениях» удаляются последними: прерванное удаление можно повторить.
            var uninstaller = Path.GetFileName(_target.UninstallerPath);
            var files = FileList.Read(dir).Concat(WrittenLater).Where(file => file != uninstaller);
            DeleteFiles(dir, files, share => progress(0.5 + (0.45 * share)));
            _entries.RemoveAll();
            DeleteFiles(dir, new[] { uninstaller, FileList.Name });
            if (deleteUserData && Directory.Exists(_target.UserDir))
            {
                Directory.Delete(_target.UserDir, true);
            }

            progress(1);
            if (!Directory.Exists(dir))
            {
                return new string[0];
            }

            var left = Directory.GetFileSystemEntries(dir);
            if (left.Length == 0)
            {
                Directory.Delete(dir);
            }

            return left;
        }

        /// <summary>Удаляет файлы и папки, которые после этого опустели.</summary>
        internal static void DeleteFiles(string dir, IEnumerable<string> files, Action<double>? progress = null)
        {
            var list = files.ToList();
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < list.Count; index++)
            {
                if (FileList.IsInside(dir, list[index]))
                {
                    Delete(Path.Combine(dir, list[index]));
                    for (var parent = Path.GetDirectoryName(list[index]); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                    {
                        folders.Add(parent!);
                    }
                }

                progress?.Invoke((index + 1.0) / list.Count);
            }

            foreach (var folder in folders.OrderByDescending(folder => folder.Length))
            {
                var path = Path.Combine(dir, folder);
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                {
                    Directory.Delete(path);
                }
            }
        }

        private static void Delete(string path)
        {
            for (var attempt = 1; File.Exists(path); attempt++)
            {
                try
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    if (attempt == DeleteAttempts)
                    {
                        throw new SetupException("Файл занят другой программой: " + path, exception);
                    }

                    Thread.Sleep(DeleteDelay);
                }
            }
        }
    }
}

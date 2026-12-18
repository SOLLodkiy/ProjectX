using System.IO.Compression;

namespace ADHDWindows.Setup.Engine
{
    /// <summary>Ставит программу или обновляет её поверх прошлой версии.</summary>
    public sealed class Installer
    {
        private const string StagingDir = "~setup";
        private const int MoveAttempts = 20;
        private const double ExtractShare = 0.8;
        private const double MoveShare = 0.18;

        private static readonly TimeSpan MoveDelay = TimeSpan.FromMilliseconds(250);

        private readonly SetupTarget _target;
        private readonly SystemEntries _entries;

        public Installer(SetupTarget target)
        {
            _target = target;
            _entries = new SystemEntries(target);
        }

        /// <param name="payload">Архив с файлами программы.</param>
        /// <param name="progress">Доля выполненного от 0 до 1.</param>
        public void Run(Stream payload, string version, bool desktopShortcut, bool autostart, Action<double> progress)
        {
            var dir = _target.InstallDir;
            if (SystemEntries.FindInstalled(_target.RegistryRoot) is string other && !FileList.SameDir(other, dir))
            {
                throw new SetupException("Программа уже установлена в папке " + other + ". Сначала удалите её.");
            }

            var fresh = !FileList.Exists(dir);
            var existed = Directory.Exists(dir);
            if (fresh && existed && Directory.EnumerateFileSystemEntries(dir).Any())
            {
                throw new SetupException("В выбранной папке уже есть другие файлы. Выберите пустую папку.");
            }

            var old = FileList.Read(dir);
            var staging = Path.Combine(dir, StagingDir);
            var placed = new List<string>();
            try
            {
                // Сначала всё распаковывается отдельно: нехватка места или повреждённый архив не испортят рабочую версию.
                Directory.CreateDirectory(dir);
                DeleteTree(staging);
                var files = Extract(payload, staging, share => progress(share * ExtractShare), out var size);

                AppControl.Stop(dir, _entries.RemoveNativeHosts);

                // Список пишется до переноса: прерванную установку можно будет удалить.
                FileList.Write(dir, old.Union(files, StringComparer.OrdinalIgnoreCase));
                foreach (var file in files)
                {
                    placed.Add(file);
                    Move(Path.Combine(staging, file), Path.Combine(dir, file));
                    progress(ExtractShare + (MoveShare * placed.Count / files.Count));
                }

                Uninstaller.DeleteFiles(dir, old.Except(files, StringComparer.OrdinalIgnoreCase));
                FileList.Write(dir, files);
                DeleteTree(staging);
                _entries.Register(version, size);
                _entries.Apply(desktopShortcut, autostart);
                progress(1);
            }
            catch (Exception exception)
            {
                TryCleanUp(() => DeleteTree(staging));
                if (fresh)
                {
                    TryCleanUp(() => Undo(placed, existed));
                }

                if (exception is UnauthorizedAccessException)
                {
                    throw new SetupException("Нет доступа к папке. Выберите другую папку.", exception);
                }

                if (exception is InvalidDataException)
                {
                    throw new SetupException("Файл установщика повреждён. Возьмите его заново.", exception);
                }

                throw;
            }
        }

        private void Undo(List<string> placed, bool dirExisted)
        {
            var dir = _target.InstallDir;
            _entries.RemoveAll();
            Uninstaller.DeleteFiles(dir, placed.Concat(new[] { FileList.Name }));
            if (!dirExisted && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
            }
        }

        private static List<string> Extract(Stream payload, string staging, Action<double> progress, out long size)
        {
            using (var archive = new ZipArchive(payload, ZipArchiveMode.Read, true))
            {
                var entries = archive.Entries.Where(entry => entry.Name.Length > 0).ToList();
                var total = Math.Max(1, entries.Sum(entry => entry.Length));
                var files = new List<string>();
                size = 0;
                foreach (var entry in entries)
                {
                    var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    if (!FileList.IsInside(staging, relative))
                    {
                        throw new InvalidDataException("Путь выходит из папки программы: " + relative);
                    }

                    var path = Path.Combine(staging, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var source = entry.Open())
                    using (var target = File.Create(path))
                    {
                        source.CopyTo(target);
                    }

                    files.Add(relative);
                    size += entry.Length;
                    progress((double)size / total);
                }

                return files;
            }
        }

        /// <summary>Файл ещё может держать антивирус или только что закрытая программа.</summary>
        private static void Move(string source, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Delete(target);
                    File.Move(source, target);
                    return;
                }
                catch (Exception exception) when (attempt < MoveAttempts && (exception is IOException || exception is UnauthorizedAccessException))
                {
                    Thread.Sleep(MoveDelay);
                }
            }
        }

        private static void DeleteTree(string dir)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>Уборка не должна скрыть причину, по которой установка не удалась.</summary>
        private static void TryCleanUp(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is SetupException)
            {
            }
        }
    }
}

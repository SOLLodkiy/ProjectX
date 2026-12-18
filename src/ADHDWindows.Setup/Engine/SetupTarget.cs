namespace ADHDWindows.Setup.Engine
{
    /// <summary>Куда ставится программа и где лежат её записи в Windows.</summary>
    public sealed class SetupTarget
    {
        public const string AppName = "ADHDWindows";

        public SetupTarget(string installDir)
        {
            InstallDir = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar);
        }

        public string InstallDir { get; }

        public string AppPath => Path.Combine(InstallDir, "ADHDWindows.exe");

        public string WatchdogPath => Path.Combine(InstallDir, "watchdog", "ADHDWindows.Watchdog.exe");

        public string UninstallerPath => Path.Combine(InstallDir, "Uninstall.exe");

        /// <summary>Сохранение, настройки и журналы.</summary>
        public string UserDir { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);

        /// <summary>Раздел реестра пользователя вместо корня. Нужен только проверкам.</summary>
        public string RegistryRoot { get; set; } = "";

        public string StartMenuDir { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

        public string DesktopDir { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        public static string DefaultDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

        /// <summary>Выбранная папка может быть занята чужими файлами, тогда программа ставится во вложенную.</summary>
        public static string ResolveDir(string chosen)
        {
            var full = Path.GetFullPath(chosen);
            var isRoot = string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase);
            var occupied = Directory.Exists(full) && !FileList.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any();
            return isRoot || occupied ? Path.Combine(full, AppName) : full;
        }

        public string Key(string path) => RegistryRoot.Length == 0 ? path : RegistryRoot + @"\" + path;
    }
}

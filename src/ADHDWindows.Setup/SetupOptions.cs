using System.Reflection;
using ADHDWindows.Setup.Engine;

namespace ADHDWindows.Setup
{
    /// <summary>
    /// Командная строка. Установка: <c>--silent --dir=папка --no-autostart --no-desktop</c>.
    /// Удаление (файл Uninstall.exe): <c>--silent --delete-data</c>.
    /// </summary>
    internal sealed class SetupOptions
    {
        private const string Payload = "payload.zip";

        private readonly string[] _args;

        public SetupOptions(string[] args)
        {
            _args = args;

            // Файл без архива программы — это Uninstall.exe.
            IsUninstall = Assembly.GetExecutingAssembly().GetManifestResourceInfo(Payload) == null;
            if (IsUninstall)
            {
                Dir = Value("--from=") ?? Path.GetDirectoryName(SelfPath)!;
                return;
            }

            var installed = SystemEntries.FindInstalled(RegistryRoot);
            Dir = Value("--dir=") is string chosen ? SetupTarget.ResolveDir(chosen) : installed ?? SetupTarget.DefaultDir;
            IsUpdate = installed != null && FileList.SameDir(installed, Dir);
        }

        public static string SelfPath => Assembly.GetExecutingAssembly().Location;

        public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        public bool IsUninstall { get; }

        public bool IsUpdate { get; }

        public string Dir { get; }

        public bool Silent => Has("--silent");

        public bool DeleteData => Has("--delete-data");

        public bool DesktopShortcut => !Has("--no-desktop");

        public bool Autostart => !Has("--no-autostart");

        /// <summary>Удаление, запущенное из временной папки: программу уже можно стереть целиком.</summary>
        public bool IsRelocated => Value("--from=") != null;

        /// <summary>Процесс, который запустил удаление и держит файл Uninstall.exe.</summary>
        public int? Parent => int.TryParse(Value("--parent="), out var id) ? id : (int?)null;

        /// <summary>Только для проверок: ярлыки, данные и записи реестра идут в отдельное место и не задевают настоящие.</summary>
        private string? CheckRoot => Value("--check-root=");

        private string RegistryRoot => CheckRoot == null ? "" : @"Software\ADHDWindowsSetupCheck";

        public SetupTarget TargetFor(string dir)
        {
            var target = new SetupTarget(dir);
            if (CheckRoot is string root)
            {
                target.RegistryRoot = RegistryRoot;
                target.StartMenuDir = Path.Combine(root, "start-menu");
                target.DesktopDir = Path.Combine(root, "desktop");
                target.UserDir = Path.Combine(root, "user");
            }

            return target;
        }

        public void Install(string dir, bool desktopShortcut, bool autostart, Action<double> progress)
        {
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(Payload)!)
            {
                new Installer(TargetFor(dir)).Run(payload, Version, desktopShortcut, autostart, progress);
            }
        }

        /// <summary>Параметры для копии удаления во временной папке.</summary>
        public string ForRelocated(int parent) => string.Join(
            " ",
            _args.Select(AppControl.Quote).Concat(new[] { AppControl.Quote("--from=" + Dir), "--parent=" + parent }));

        private bool Has(string flag) => _args.Contains(flag, StringComparer.OrdinalIgnoreCase);

        private string? Value(string prefix)
        {
            var argument = _args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return argument == null || argument.Length == prefix.Length ? null : argument.Substring(prefix.Length);
        }
    }
}

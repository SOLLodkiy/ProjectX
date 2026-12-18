using System.Globalization;
using ADHDWindows.Modules.Locks.Sites;
using ADHDWindows.Platform;
using Microsoft.Win32;

namespace ADHDWindows.Setup.Engine
{
    /// <summary>Записи программы в Windows: список приложений, ярлыки, автозапуск и мост браузеров.</summary>
    public sealed class SystemEntries
    {
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + SetupTarget.AppName;
        private const string LocationValue = "InstallLocation";
        private const string ShortcutFile = SetupTarget.AppName + ".lnk";

        private readonly SetupTarget _target;

        public SystemEntries(SetupTarget target)
        {
            _target = target;
            Autostart = new Autostart(target.AppPath, target.Key(Autostart.WindowsRoot));
        }

        public Autostart Autostart { get; }

        public bool HasDesktopShortcut => File.Exists(DesktopShortcut);

        private string DesktopShortcut => Path.Combine(_target.DesktopDir, ShortcutFile);

        private string StartMenuShortcut => Path.Combine(_target.StartMenuDir, ShortcutFile);

        /// <summary>Папка уже установленной программы или null.</summary>
        public static string? FindInstalled(string registryRoot = "")
        {
            var key = registryRoot.Length == 0 ? UninstallKey : registryRoot + @"\" + UninstallKey;
            using (var uninstall = Registry.CurrentUser.OpenSubKey(key))
            {
                return uninstall?.GetValue(LocationValue) is string dir && FileList.Exists(dir) ? dir : null;
            }
        }

        public void Register(string version, long sizeBytes)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(_target.Key(UninstallKey)))
            {
                key.SetValue("DisplayName", SetupTarget.AppName);
                key.SetValue("DisplayVersion", version);
                key.SetValue("Publisher", SetupTarget.AppName);
                key.SetValue("DisplayIcon", _target.AppPath);
                key.SetValue(LocationValue, _target.InstallDir);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                key.SetValue("UninstallString", "\"" + _target.UninstallerPath + "\"");
                key.SetValue("QuietUninstallString", "\"" + _target.UninstallerPath + "\" --silent");
                key.SetValue("EstimatedSize", (int)(sizeBytes / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        public void Apply(bool desktopShortcut, bool autostart)
        {
            Shortcut.Create(StartMenuShortcut, _target.AppPath, _target.InstallDir);
            if (desktopShortcut)
            {
                Shortcut.Create(DesktopShortcut, _target.AppPath, _target.InstallDir);
            }
            else
            {
                DeleteShortcut(DesktopShortcut);
            }

            if (autostart)
            {
                Autostart.Enable();
            }
            else
            {
                Autostart.Disable();
            }
        }

        /// <summary>Стирает записи моста, чтобы браузер не запускал его снова. Программа вернёт их при следующем запуске.</summary>
        public void RemoveNativeHosts()
        {
            foreach (var parent in NativeHostKeys.Chromium.Concat(new[] { NativeHostKeys.Firefox }))
            {
                var path = _target.Key(parent + @"\" + NativeHostKeys.Name);
                if (Points(path, null, manifest => manifest.StartsWith(FileList.WithSlash(_target.InstallDir), StringComparison.OrdinalIgnoreCase)))
                {
                    Registry.CurrentUser.DeleteSubKeyTree(path, false);
                }
            }
        }

        public void RemoveAll()
        {
            RemoveNativeHosts();
            Autostart.Disable();
            DeleteShortcut(DesktopShortcut);
            DeleteShortcut(StartMenuShortcut);
            var uninstall = _target.Key(UninstallKey);
            if (Points(uninstall, LocationValue, dir => FileList.SameDir(dir, _target.InstallDir)))
            {
                Registry.CurrentUser.DeleteSubKeyTree(uninstall, false);
            }
        }

        /// <summary>Запись может принадлежать другой копии программы, например собранной из исходников. Её трогать нельзя.</summary>
        private static bool Points(string path, string? value, Func<string, bool> isOurs)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(path))
            {
                return key?.GetValue(value) is string text && isOurs(text);
            }
        }

        private void DeleteShortcut(string path)
        {
            if (File.Exists(path) && string.Equals(Shortcut.Target(path), _target.AppPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
            }
        }
    }
}

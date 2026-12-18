using System.IO.Compression;
using ADHDWindows.Core.Safety;
using ADHDWindows.Platform;
using ADHDWindows.Setup.Engine;
using Microsoft.Win32;

namespace ADHDWindows.Tests;

/// <summary>Установка и удаление на маленьком архиве. Записи реестра идут в отдельный раздел, ярлыки — во временную папку.</summary>
public sealed class SetupTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _registry = $@"Software\ADHDWindowsTests\{Guid.NewGuid():N}";

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_registry, throwOnMissingSubKey: false);
        using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\ADHDWindowsTests"))
        {
            if (parent is { SubKeyCount: 0 })
            {
                Registry.CurrentUser.DeleteSubKey(@"Software\ADHDWindowsTests", throwOnMissingSubKey: false);
            }
        }

        _temp.Dispose();
    }

    [Fact]
    public void Quit_signal_has_the_same_name_in_the_app_and_the_installer()
    {
        var dir = _temp.Combine("Моя папка");

        Assert.Equal(ScopedName.Quit(dir), AppControl.QuitSignal(dir));
        Assert.Equal(ScopedName.Quit(dir + @"\"), AppControl.QuitSignal(dir));
    }

    [Fact]
    public void Install_and_uninstall_leave_nothing_behind()
    {
        var target = Target("app");
        Install(target, ("ADHDWindows.exe", "1"), ("Uninstall.exe", "1"), ("data/prices.json", "{}"));

        Assert.Equal("{}", File.ReadAllText(_temp.Combine("app", "data", "prices.json")));
        Assert.True(File.Exists(_temp.Combine("desktop", "ADHDWindows.lnk")));
        Assert.Equal(target.AppPath, Shortcut.Target(_temp.Combine("start", "ADHDWindows.lnk")), ignoreCase: true);
        Assert.True(new SystemEntries(target).Autostart.IsEnabled);
        Assert.Equal(target.InstallDir, SystemEntries.FindInstalled(_registry));

        Assert.Empty(new Uninstaller(target).Run(false, _ => { }));

        Assert.False(Directory.Exists(target.InstallDir));
        Assert.False(File.Exists(_temp.Combine("desktop", "ADHDWindows.lnk")));
        Assert.False(File.Exists(_temp.Combine("start", "ADHDWindows.lnk")));
        Assert.False(new SystemEntries(target).Autostart.IsEnabled);
        Assert.Null(SystemEntries.FindInstalled(_registry));
    }

    [Fact]
    public void Update_removes_old_files_and_keeps_files_of_the_user()
    {
        var target = Target("app");
        Install(target, ("ADHDWindows.exe", "1"), ("modules/Old/Old.dll", "1"));
        Directory.CreateDirectory(_temp.Combine("app", "modules", "Mine"));
        File.WriteAllText(_temp.Combine("app", "modules", "Mine", "Mine.dll"), "mine");

        Install(target, ("ADHDWindows.exe", "2"));

        Assert.Equal("2", File.ReadAllText(target.AppPath));
        Assert.False(Directory.Exists(_temp.Combine("app", "modules", "Old")));
        Assert.Equal(["modules"], new Uninstaller(target).Run(false, _ => { }).Select(Path.GetFileName));
        Assert.Equal("mine", File.ReadAllText(_temp.Combine("app", "modules", "Mine", "Mine.dll")));
    }

    [Fact]
    public void Saves_are_deleted_only_on_request()
    {
        var target = Target("app");
        var save = Path.Combine(target.UserDir, "save.json");
        Directory.CreateDirectory(target.UserDir);
        File.WriteAllText(save, "{}");

        Install(target, ("ADHDWindows.exe", "1"));
        new Uninstaller(target).Run(false, _ => { });
        Assert.True(File.Exists(save));

        Install(target, ("ADHDWindows.exe", "1"));
        new Uninstaller(target).Run(true, _ => { });
        Assert.False(Directory.Exists(target.UserDir));
    }

    [Fact]
    public void Broken_archive_does_not_touch_the_installed_version()
    {
        var target = Target("app");
        Install(target, ("ADHDWindows.exe", "1"));

        using (var broken = new MemoryStream([1, 2, 3, 4]))
        {
            Assert.Throws<SetupException>(() => new Installer(target).Run(broken, "2.0.0", true, true, _ => { }));
        }

        Assert.Throws<SetupException>(() => Install(target, ("ADHDWindows.exe", "2"), ("../evil.txt", "x")));
        Assert.Equal("1", File.ReadAllText(target.AppPath));
        Assert.False(File.Exists(_temp.Combine("evil.txt")));
        Assert.False(File.Exists(_temp.Combine("app", "evil.txt")));
    }

    [Fact]
    public void Failed_first_install_is_rolled_back()
    {
        var target = Target("app");

        Assert.Throws<SetupException>(() => Install(target, ("ADHDWindows.exe", "1"), ("../evil.txt", "x")));

        Assert.False(Directory.Exists(target.InstallDir));
        Assert.Null(SystemEntries.FindInstalled(_registry));
    }

    [Fact]
    public void Foreign_folders_and_entries_are_not_touched()
    {
        Directory.CreateDirectory(_temp.Combine("docs"));
        File.WriteAllText(_temp.Combine("docs", "diploma.txt"), "важное");
        Assert.Throws<SetupException>(() => Install(Target("docs"), ("ADHDWindows.exe", "1")));
        Assert.Throws<SetupException>(() => new Uninstaller(Target("docs")).Run(true, _ => { }));
        Assert.Equal(_temp.Combine("docs", "ADHDWindows"), SetupTarget.ResolveDir(_temp.Combine("docs")));
        Assert.Equal("важное", File.ReadAllText(_temp.Combine("docs", "diploma.txt")));

        // Автозапуск и мост другой копии, например собранной из исходников, остаются.
        var target = Target("app");
        Install(target, ("ADHDWindows.exe", "1"));
        var other = new Autostart(@"D:\other\ADHDWindows.exe", target.Key(Autostart.WindowsRoot));
        other.Enable();
        var bridge = target.Key(@"Software\Google\Chrome\NativeMessagingHosts\com.adhdwindows.bridge");
        using (var key = Registry.CurrentUser.CreateSubKey(bridge))
        {
            key.SetValue(null, @"D:\other\browser-host\bridge.json");
        }

        new Uninstaller(target).Run(false, _ => { });
        Assert.True(other.IsEnabled);
        using var left = Registry.CurrentUser.OpenSubKey(bridge);
        Assert.NotNull(left);
    }

    [Fact]
    public void Second_copy_in_another_folder_is_refused()
    {
        Install(Target("app"), ("ADHDWindows.exe", "1"));

        Assert.Throws<SetupException>(() => Install(Target("second"), ("ADHDWindows.exe", "1")));
        Assert.False(Directory.Exists(_temp.Combine("second")));
    }

    [Fact]
    public void Autostart_disabled_in_the_task_manager_is_seen_as_off()
    {
        var root = $@"{_registry}\{Autostart.WindowsRoot}";
        var autostart = new Autostart(@"C:\app\ADHDWindows.exe", root);
        autostart.Enable();
        Assert.True(autostart.IsEnabled);

        using (var approved = Registry.CurrentUser.CreateSubKey($@"{root}\Explorer\StartupApproved\Run"))
        {
            approved.SetValue(Autostart.ValueName, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        }

        Assert.False(autostart.IsEnabled);
        autostart.Enable();
        Assert.True(autostart.IsEnabled);
        autostart.Disable();
        Assert.False(autostart.IsEnabled);
    }

    private static void Install(SetupTarget target, params (string Path, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
        }

        stream.Position = 0;
        new Installer(target).Run(stream, "1.0.0", desktopShortcut: true, autostart: true, _ => { });
    }

    private SetupTarget Target(string folder) => new(_temp.Combine(folder))
    {
        RegistryRoot = _registry,
        StartMenuDir = _temp.Combine("start"),
        DesktopDir = _temp.Combine("desktop"),
        UserDir = _temp.Combine("user"),
    };
}

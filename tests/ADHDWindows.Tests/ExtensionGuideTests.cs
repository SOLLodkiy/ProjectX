using System.Windows;
using System.Windows.Controls.Primitives;
using ADHDWindows.App.Design;
using ADHDWindows.App.Locks;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Locks;

namespace ADHDWindows.Tests;

public class ExtensionGuideTests
{
    [Fact]
    public void Guide_copies_the_address_first_and_then_the_folder_of_the_browser() => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var root = RepositoryRoot.Find();
        var data = new GameData(Path.Combine(root, "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");

        foreach (var (browser, page, file) in new[]
        {
            ("chrome", "chrome://extensions", @"D:\ext\chromium"),
            ("firefox", "about:debugging#/runtime/this-firefox", @"D:\ext\firefox\manifest.json"),
        })
        {
            var copied = new List<string>();
            var guide = new ExtensionGuideWindow(
                texts, new ExtensionSetupStarted(browser, browser, page, ExtensionProblemKind.Missing), @"D:\ext", copied.Add);
            Assert.Equal([page], copied);

            foreach (var button in Buttons((DependencyObject)guide.Content).SkipLast(1))
            {
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }

            Assert.Equal([page, page, file], copied);
            guide.ShowConnected();
            guide.Close();
        }

        Assert.Empty(log.Errors);
    });

    private static IEnumerable<PixelButton> Buttons(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
            .SelectMany(child => child is PixelButton button ? [button] : Buttons(child));
}

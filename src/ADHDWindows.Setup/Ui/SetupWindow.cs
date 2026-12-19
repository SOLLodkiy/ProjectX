using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ADHDWindows.App.Design;
using ADHDWindows.Setup.Engine;

namespace ADHDWindows.Setup.Ui
{
    /// <summary>
    /// Окно установки и удаления. Всё рисуется на одном пиксельном холсте, а поверх лежат прозрачные настоящие кнопки:
    /// поэтому работают клавиатура и экранный диктор.
    /// </summary>
    internal sealed class SetupWindow : Window
    {
        private const int ArtWidth = 320;
        private const int ArtHeight = 226;
        private const int ArtScale = 2;
        private const int Side = 12;
        private const int TextWidth = ArtWidth - (2 * Side);
        private const int BannerTop = 24;
        private const int BannerHeight = 92;
        private const int BodyTop = BannerTop + BannerHeight + 8;
        private const int ButtonTop = ArtHeight - 28;
        private const int ButtonHeight = 19;
        private const uint NoSizeNoOrderNoActivate = 0x0001 | 0x0004 | 0x0010;

        private static readonly ControlTemplate Transparent = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border Background='Transparent'/></ControlTemplate>");

        private readonly SetupOptions _options;
        private readonly PixelSurface _surface = new PixelSurface(ArtWidth, ArtHeight);
        private readonly WriteableBitmap _bitmap = new WriteableBitmap(ArtWidth, ArtHeight, 96, 96, PixelFormats.Bgra32, null);
        private readonly Banner _banner = new Banner(Side - 4, BannerTop, ArtWidth - (2 * Side) + 8, BannerHeight);
        private readonly Canvas _controls = new Canvas();
        private readonly List<Action> _drawers = new List<Action>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly ScaleTransform _scale = new ScaleTransform();
        private readonly MonitorDrag _drag;
        private double _artPixel;
        private TimeSpan _last;
        private string _dir;
        private bool _autostart = true;
        private bool _desktop = true;
        private bool _deleteData;
        private bool _busy;
        private double _progress;
        private double _shownProgress;
        private Action<double>? _onProgress;

        public SetupWindow(SetupOptions options)
        {
            _options = options;
            _dir = options.Dir;
            Title = options.IsUninstall ? "Удаление ADHDWindows" : "Установка ADHDWindows";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanMinimize;
            UseLayoutRounding = true;

            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _drag = new MonitorDrag(this, () => ApplyDpi(VisualTreeHelper.GetDpi(this).DpiScaleX));
            ApplyDpi(VisualTreeHelper.GetDpi(this).DpiScaleX);
            SourceInitialized += (_, _) =>
            {
                ApplyDpi(VisualTreeHelper.GetDpi(this).DpiScaleX);
                MoveToTestScreen();
            };

            var image = new Image { Source = _bitmap, Width = ArtWidth, Height = ArtHeight, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            var root = new Grid { LayoutTransform = _scale, Width = ArtWidth, Height = ArtHeight };
            root.Children.Add(image);
            root.Children.Add(_controls);
            Content = root;

            MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed && e.GetPosition(root).Y < BannerTop)
                {
                    _drag.Drag();
                }
            };
            Closing += (_, e) => e.Cancel = _busy;

            if (options.IsUninstall)
            {
                ShowUninstall();
            }
            else
            {
                ReadInstalled();
                ShowWelcome();
            }

            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            timer.Tick += (_, _) => Render();
            timer.Start();
            Closed += (_, _) => timer.Stop();
            Render();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplyDpi(newDpi.DpiScaleX);
        }

        /// <summary>Пиксель арта всегда равен целому числу пикселей экрана.</summary>
        private void ApplyDpi(double dpi)
        {
            if (!_drag.Dragging)
            {
                _artPixel = Math.Max(1, Math.Round(ArtScale * dpi, MidpointRounding.AwayFromZero));
            }

            var unit = _artPixel / dpi;
            _scale.ScaleX = _scale.ScaleY = unit;
            Width = ArtWidth * unit;
            Height = ArtHeight * unit;
        }

        /// <summary>Автопроверки открывают окна на отдельном мониторе: переменная та же, что у программы.</summary>
        private void MoveToTestScreen()
        {
            var point = (Environment.GetEnvironmentVariable("ADHDWINDOWS_TEST_SCREEN") ?? "").Split(',');
            if (point.Length == 2
                && int.TryParse(point[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
                && int.TryParse(point[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
            {
                var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(x, y)).WorkingArea;
                SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, area.Left + 48, area.Top + 48, 0, 0, NoSizeNoOrderNoActivate);
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        /// <summary>При обновлении галочки показывают, как программа настроена сейчас.</summary>
        private void ReadInstalled()
        {
            if (_options.IsUpdate)
            {
                var entries = new SystemEntries(_options.TargetFor(_dir));
                _autostart = entries.Autostart.IsEnabled;
                _desktop = entries.HasDesktopShortcut;
            }
        }

        private void ShowWelcome()
        {
            Clear();
            _banner.Rain = 5;
            AddClose();
            AddText("Клики, видео и задания приносят монетки, а монетки открывают программы, игры и сайты.", BodyTop, "text");

            const int top = BodyTop + 29;
            const int browse = 52;
            _drawers.Add(() =>
            {
                _surface.Frame("inset", Side, top, TextWidth - browse - 3, ButtonHeight);
                _surface.Text(PixelArt.Body, PixelArt.Body.Shorten(_dir, TextWidth - browse - 15), Side + 6, top + 3, "mist");
            });
            if (!_options.IsUpdate)
            {
                AddButton("Обзор", ArtWidth - Side - browse, top, browse, "button", Browse);
            }

            AddCheck("Запускать вместе с Windows", top + 24, () => _autostart, value => _autostart = value);
            AddCheck("Ярлык на рабочем столе", top + 38, () => _desktop, value => _desktop = value);
            AddButton(_options.IsUpdate ? "Обновить" : "Установить", ArtWidth - Side - 84, ButtonTop, 84, "button_primary", Install, isDefault: true);
        }

        private void ShowUninstall()
        {
            Clear();
            _banner.Heap = 1;
            AddClose();
            AddText("Удалить ADHDWindows?", BodyTop, "gold");
            AddText("Программа закроется, всё заблокированное откроется, а настройки Windows станут прежними.", BodyTop + 14, "text");
            AddCheck("Удалить сохранение и статистику навсегда", BodyTop + 44, () => _deleteData, value => _deleteData = value);
            AddButton("Удалить", ArtWidth - Side - 70, ButtonTop, 70, "button_danger", Uninstall);
            AddButton("Отмена", ArtWidth - Side - 70 - 64, ButtonTop, 60, "button", Close, isDefault: true, isCancel: true);
        }

        private void ShowProgress(string text)
        {
            Clear();
            _busy = true;
            _progress = _shownProgress = 0;
            _banner.Rain = 0;
            AddText(text, BodyTop + 6, "text");
            _drawers.Add(() => DrawProgress(BodyTop + 26));
        }

        private void ShowInstalled()
        {
            Clear();
            _banner.Rain = 6;
            AddClose();
            AddText("Готово! Программа установлена.", BodyTop, "green");
            AddText(
                "После запуска платные программы, игры и сайты закроются, пока вы их не купите. Выйти можно через значок в трее. Срочно снять всё: Ctrl+Alt+Shift+Q.",
                BodyTop + 14,
                "text");
            AddButton("Запустить", ArtWidth - Side - 78, ButtonTop, 78, "button_primary", Launch, isDefault: true);
            AddButton("Закрыть", ArtWidth - Side - 78 - 66, ButtonTop, 62, "button", Close, isCancel: true);
        }

        private void ShowUninstalled(IReadOnlyList<string> left)
        {
            Clear();
            AddClose();
            AddText("Программа удалена.", BodyTop, "green");
            var text = "Расширение удалите сами на странице расширений браузера.";
            if (!_deleteData)
            {
                text += "\nСохранение осталось и подхватится при новой установке.";
            }

            if (left.Count > 0)
            {
                text += "\nВ папке программы остались ваши файлы.";
            }

            AddText(text, BodyTop + 14, "text");
            AddButton("Закрыть", ArtWidth - Side - 62, ButtonTop, 62, "button_primary", Close, isDefault: true, isCancel: true);
        }

        private void ShowError(Exception error, Action back)
        {
            Clear();
            _banner.Rain = 0;
            AddClose();
            AddText("Не получилось", BodyTop, "red");
            AddText(error.Message, BodyTop + 14, "text");
            AddButton("Назад", ArtWidth - Side - 60, ButtonTop, 60, "button_primary", back, isDefault: true);
        }

        private void Browse()
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Куда установить ADHDWindows" })
            {
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _dir = SetupTarget.ResolveDir(dialog.SelectedPath);
                }
            }
        }

        private void Install()
        {
            ShowProgress(_options.IsUpdate ? "Обновляю программу…" : "Устанавливаю программу…");
            _banner.Fountain = 9;
            Work(
                () =>
                {
                    _options.Install(_dir, _desktop, _autostart, value => _progress = value);
                    return 0;
                },
                _ => ShowInstalled(),
                ShowWelcome,
                value => _banner.Heap = value);
        }

        private void Uninstall()
        {
            ShowProgress("Закрываю программу и возвращаю настройки Windows…");
            Work(
                () => new Uninstaller(_options.TargetFor(_dir)).Run(_deleteData, value => _progress = value),
                ShowUninstalled,
                ShowUninstall,
                value => _banner.Heap = 1 - value);
        }

        private async void Work<T>(Func<T> work, Action<T> done, Action back, Action<double> heap)
        {
            _onProgress = heap;
            T result;
            try
            {
                result = await Task.Run(work);

                // Полоса успевает дойти до конца.
                while (_shownProgress < 0.995)
                {
                    await Task.Delay(30);
                }
            }
            catch (Exception error)
            {
                SetupLog.Write(error);
                _busy = false;
                _onProgress = null;
                _banner.Fountain = 0;
                ShowError(error, back);
                return;
            }

            _busy = false;
            _onProgress = null;
            _banner.Fountain = 0;
            done(result);
        }

        private void Launch()
        {
            try
            {
                Process.Start(new ProcessStartInfo(_options.TargetFor(_dir).AppPath) { UseShellExecute = true })?.Dispose();
                Close();
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception || error is FileNotFoundException)
            {
                SetupLog.Write(error);
                ShowError(error, ShowInstalled);
            }
        }

        private void Clear()
        {
            _drawers.Clear();
            _controls.Children.Clear();
        }

        private void AddText(string text, int top, string color)
        {
            var lines = PixelArt.Body.Wrap(text, TextWidth);
            _drawers.Add(() =>
            {
                for (var index = 0; index < lines.Count; index++)
                {
                    _surface.Text(PixelArt.Body, lines[index], Side, top + (index * PixelArt.Body.LineHeight), color);
                }
            });

            // Текст на холсте не виден экранному диктору, поэтому он повторяется прозрачной подписью.
            var label = new TextBlock { Text = text, Opacity = 0, IsHitTestVisible = false };
            Place(label, Side, top, TextWidth, lines.Count * PixelArt.Body.LineHeight);
        }

        private void AddButton(string text, int left, int top, int width, string sprite, Action click, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button { IsDefault = isDefault, IsCancel = isCancel };
            Prepare(button, text);
            button.Click += (_, _) => click();
            Place(button, left, top, width, ButtonHeight);
            _drawers.Add(() =>
            {
                var state = button.IsPressed ? "_down" : button.IsMouseOver || button.IsKeyboardFocused ? "_hover" : "";
                _surface.Frame(sprite + state, left, top, width, ButtonHeight);
                _surface.Text(
                    PixelArt.Body,
                    text,
                    left + ((width - PixelArt.Body.Measure(text)) / 2),
                    top + (button.IsPressed ? 4 : 3),
                    sprite == "button_primary" ? "ink" : "text");
            });
        }

        private void AddCheck(string text, int top, Func<bool> get, Action<bool> set)
        {
            var check = new CheckBox { IsChecked = get() };
            Prepare(check, text);
            check.Click += (_, _) => set(check.IsChecked == true);
            Place(check, Side, top, TextWidth, 13);
            _drawers.Add(() =>
            {
                _surface.Frame("inset", Side, top, 13, 13);
                if (check.IsChecked == true)
                {
                    _surface.Draw("check", Side - 1, top - 2);
                }

                _surface.Text(PixelArt.Body, text, Side + 18, top, check.IsMouseOver || check.IsKeyboardFocused ? "gold" : "text");
            });
        }

        private void AddClose()
        {
            var close = new Button { IsTabStop = false };
            Prepare(close, "Закрыть");
            close.Click += (_, _) => Close();
            Place(close, ArtWidth - 22, 5, 16, 16);
            _drawers.Add(() => _surface.Draw("close", ArtWidth - 18, close.IsPressed ? 9 : 8));
        }

        private static void Prepare(ButtonBase control, string name)
        {
            control.Template = Transparent;
            control.FocusVisualStyle = null;
            control.Cursor = Cursors.Hand;
            AutomationProperties.SetName(control, name);
        }

        private void Place(FrameworkElement element, int left, int top, int width, int height)
        {
            element.Width = width;
            element.Height = height;
            Canvas.SetLeft(element, left);
            Canvas.SetTop(element, top);
            _controls.Children.Add(element);
        }

        private void DrawProgress(int top)
        {
            const int height = 17;
            _surface.Frame("inset", Side, top, TextWidth, height);
            var inner = TextWidth - 6;
            var filled = (int)Math.Round(inner * _shownProgress);
            var shine = (int)(_clock.Elapsed.TotalSeconds * 120 % (inner + 60)) - 30;
            for (var y = 0; y < height - 6; y++)
            {
                for (var x = 0; x < filled; x++)
                {
                    var color = y == 0 ? "text" : y < 4 ? "gold" : y < height - 8 ? "amber" : "bronze";

                    // Косая насечка и блик, который бежит по полосе.
                    var lit = (x + y) % 12 < 2 && y > 0 && y < height - 8;
                    _surface.Set(Side + 3 + x, top + 3 + y, PixelArt.Color(Math.Abs(x + y - shine) < 5 ? "text" : lit ? "gold" : color));
                }
            }

            var percent = ((int)Math.Round(_shownProgress * 100)).ToString(CultureInfo.InvariantCulture) + "%";
            _surface.Text(PixelArt.Title, percent, (ArtWidth - PixelArt.Title.Measure(percent)) / 2, top + height + 6, "gold");
        }

        private void Render()
        {
            var now = _clock.Elapsed;
            var seconds = Math.Min(0.1, (now - _last).TotalSeconds);
            _last = now;
            _shownProgress += (_progress - _shownProgress) * Math.Min(1, seconds * 9);
            _onProgress?.Invoke(_shownProgress);
            _banner.Advance(seconds);

            _surface.Fill(0, 0, ArtWidth, ArtHeight, PixelArt.Color("ink"));
            _surface.Frame("window", 0, 0, ArtWidth, ArtHeight);
            _surface.Frame("title_bar", 4, 4, ArtWidth - 8, 18);
            _surface.Draw("app_icon", 7, 4);
            _surface.Text(PixelArt.Title, _options.IsUninstall ? "УДАЛЕНИЕ" : _options.IsUpdate ? "ОБНОВЛЕНИЕ" : "УСТАНОВКА", 27, 9, "text");
            _surface.Frame("inset", Side - 6, BannerTop - 2, ArtWidth - (2 * Side) + 12, BannerHeight + 4);
            _banner.Draw(_surface);
            foreach (var draw in _drawers.ToArray())
            {
                draw();
            }

            _bitmap.WritePixels(new Int32Rect(0, 0, ArtWidth, ArtHeight), _surface.Pixels, ArtWidth * 4, 0);
        }
    }
}

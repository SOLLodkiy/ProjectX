using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ADHDWindows.App.Design;
using ADHDWindows.App.Hud;
using ADHDWindows.App.Quests;
using ADHDWindows.Core.Quests;
using ADHDWindows.App.Shop;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Prestige;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Modules.Upgrades;

namespace ADHDWindows.Tests;

/// <summary>
/// Отрисовывает компоненты настоящим WPF при заданном масштабе монитора и проверяет чёткость:
/// только цвета палитры и равные квадраты вместо пикселей арта.
/// </summary>
public class PixelRenderTests
{
    /// <summary>Если переменная задана, снимки сохраняются в эту папку для просмотра глазами.</summary>
    private const string SnapshotVariable = "ADHDWINDOWS_SNAPSHOTS";

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.25, 3)]
    [InlineData(1.5, 3)]
    [InlineData(2.0, 4)]
    public void Showcase_stays_on_the_pixel_grid(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var content = new ShowcaseContent();
        for (var tab = 0; tab < content.TabCount; tab++)
        {
            content.SelectTab(tab);
            var frame = new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content };
            AssertCrisp(frame, dpiScale, devicePixels, $"showcase-{tab}");
            frame.Child = null;
        }
    });

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.5, 3)]
    public void Centered_content_stays_on_the_pixel_grid(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        // Нечётная разница размеров ставит содержимое на половину пикселя арта.
        var button = new PixelButton
        {
            Content = "Купить",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var host = new Grid { Width = 101, Height = 51, Children = { button } };
        AssertCrisp(new PixelFrame { Sprite = "panel", Child = host }, dpiScale, devicePixels, "centered");
    });

    [Theory]
    [InlineData(ToastKind.Info)]
    [InlineData(ToastKind.Reward)]
    [InlineData(ToastKind.Success)]
    [InlineData(ToastKind.Danger)]
    public void Toasts_stay_on_the_pixel_grid(ToastKind kind) => WpfThread.Run(() =>
    {
        var card = new ToastCard(kind, "Задание выполнено", "Вы получили 150 монеток, поздравляем!", "coin");
        AssertCrisp(card, 1.5, 3, $"toast-{kind}");
    });

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.25, 3)]
    [InlineData(1.5, 3)]
    public void Hud_stays_on_the_pixel_grid(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var bar = new HudBar();
        bar.ShowBalance(123_456_789);
        AssertCrisp(bar, dpiScale, devicePixels, "hud-bar");

        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), new RecordingLog());
        data.Load();
        var texts = new TextCatalog(data, "ru", new RecordingLog());
        texts.Use("ru");
        var panel = new HudPanel(texts);
        panel.Show(123_456_789, 1250, "Сильная гравитация", null);
        panel.Shop.IsEnabled = panel.Logs.IsEnabled = panel.Quests.IsEnabled = panel.Progress.IsEnabled = true;
        AssertCrisp(panel, dpiScale, devicePixels, "hud-panel");
    });

    [Fact]
    public void Hud_counter_rolls_to_the_exact_balance()
    {
        foreach (var (from, to) in new (long, long)[] { (10, 11), (0, 1_000), (5_000, 20), (0, long.MaxValue) })
        {
            var shown = from;
            for (var left = 8; left > 0; left--)
            {
                var next = HudBar.Next(shown, to, left);
                Assert.InRange(next, Math.Min(shown, to), Math.Max(shown, to));
                shown = next;
            }

            Assert.Equal(to, shown);
        }
    }

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.5, 3)]
    public void Shop_stays_on_the_pixel_grid(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var bus = new EventBus(log);
        var store = new MemoryStore();
        var economy = new CoinEconomy(store, bus, TimeProvider.System);
        var shop = new UpgradeShop(UpgradeCatalog.Load(data, log), economy, bus, store, TimeProvider.System, log);
        long Price(string id) => shop.Snapshot().SelectMany(branch => branch.Offers).Single(offer => offer.Upgrade.Id == id).NextPrice!.Value;
        economy.Earn("developer", Price("clicks.left.plus"));
        shop.Buy("clicks.left.plus");
        economy.Earn("developer", Price("clicks.right") - 1);

        var window = new ShopWindow(texts, _ => { });
        window.Update(shop.Snapshot(), economy.Balance);

        // До ПКМ не хватает одной монетки, «Тяжёлая рука» закрыта требованием.
        Assert.False(window.Rows["clicks.left.plus"].Buy.IsEnabled);
        Assert.False(window.Rows["clicks.right"].Buy.IsEnabled);
        Assert.False(window.Rows["clicks.power"].Buy.IsEnabled);
        economy.Earn("developer", Price("clicks.left.plus"));
        window.ShowBalance(economy.Balance);
        Assert.True(window.Rows["clicks.left.plus"].Buy.IsEnabled);
        Assert.True(window.Rows["clicks.right"].Buy.IsEnabled);
        Assert.False(window.Rows["clicks.power"].Buy.IsEnabled);

        // Звёзды платят только за свою ветку, а кнопка престижа ждёт порога.
        shop.SetStars(2);
        window.Update(shop.Snapshot(), economy.Balance, shop.FreeStars);
        Assert.True(window.Rows["stars.start"].Buy.IsEnabled);
        Assert.False(window.Rows["stars.bonus"].Buy.IsEnabled);
        window.ShowPrestige(new PrestigeStatus(0, 99_999, 100_000, 0, 0, 0));
        Assert.False(window.Prestige.Button.IsEnabled);
        window.ShowPrestige(new PrestigeStatus(1, 250_000, 200_000, 5, 25, 7));
        Assert.True(window.Prestige.Button.IsEnabled);

        var content = (UIElement)window.Content;
        window.Content = null;
        for (var branch = 0; branch < window.BranchCount; branch++)
        {
            window.SelectBranch(branch);
            var frame = new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content };
            AssertCrisp(frame, dpiScale, devicePixels, $"shop-{branch}");
            frame.Child = null;
        }

        window.Close();
    });

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.5, 3)]
    public void Stats_window_stays_on_the_pixel_grid(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var clock = new ManualClock();
        var recorder = new ADHDWindows.Modules.Stats.StatsRecorder(new MemoryStore(), clock);
        var when = clock.GetUtcNow();
        recorder.OnEarned(new CoinsEarned("click", 1234, 1234));
        recorder.OnEarned(new CoinsEarned("video", 400, 1634));
        recorder.OnClick(new ADHDWindows.Core.Input.ClickCounted(ADHDWindows.Core.Input.MouseButton.Left, TimeSpan.Zero));
        recorder.OnMedia(new ADHDWindows.Core.Media.MediaTimeCounted("video", "youtube.com", 4000));
        recorder.OnCollection(new ADHDWindows.Core.Locks.CollectionChanged(
            [new ADHDWindows.Core.Locks.CollectionItem("site:youtube.com", "YouTube", ADHDWindows.Core.Locks.LockKind.Site, 800, when)],
            [new ADHDWindows.Core.Locks.CollectionCatalog(ADHDWindows.Core.Locks.LockKind.Site, 10, 1)]));
        recorder.OnUpgrade(new UpgradePurchased("clicks.left.plus", "Крепкий палец", 1, 60, when), "Улучшение «Крепкий палец»");
        recorder.OnCounter(new ADHDWindows.Core.Stats.StatCounted("quests.completed.easy", 2));
        clock.Advance(TimeSpan.FromDays(1));
        recorder.OnEarned(new CoinsEarned("click", 300, 1934));

        var window = new ADHDWindows.App.Stats.StatsWindow(texts, () => { }, () => { });
        window.Update(recorder.Snapshot(1934));

        // Счётчики окна совпадают со статистикой, разблокированное — с датой и ценой.
        Assert.Contains("1934", window.TextsOf("summary"));
        Assert.Contains($"1634 ({when.ToLocalTime():dd.MM.yyyy})", window.TextsOf("summary"));
        Assert.Contains("1 ч 6 мин", window.TextsOf("summary"));
        Assert.Contains($"{when.ToLocalTime():dd.MM.yyyy} — 800", window.TextsOf("collection"));
        Assert.Contains("Открыто 10% каталога", window.TextsOf("collection"));
        Assert.Contains("2", window.TextsOf("quests"));
        Assert.Equal(ADHDWindows.App.Stats.StatsWindow.DayCount, window.ChartValues.Count);
        Assert.Equal([1634L, 300L], window.ChartValues.TakeLast(2));
        window.ShowWeeks(true);
        Assert.Equal(ADHDWindows.App.Stats.StatsWindow.WeekCount, window.ChartValues.Count);
        Assert.Equal(1934, window.ChartValues.Sum());
        window.ShowWeeks(false);

        var content = (UIElement)window.Content;
        window.Content = null;
        for (var tab = 0; tab < window.TabCount; tab++)
        {
            window.SelectTab(tab);
            var frame = new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content };
            AssertCrisp(frame, dpiScale, devicePixels, $"stats-{tab}");
            frame.Child = null;
        }

        window.Close();
    });

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.5, 3)]
    public void Progress_window_and_day_summary_stay_on_the_pixel_grid(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var bus = new EventBus(log);
        var clock = new LocalClock();
        var economy = new CoinEconomy(new MemoryStore(), bus, clock);
        var tracker = new ADHDWindows.Modules.Progress.ProgressTracker(
            ADHDWindows.Modules.Progress.ProgressCatalog.Load(data, log), economy, bus, new MemoryStore(), new MemoryStore(), clock, new Random(3), log);
        bus.Subscribe<CoinsEarned>(tracker.OnEarned);
        tracker.Start();
        for (var index = 0; index < 1200; index++)
        {
            tracker.OnClick(new ADHDWindows.Core.Input.ClickCounted(ADHDWindows.Core.Input.MouseButton.Left, TimeSpan.FromSeconds(index)));
        }

        tracker.OnMedia(new ADHDWindows.Core.Media.MediaTimeCounted("video", "youtube.com", 5400));
        clock.Days(1);
        tracker.Tick();
        var snapshot = tracker.Snapshot();
        Assert.True(snapshot.Level > 1);
        Assert.NotNull(snapshot.LastSummary);

        var window = new ADHDWindows.App.Progress.ProgressWindow(texts, (_, _) => { });
        window.Update(snapshot);
        Assert.Contains(texts.Get("progress.achievement.hidden"), window.TextsOf("achievements"));
        Assert.Contains(snapshot.RankName, window.TextsOf("level"));
        Assert.Contains(texts.Get("progress.day.record"), window.TextsOf("day"));
        var content = (UIElement)window.Content;
        window.Content = null;
        for (var tab = 0; tab < window.TabCount; tab++)
        {
            window.SelectTab(tab);
            var frame = new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content };
            AssertCrisp(frame, dpiScale, devicePixels, $"progress-{tab}");
            frame.Child = null;
        }

        window.Close();

        var summary = new ADHDWindows.App.Progress.DaySummaryWindow(texts, snapshot.LastSummary!);
        Assert.Contains(texts.Get("progress.day.record"), summary.Texts);
        var summaryContent = (UIElement)summary.Content;
        summary.Content = null;
        AssertCrisp(new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = summaryContent }, dpiScale, devicePixels, "day-summary");
        summary.Close();
    });

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.5, 3)]
    public void Quests_window_stays_on_the_pixel_grid(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var window = new QuestsWindow(texts);
        window.Update(
            [
                new QuestView("e", "easy.listen", QuestTier.Easy, "Прослушай трек полностью", "clock", 45, 200, QuestUnit.Count, 35, now, now.AddMinutes(12.5), false, "https://soundcloud.com/forss/flickermood"),
                new QuestView("h", "hard.game.one", QuestTier.Hard, "Поиграй в Minecraft 30 минут", "trophy", 1800, 1800, QuestUnit.Seconds, 450, now, now.AddMinutes(61), true),
            ],
            now,
            chain: 1,
            chainGoal: 3);

        var easy = window.Rows[QuestTier.Easy];
        Assert.Equal(["Прослушай трек полностью", "45/200", "Награда: 35", "Новое через 12:30"], easy.Texts);
        Assert.Equal(Visibility.Visible, easy.OpenButton.Visibility);
        Assert.Equal("Открыть", easy.OpenButton.Content);
        Assert.Equal(Visibility.Collapsed, window.Rows[QuestTier.Hard].OpenButton.Visibility);
        Assert.Equal(Visibility.Collapsed, window.Rows[QuestTier.Medium].OpenButton.Visibility);
        Assert.Equal("Цепочка: 1/3", window.ChainText);
        Assert.True(QuestRow.IsWebLink("https://ru.wikipedia.org/wiki/Огурец"));
        Assert.False(QuestRow.IsWebLink("file:///C:/Windows/notepad.exe"));
        Assert.False(QuestRow.OpenLink("calc.exe"));
        Assert.Equal(0.225, easy.Share, 3);
        Assert.Equal(["Поиграй в Minecraft 30 минут", "30:00/30:00", "Выполнено!", "Новое через 1:01:00"], window.Rows[QuestTier.Hard].Texts);
        Assert.Equal("Нет выполнимых заданий. Новое появится позже.", window.Rows[QuestTier.Medium].Texts[0]);
        window.Tick(now.AddMinutes(2));
        Assert.Equal("Новое через 10:30", easy.Texts[3]);

        var content = (UIElement)window.Content;
        window.Content = null;
        var frame = new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content };
        AssertCrisp(frame, dpiScale, devicePixels, "quests");

        // Улучшения: второе задание той же сложности и смена. Менять можно только невыполненное.
        Assert.Equal(Visibility.Collapsed, easy.RerollButton.Visibility);
        window.Update(
            [
                new QuestView("e", "easy.listen", QuestTier.Easy, "Прослушай трек полностью", "clock", 754, 2530, QuestUnit.Seconds, 350, now, now.AddMinutes(12.5), false, "https://soundcloud.com/forss/flickermood"),
                new QuestView("e2", "easy.clicks", QuestTier.Easy, "Сделай 200 кликов", "cursor", 20, 200, QuestUnit.Count, 40, now, now.AddMinutes(8), false),
                new QuestView("h", "hard.game.one", QuestTier.Hard, "Поиграй в Minecraft 30 минут", "trophy", 1800, 1800, QuestUnit.Seconds, 450, now, now.AddMinutes(61), true),
            ],
            now,
            rerolls: 2);
        Assert.Equal(2, window.RowsOf(QuestTier.Easy).Count);
        Assert.Equal("Сделай 200 кликов", window.RowsOf(QuestTier.Easy)[1].Texts[0]);
        Assert.Contains("2", window.RerollsText);
        Assert.Equal("+350", easy.Texts[2]);
        Assert.All(window.RowsOf(QuestTier.Easy), row => Assert.Equal(Visibility.Visible, row.RerollButton.Visibility));
        Assert.Equal(Visibility.Collapsed, window.Rows[QuestTier.Hard].RerollButton.Visibility);
        AssertCrisp(frame, dpiScale, devicePixels, "quests-slots");
        frame.Child = null;
        window.Close();
    });

    [Fact]
    public void Bets_and_cards_stay_on_the_pixel_grid() => WpfThread.Run(() =>
    {
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), new RecordingLog());
        data.Load();
        var texts = new TextCatalog(data, "ru", new RecordingLog());
        texts.Use("ru");
        var bets = new ADHDWindows.App.Bets.BetsWindow(texts, (_, _, _) => { }, () => { });
        ADHDWindows.Core.Bets.BetSubject[] sites = [new("site:youtube.com", "YouTube"), new("site:vk.com", "ВКонтакте")];
        var offers = ADHDWindows.Modules.Bets.BetCatalog.Load(data, new RecordingLog()).Bets
            .Select(bet => new ADHDWindows.Core.Bets.BetOffer(
                bet.Id,
                texts.Get($"bets.{bet.Id}.title").Replace("{goal}", "1250"),
                texts.Get($"bets.{bet.Id}.text"),
                bet.Icon,
                bet.Tier,
                bet.Multiplier,
                bet.Kind == ADHDWindows.Modules.Bets.BetKind.Site ? sites : []))
            .ToList();
        bets.Update(new ADHDWindows.Core.Bets.BetsChanged(new(), offers, null), 5000);
        bets.SetStake(120);
        bets.Rows[0].Next(1);
        Assert.Equal("30 минут не открою ВКонтакте", bets.Rows[0].TitleText);
        Assert.Equal("Выигрыш +36", bets.Rows[0].PrizeText);
        bets.SetStake(long.MaxValue);
        Assert.Equal(500, bets.Stake);
        Snapshot(bets, "bets-choice");

        bets.ShowBalance(90);
        Assert.All(bets.Rows, row => Assert.False(row.Place.IsEnabled));
        bets.Update(new ADHDWindows.Core.Bets.BetsChanged(new(), offers, new("clicks500", "500 кликов за 5 минут", "cursor", 120, 84, 310, 500, 140, 300, default)), 5000);
        Assert.True(bets.ShowsActive);
        Snapshot(bets, "bets-active");

        var log = new RecordingLog();
        var bus = new EventBus(log);
        var album = new ADHDWindows.Modules.Cards.CardAlbum(
            ADHDWindows.Modules.Cards.CardSet.Load(data, log), new CoinEconomy(new MemoryStore(), bus, TimeProvider.System), bus, new MemoryStore(), texts, TimeProvider.System, log);
        CardTests.Offer(album, ADHDWindows.Modules.Cards.CardSet.Load(data, log).SelectMany(set => set.Cards), disabled: "fog");
        album.Ready();
        foreach (var id in album.Sets.SelectMany(set => set.Cards).Where((_, index) => index % 5 != 0).Select(card => card.Id))
        {
            CardTests.Finish(album, id);
        }

        var cards = new ADHDWindows.App.Cards.CardsWindow(texts);
        cards.Update(album.Sets);
        Assert.Equal(55, cards.TileCount);
        cards.Select("hardship:fog");
        Assert.Equal("Туман", cards.Details[0]);
        cards.Select("hardship:giantCursor");
        Assert.Equal("???", cards.Details[0]);
        cards.Select("hardship:ice");
        Assert.Equal("Лёд", cards.Details[0]);

        // Снимок без прокрутки: видны все картинки.
        ((ScrollViewer)((StackPanel)cards.Content).Children[1]).Height = double.NaN;
        Snapshot(cards, "cards");

        static void Snapshot(Window window, string name)
        {
            var content = (UIElement)window.Content;
            window.Content = null;
            var frame = new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content };
            AssertCrisp(frame, 1.5, 3, name);
            frame.Child = null;
            window.Content = content;
        }
    });

    [Fact]
    public void Prestige_confirmation_waits_and_stays_on_the_pixel_grid() => WpfThread.Run(() =>
    {
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), new RecordingLog());
        data.Load();
        var texts = new TextCatalog(data, "ru", new RecordingLog());
        texts.Use("ru");
        var window = new PrestigeWindow(texts, new PrestigeStatus(0, 150_000, 100_000, 0, 0, 6));
        Assert.False(window.Confirm.IsEnabled);
        for (var second = 0; second < PrestigeWindow.DelaySeconds; second++)
        {
            window.Tick();
        }

        Assert.True(window.Confirm.IsEnabled);
        var content = (UIElement)window.Content;
        window.Content = null;
        AssertCrisp(new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content }, 1.5, 3, "prestige");
        window.Close();
    });

    [Fact]
    public void Screens_over_other_programs_stay_on_the_pixel_grid() => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");

        var locks = new ADHDWindows.App.Locks.LockScreenWindow(texts, _ => { });
        locks.Update(
            [
                new("program:steam", "Steam", 3129, ADHDWindows.Core.Locks.LockKind.Program),
                new("game:steam:1091500", "Cyberpunk 2077", 10898, ADHDWindows.Core.Locks.LockKind.Game),
            ],
            4210);
        var extension = new ADHDWindows.App.Locks.ExtensionScreenWindow(texts, _ => { }, () => { });
        extension.Update([new("yandex", "Яндекс Браузер", ADHDWindows.Core.Locks.ExtensionProblemKind.Missing)]);
        var presence = new ADHDWindows.App.Time.PresenceWindow(texts, "video", () => { });
        foreach (var (window, name) in new (PixelWindow, string)[] { (locks, "lock"), (extension, "extension"), (presence, "presence") })
        {
            var content = (UIElement)window.Content;
            window.Content = null;
            AssertCrisp(new PixelFrame { Sprite = "window", Padding = new Thickness(8), Child = content }, 1.5, 3, name);
            window.Close();
        }

        Assert.Empty(log.Errors);
    });

    [Fact]
    public void Reset_button_waits_before_it_works() => WpfThread.Run(() =>
    {
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), new RecordingLog());
        data.Load();
        var texts = new TextCatalog(data, "ru", new RecordingLog());
        texts.Use("ru");
        var window = new ADHDWindows.App.Stats.ResetWindow(texts);
        for (var second = 0; second < ADHDWindows.App.Stats.ResetWindow.DelaySeconds; second++)
        {
            Assert.False(window.Confirm.IsEnabled);
            window.Tick();
        }

        Assert.True(window.Confirm.IsEnabled);
        Assert.Equal("Сбросить всё", window.Confirm.Content);

        var content = (UIElement)window.Content;
        window.Content = null;
        AssertCrisp(new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content }, 1.5, 3, "reset");
        window.Close();
    });

    [Fact]
    public void Chart_bars_have_whole_heights()
    {
        Assert.Equal(0, PixelBarChart.BarHeight(0, 100, 40));
        Assert.Equal(1, PixelBarChart.BarHeight(1, 1_000_000, 40));
        Assert.Equal(40, PixelBarChart.BarHeight(100, 100, 40));
        Assert.Equal(20, PixelBarChart.BarHeight(50, 100, 40));
        Assert.Equal(1, PixelMeter.Filled(0.0001, 300));
        Assert.Equal(300, PixelMeter.Filled(1, 300));
        Assert.Equal(0, PixelMeter.Filled(0, 300));
    }

    [Fact]
    public void Root_follows_monitor_scale() => WpfThread.Run(() =>
    {
        var root = new PixelRoot { Child = new PixelFrame { Width = 10, Height = 10 } };
        VisualTreeHelper.SetRootDpi(root, new DpiScale(1.5, 1.5));
        root.UpdateScale();
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.Equal(3, root.DevicePixels);
        Assert.Equal(20, root.DesiredSize.Width, 6);

        root.UiScale = 3;
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.Equal(5, root.DevicePixels);
    });

    [Fact]
    public void Showcase_window_opens_and_closes() => WpfThread.Run(() =>
    {
        var window = new ShowcaseWindow();
        window.Show();
        window.UpdateLayout();
        Assert.Equal(WindowStyle.None, window.WindowStyle);
        Assert.True(window.ActualWidth > 0);

        var content = (ShowcaseContent)window.Content;
        content.SelectTab(content.TabCount - 1);
        window.UpdateLayout();
        content.PlayCoin();

        window.Close();
    });

    [Fact]
    public void Button_frame_follows_kind_and_state() => WpfThread.Run(() =>
    {
        var button = new PixelButton();
        Assert.Equal("button", button.FrameSprite);

        button.Kind = PixelButtonKind.Primary;
        Assert.Equal("button_primary", button.FrameSprite);

        button.IsEnabled = false;
        Assert.Equal("button_disabled", button.FrameSprite);
    });

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.5, 3)]
    public void Cosmetics_window_buys_equips_and_repaints_the_interface_in_the_theme(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var bus = new EventBus(log);
        var saves = new MemoryStore();
        var economy = new CoinEconomy(saves, bus, TimeProvider.System);
        var wardrobe = new ADHDWindows.Modules.Cosmetics.Wardrobe(CosmeticsRepo.Items(log), economy, bus, saves, new MemoryStore(), TimeProvider.System, log);
        var screen = new ADHDWindows.App.Cosmetics.CosmeticsScreen(bus, economy, texts, () => true, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var requested = new List<string>();
        bus.Subscribe<ADHDWindows.Core.Cosmetics.CosmeticPurchaseRequested>(request => requested.Add(request.Code));
        var panel = PixelAssets.Current.Brush("panel");
        try
        {
            economy.Earn("developer", 700);
            screen.Update(wardrobe.Snapshot());
            screen.Open();
            var window = screen.Window!;
            Assert.Equal(6, window.TabCount);
            var row = window.Rows["theme.space"];
            Assert.True(row.Button.IsEnabled);
            Assert.False(window.Rows["cursor.wand"].Button.IsEnabled, "на дорогой курсор не хватает");
            Assert.Equal(texts.Get("cosmetics.fromChest"), window.Rows["cursor.feather"].Status);
            Assert.Equal(texts.Get("cosmetics.fromLevel", 20), window.Rows["cursor.gold"].Status);
            row.Button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(["theme.space"], requested);

            // Купленная тема сразу перекрашивает интерфейс, скин монеток подменяет монетку.
            economy.Earn("developer", 500);
            Assert.Null(wardrobe.Buy("theme.space"));
            Assert.Null(wardrobe.Buy("coin.ruby"));
            screen.Update(wardrobe.Snapshot());
            Assert.Equal(Color.FromRgb(0x14, 0x1A, 0x3A), ((SolidColorBrush)PixelAssets.Current.Brush("panel")).Color);
            Assert.NotSame(panel, PixelAssets.Current.Brush("panel"));
            Assert.Equal("cosmetic:coin.ruby", PixelAssets.Current.Find("coin")!.Name);
            Assert.Equal(texts.Get("cosmetics.equipped"), window.Rows["theme.space"].Status);

            window.Close();

            // Снимок нового окна в теме: открытое окно держит содержимое в своём шаблоне.
            foreach (var tab in new[] { "cursor", "pet" })
            {
                var fresh = new ADHDWindows.App.Cosmetics.CosmeticsWindow(texts, bus);
                fresh.Update(wardrobe.Snapshot(), economy.Balance);
                fresh.ShowPet(new ADHDWindows.Core.Cosmetics.PetState("pet.blob", true, ADHDWindows.Core.Cosmetics.PetPlace.Hud, 6, 8, 41, 60, 25, ADHDWindows.Core.Cosmetics.PetMood.Idle, "adult", "quests", 4));
                fresh.SelectTab(tab);
                var content = (UIElement)fresh.Content;
                fresh.Content = null;
                AssertCrisp(new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content }, dpiScale, devicePixels, $"cosmetics-{tab}");
            }
        }
        finally
        {
            PixelAssets.Current.ApplyTheme(null);
            PixelAssets.Current.SetAlias("coin", null);
            screen.Dispose();
        }

        Assert.Equal(((SolidColorBrush)panel).Color, ((SolidColorBrush)PixelAssets.Current.Brush("panel")).Color);
        Assert.Empty(log.Errors);
    });

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(1.5, 3)]
    public void Event_window_stays_on_the_pixel_grid_and_the_wheel_stops_on_the_prize(double dpiScale, int devicePixels) => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var bus = new EventBus(log);
        var economy = new CoinEconomy(new MemoryStore(), bus, TimeProvider.System);
        economy.Earn("developer", 150);
        var chosen = new List<string>();

        var riddle = new ADHDWindows.Core.RandomEvents.EventDialog(
            "riddle.1",
            "quest",
            texts.Get("events.riddle.title"),
            texts.Get("events.riddle.text", "Есть клавиши, но нет замка. Что это?", "40"),
            [new("answer.0", "Клавиатура"), new("answer.1", "Пианино без крышки"), new("answer.2", "Сейф", 500)],
            DateTimeOffset.UtcNow.AddSeconds(30));
        var window = new ADHDWindows.App.Events.EventDialogWindow(texts, economy, riddle, chosen.Add);
        Assert.False(window.Buttons[2].IsEnabled, "на дорогую кнопку монеток не хватает");
        window.Buttons[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal(["answer.0"], chosen);
        var content = (UIElement)window.Content;
        window.Content = null;
        AssertCrisp(new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content }, dpiScale, devicePixels, "event-riddle");
        window.Content = content;

        // Окно закрыло событие — ответа «закрыто» нет; закрыл игрок — есть.
        window.CloseByEvent();
        Assert.Equal(["answer.0"], chosen);

        string[] segments = ["25", "50", "Пусто", "100", "×2", "200", "Сундук", "1000"];
        var wheel = new ADHDWindows.Core.RandomEvents.EventDialog(
            "wheel.1",
            "star",
            texts.Get("events.wheel.title"),
            texts.Get("events.wheel.text"),
            [new("spin", texts.Get("events.wheel.free"))],
            Wheel: segments);
        window = new ADHDWindows.App.Events.EventDialogWindow(texts, economy, wheel, chosen.Add);
        content = (UIElement)window.Content;
        window.Content = null;
        AssertCrisp(new PixelFrame { Sprite = "window", Padding = new Thickness(5), Child = content }, dpiScale, devicePixels, "event-wheel");
        window.Content = content;

        window.Update(wheel with { Text = texts.Get("events.wheel.won.coins", "200"), WheelResult = 5, Spin = 1, Choices = [new("spin", texts.Get("events.wheel.paid"), 100)] });
        Assert.True(window.Spinning);
        Assert.Equal("…", window.Text);
        Assert.False(window.Buttons[0].IsEnabled, "пока колесо крутится, кнопки ждут");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (window.Spinning && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Pump(TimeSpan.FromMilliseconds(50));
        }

        Assert.False(window.Spinning);
        Assert.Equal(5, window.Highlighted);
        Assert.Equal(texts.Get("events.wheel.won.coins", "200"), window.Text);
        Assert.True(window.Buttons[0].IsEnabled);
        window.Close();
        Assert.Equal(["answer.0", ADHDWindows.Core.RandomEvents.EventDialogChosen.CloseChoice], chosen);
    });

    [Fact]
    public void Event_pictures_use_only_the_palette()
    {
        var pictures = typeof(ADHDWindows.Modules.Events.Basic.ChestEvent).Assembly
            .GetType("ADHDWindows.Modules.Events.Basic.EventPictures")!
            .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
            .Where(field => field.FieldType == typeof(ADHDWindows.Modules.Hardships.Screen.Picture))
            .Select(field => (ADHDWindows.Modules.Hardships.Screen.Picture)field.GetValue(null)!)
            .ToList();
        var chest = typeof(ADHDWindows.Modules.Events.Basic.ChestEvent).Assembly
            .GetType("ADHDWindows.Modules.Events.Basic.EventPictures")!
            .GetMethod("Chest")!;
        foreach (var tier in ADHDWindows.Core.RandomEvents.ChestTiers.All)
        {
            pictures.Add((ADHDWindows.Modules.Hardships.Screen.Picture)chest.Invoke(null, [tier, false])!);
            pictures.Add((ADHDWindows.Modules.Hardships.Screen.Picture)chest.Invoke(null, [tier, true])!);
        }

        Assert.True(pictures.Count >= 15);
        var palette = ADHDWindows.Core.Pixels.Palette.Parse(File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "assets", "palette.json")));
        var allowed = palette.Colors.Select(color => color.Argb).ToHashSet();
        foreach (var picture in pictures)
        {
            Assert.All(picture.Pixels, pixel => Assert.True(pixel >> 24 == 0 || allowed.Contains(pixel), $"цвет {pixel:X8} вне палитры"));
            Assert.Contains(picture.Pixels, pixel => pixel >> 24 != 0);
        }

        // Лист со всеми картинками ×4 для просмотра глазами.
        const int scale = 4;
        var width = pictures.Sum(picture => (picture.Width + 2) * scale);
        var height = pictures.Max(picture => picture.Height) * scale;
        var sheet = Enumerable.Repeat(0xFF14121Fu, width * height).ToArray();
        var left = 0;
        foreach (var picture in pictures)
        {
            for (var y = 0; y < picture.Height * scale; y++)
            {
                for (var x = 0; x < picture.Width * scale; x++)
                {
                    var pixel = picture[x / scale, y / scale];
                    if (pixel >> 24 != 0)
                    {
                        sheet[(y * width) + left + x] = pixel;
                    }
                }
            }

            left += (picture.Width + 2) * scale;
        }

        Snapshot(sheet, width, height, "event-pictures");
    }

    private static void Pump(TimeSpan time)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = time };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static void AssertCrisp(UIElement child, double dpiScale, int devicePixels, string name)
    {
        var pixels = Render(child, dpiScale, out var width, out var height);
        Snapshot(pixels, width, height, $"{name}-{dpiScale * 100}");

        // Тема косметики заменяет часть цветов палитры, картинки косметики остаются в исходной палитре.
        var allowed = PixelAssets.Current.Palette.Colors.Select(color => color.Argb).ToHashSet();
        allowed.UnionWith(PixelAssets.Current.ThemeColors.Values.Select(color => 0xFF000000u | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B));
        for (var index = 0; index < pixels.Length; index++)
        {
            var pixel = pixels[index];
            Assert.True(
                pixel >> 24 == 0 || allowed.Contains(pixel),
                $"{name}: цвет {pixel:X8} вне палитры в точке ({index % width}, {index / width})");
        }

        Assert.Equal(0, width % devicePixels);
        Assert.Equal(0, height % devicePixels);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var cell = ((y - (y % devicePixels)) * width) + x - (x % devicePixels);
                Assert.True(
                    pixels[(y * width) + x] == pixels[cell],
                    $"{name}: пиксель арта неоднороден в точке ({x}, {y}) при {dpiScale * 100}%");
            }
        }
    }

    private static uint[] Render(UIElement child, double dpiScale, out int width, out int height)
    {
        var root = new PixelRoot { Child = child };
        VisualTreeHelper.SetRootDpi(root, new DpiScale(dpiScale, dpiScale));
        root.UpdateScale();
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        root.UpdateLayout();

        // Второй проход применяет привязку к сетке, вычисленную после первого.
        root.UpdateLayout();

        width = (int)Math.Round(root.DesiredSize.Width * dpiScale);
        height = (int)Math.Round(root.DesiredSize.Height * dpiScale);
        var bitmap = new RenderTargetBitmap(width, height, 96 * dpiScale, 96 * dpiScale, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var pixels = new uint[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        root.Child = null;
        return pixels;
    }

    private static void Snapshot(uint[] pixels, int width, int height, string name)
    {
        var directory = Environment.GetEnvironmentVariable(SnapshotVariable);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(directory);
        using var file = File.Create(Path.Combine(directory, $"{name}.png"));
        encoder.Save(file);
    }
}

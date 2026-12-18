using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Quests;

namespace ADHDWindows.App.Quests;

/// <summary>
/// Окно заданий: строка на каждую сложность с прогрессом, наградой и временем до смены задания,
/// под ними — сколько заданий выполнено подряд в цепочке.
/// </summary>
internal sealed class QuestsWindow : PixelWindow
{
    private const int ContentWidth = 240;

    private readonly Dictionary<QuestTier, List<QuestRow>> _rows = [];
    private readonly Dictionary<QuestTier, StackPanel> _groups = [];
    private readonly Action<string>? _onReroll;
    private readonly TextCatalog _texts;
    private readonly PixelText _chain = new() { Margin = new Thickness(1, 1, 0, 0) };
    private readonly PixelText _rerolls = new()
    {
        Margin = new Thickness(0, 1, 1, 0),
        TextAlignment = TextAlignment.Right,
        Foreground = PixelAssets.Current.Brush("mist"),
    };

    /// <param name="texts">Тексты.</param>
    /// <param name="onReroll">Просьба бесплатно сменить задание с таким кодом выдачи.</param>
    public QuestsWindow(TextCatalog texts, Action<string>? onReroll = null)
    {
        _onReroll = onReroll;
        _texts = texts;
        Title = texts.Get("quests.title");
        IconSprite = "quest";

        var layout = new StackPanel { Width = ContentWidth };
        foreach (var tier in Enum.GetValues<QuestTier>())
        {
            _rows[tier] = [];
            _groups[tier] = new StackPanel();
            Ensure(tier, 1);
            layout.Children.Add(_groups[tier]);
        }

        AutomationProperties.SetAutomationId(_chain, "quests.chain");
        var footer = new DockPanel();
        DockPanel.SetDock(_chain, Dock.Left);
        footer.Children.Add(_chain);
        footer.Children.Add(_rerolls);
        layout.Children.Add(footer);

        TextElement.SetForeground(layout, PixelAssets.Current.Brush("text"));
        Content = layout;
    }

    /// <summary>Первые строки сложностей, для проверок.</summary>
    internal IReadOnlyDictionary<QuestTier, QuestRow> Rows => _rows.ToDictionary(pair => pair.Key, pair => pair.Value[0]);

    /// <summary>Все строки сложности: с улучшением заданий может быть несколько. Для проверок.</summary>
    internal IReadOnlyList<QuestRow> RowsOf(QuestTier tier) => _rows[tier];

    internal string RerollsText => _rerolls.Text;

    /// <summary>Строка цепочки, для проверок.</summary>
    internal string ChainText => _chain.Text;

    public void Update(IReadOnlyList<QuestView> quests, DateTimeOffset now, int chain = 0, int chainGoal = 3, int? rerolls = null)
    {
        foreach (var (tier, rows) in _rows)
        {
            var ofTier = quests.Where(quest => quest.Tier == tier).ToList();
            Ensure(tier, Math.Max(1, ofTier.Count));
            for (var index = 0; index < rows.Count; index++)
            {
                rows[index].Show(ofTier.ElementAtOrDefault(index), now, canReroll: rerolls > 0);
            }
        }

        _rerolls.Text = rerolls is { } left ? _texts.Get("quests.rerolls", left) : string.Empty;

        _chain.Text = _texts.Get("quests.chain", chain, chainGoal);
        _chain.Foreground = PixelAssets.Current.Brush(chain > 0 ? "gold" : "mist");
    }

    /// <summary>Раз в секунду обновляет время до смены заданий.</summary>
    public void Tick(DateTimeOffset now)
    {
        foreach (var row in _rows.Values.SelectMany(rows => rows))
        {
            row.ShowRemaining(now);
        }
    }

    /// <param name="id">Код выдачи выполненного задания.</param>
    public void Celebrate(string id)
    {
        if (_rows.Values.SelectMany(rows => rows).FirstOrDefault(row => row.Quest?.Id == id) is { } row)
        {
            PixelAnimations.Flash(row);
        }
    }

    /// <summary>Строк у сложности ровно столько, сколько заданий.</summary>
    private void Ensure(QuestTier tier, int count)
    {
        var rows = _rows[tier];
        while (rows.Count < count)
        {
            var row = new QuestRow(_texts, tier, rows.Count, id => _onReroll?.Invoke(id));
            rows.Add(row);
            _groups[tier].Children.Add(row);
        }

        while (rows.Count > count)
        {
            _groups[tier].Children.Remove(rows[^1]);
            rows.RemoveAt(rows.Count - 1);
        }
    }
}

/// <summary>Задание одной сложности: значок, текст, полоса прогресса, награда и таймер.</summary>
internal sealed class QuestRow : PixelFrame
{
    private readonly TextCatalog _texts;
    private readonly PixelImage _icon = new() { Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly PixelText _remaining = new() { Foreground = PixelAssets.Current.Brush("mist") };
    private readonly PixelText _title = new() { Wrap = true };
    private readonly PixelMeter _meter = new() { Margin = new Thickness(0, 3, 0, 2) };
    private readonly PixelText _progress = new();
    private readonly PixelText _reward = new() { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly PixelButton _open;
    private readonly PixelButton _reroll;
    private readonly StackPanel _details;
    private QuestView? _quest;

    public QuestRow(TextCatalog texts, QuestTier tier, int slot = 0, Action<string>? onReroll = null)
    {
        // Код первой строки без номера: по нему её находят сквозные проверки.
        var code = tier.ToString().ToLowerInvariant() + (slot == 0 ? string.Empty : $":{slot}");
        _texts = texts;
        Sprite = "inset";
        Padding = new Thickness(4);
        Margin = new Thickness(0, 0, 0, 2);
        AutomationProperties.SetAutomationId(this, "quests.row:" + code);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(_remaining, Dock.Right);
        header.Children.Add(_remaining);
        header.Children.Add(new PixelText { Text = texts.Get($"quests.tier.{tier}"), FontRole = PixelFontRole.Title, VerticalAlignment = VerticalAlignment.Center, Foreground = PixelAssets.Current.Brush("gold") });

        _open = new PixelButton { Content = texts.Get("quests.open"), Focusable = false, Margin = new Thickness(3, 0, 3, 0), Visibility = Visibility.Collapsed };
        _open.Click += (_, _) => OpenLink(_quest?.Url);
        AutomationProperties.SetAutomationId(_open, "quests.open:" + code);

        _reroll = new PixelButton { Content = texts.Get("quests.reroll"), Focusable = false, Margin = new Thickness(3, 0, 3, 0), Visibility = Visibility.Collapsed };
        _reroll.Click += (_, _) =>
        {
            if (_quest is { Completed: false } quest)
            {
                onReroll?.Invoke(quest.Id);
            }
        };
        AutomationProperties.SetAutomationId(_reroll, "quests.reroll:" + code);

        var footer = new DockPanel();
        _progress.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_progress, Dock.Left);
        DockPanel.SetDock(_open, Dock.Left);
        DockPanel.SetDock(_reroll, Dock.Left);
        footer.Children.Add(_progress);
        footer.Children.Add(_open);
        footer.Children.Add(_reroll);
        footer.Children.Add(_reward);

        _details = new StackPanel();
        _details.Children.Add(_meter);
        _details.Children.Add(footer);

        var text = new StackPanel();
        text.Children.Add(_title);
        text.Children.Add(_details);

        var body = new DockPanel();
        DockPanel.SetDock(_icon, Dock.Left);
        body.Children.Add(_icon);
        body.Children.Add(text);

        Child = new StackPanel { Children = { header, body } };
    }

    internal QuestView? Quest => _quest;

    /// <summary>Все тексты строки, для проверок.</summary>
    internal IReadOnlyList<string> Texts => [_title.Text, _progress.Text, _reward.Text, _remaining.Text];

    internal double Share => _meter.Share;

    /// <summary>Кнопка «Открыть» у заданий со ссылкой, для проверок.</summary>
    internal PixelButton OpenButton => _open;

    /// <summary>Кнопка бесплатной смены, для проверок.</summary>
    internal PixelButton RerollButton => _reroll;

    /// <summary>Открывает ссылку задания в браузере по умолчанию. Только http и https: другие схемы могли бы запустить программу.</summary>
    internal static bool OpenLink(string? url)
    {
        if (!IsWebLink(url))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool IsWebLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public void Show(QuestView? quest, DateTimeOffset now, bool canReroll = false)
    {
        _quest = quest;
        _reroll.Visibility = canReroll && quest is { Completed: false } ? Visibility.Visible : Visibility.Collapsed;
        if (quest is null)
        {
            _icon.Sprite = "clock";
            _title.Text = _texts.Get("quests.none");
            _title.Foreground = PixelAssets.Current.Brush("mist");
            _details.Visibility = Visibility.Collapsed;
            _open.Visibility = Visibility.Collapsed;
            _remaining.Text = string.Empty;
            return;
        }

        _icon.Sprite = quest.Completed ? "check" : quest.Icon;
        _title.Text = quest.Title;
        _title.Foreground = PixelAssets.Current.Brush("text");
        _details.Visibility = Visibility.Visible;
        _meter.Color = quest.Completed ? "green" : "gold";
        _meter.Share = quest.Share;
        _progress.Text = QuestFormat.Progress(quest);
        _open.Visibility = IsWebLink(quest.Url) ? Visibility.Visible : Visibility.Collapsed;
        if (quest.Completed)
        {
            _reward.Text = _texts.Get("quests.done");
            _reward.Foreground = PixelAssets.Current.Brush("green");
        }
        else
        {

            // Рядом с двумя кнопками помещается только сама сумма.
            var tight = _open.Visibility == Visibility.Visible && _reroll.Visibility == Visibility.Visible;
            var reward = CoinFormat.Short(quest.Reward);
            _reward.Text = tight ? $"+{reward}" : _texts.Get("quests.reward", reward);
            _reward.Foreground = PixelAssets.Current.Brush("gold");
        }

        ShowRemaining(now);
    }

    public void ShowRemaining(DateTimeOffset now) =>
        _remaining.Text = _quest is null ? string.Empty : _texts.Get("quests.refresh", QuestFormat.Remaining(_quest.Refresh - now));
}

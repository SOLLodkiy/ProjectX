using System.Drawing;
using System.IO;
using System.Windows.Forms;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Hud;
using ADHDWindows.Platform;

namespace ADHDWindows.App;

/// <summary>Значок в трее.</summary>
internal sealed class TrayIcon : IDisposable
{
    private static readonly int[] OpacityChoices = [100, 75, 50];

    private readonly NotifyIcon _icon;

    public TrayIcon(TextCatalog texts, string iconPath, bool developerMode, TrayActions actions)
    {
        var menu = new ContextMenuStrip();
        if (developerMode)
        {
            menu.Items.Add(new ToolStripMenuItem(texts.Get("tray.devMode")) { Enabled = false });
            if (actions.OnShowcase is { } onShowcase)
            {
                menu.Items.Add(texts.Get("tray.showcase"), null, (_, _) => onShowcase());
            }

            menu.Items.Add(texts.Get("tray.grantCoins"), null, (_, _) => actions.OnGrantCoins());
            menu.Items.Add(texts.Get("tray.grantCycle"), null, (_, _) => actions.OnGrantCycle());
            menu.Items.Add(texts.Get("tray.recoveryProbe"), null, (_, _) => actions.OnRecoveryProbe());
            menu.Items.Add(texts.Get("tray.quests.refresh"), null, (_, _) => actions.OnRefreshQuests());
            menu.Items.Add(new ToolStripSeparator());
        }

        // Траты, потом занятия, потом управление игрой. Порядок тот же, что у кнопок панели HUD.
        menu.Items.Add(texts.Get("tray.shop"), null, (_, _) => actions.OnShop());
        menu.Items.Add(texts.Get("tray.locks"), null, (_, _) => actions.OnLocks());
        AddOptional(menu, texts.Get("tray.cosmetics"), actions.OnCosmetics);
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(texts.Get("tray.quests"), null, (_, _) => actions.OnQuests());
        AddOptional(menu, texts.Get("tray.bets"), actions.OnBets);
        AddOptional(menu, texts.Get("tray.cards"), actions.OnCards);
        menu.Items.Add(texts.Get("tray.progress"), null, (_, _) => actions.OnProgress());
        menu.Items.Add(texts.Get("tray.stats"), null, (_, _) => actions.OnStats());
        menu.Items.Add(new ToolStripSeparator());

        AddLive(menu, texts.Get("tray.hardships"), actions.FillHardships);
        AddLive(menu, texts.Get("tray.events"), actions.FillEvents);
        if (BuildSettings(texts, actions) is { HasDropDownItems: true } settings)
        {
            menu.Items.Add(settings);
        }

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem(texts.Get("tray.emergency", actions.EmergencyHotkey)) { Enabled = false });
        menu.Items.Add(texts.Get("tray.exit"), null, (_, _) => actions.OnExit());

        _icon = new NotifyIcon
        {
            Icon = File.Exists(iconPath) ? new Icon(iconPath, SystemInformation.SmallIconSize) : SystemIcons.Application,
            Text = texts.Get("app.title"),
            ContextMenuStrip = menu,
            Visible = true,
        };
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }

    private static void AddOptional(ContextMenuStrip menu, string text, Action? action)
    {
        if (action is not null)
        {
            menu.Items.Add(text, null, (_, _) => action());
        }
    }

    /// <summary>Подменю, состояние которого меняется: оно строится заново при каждом открытии.</summary>
    private static void AddLive(ContextMenuStrip menu, string text, Action<ToolStripMenuItem>? fill)
    {
        if (fill is null)
        {
            return;
        }

        var item = new ToolStripMenuItem(text);
        item.DropDownItems.Add(new ToolStripMenuItem("…") { Enabled = false });
        item.DropDownOpening += (_, _) => fill(item);
        menu.Items.Add(item);
    }

    private static ToolStripMenuItem BuildSettings(TextCatalog texts, TrayActions actions)
    {
        var settings = new ToolStripMenuItem(texts.Get("tray.settings"));
        if (actions.Hud is { } hud)
        {
            settings.DropDownItems.Add(BuildHudMenu(texts, hud));
        }

        if (actions.Autostart is { } autostart)
        {
            // Запуск с Windows могут отключить в Диспетчере задач, поэтому отметка читается при каждом открытии меню.
            var item = new ToolStripMenuItem(texts.Get("tray.autostart"));
            item.Click += (_, _) =>
            {
                if (autostart.IsEnabled)
                {
                    autostart.Disable();
                }
                else
                {
                    autostart.Enable();
                }
            };
            settings.DropDownOpening += (_, _) => item.Checked = autostart.IsEnabled;
            settings.DropDownItems.Add(item);
        }

        return settings;
    }

    private static ToolStripMenuItem BuildHudMenu(TextCatalog texts, HudSettings hud)
    {
        var scale = new ToolStripMenuItem(texts.Get("tray.hud.scale"));
        for (var value = HudSettings.MinScale; value <= HudSettings.MaxScale; value++)
        {
            scale.DropDownItems.Add(Choice($"×{value}", value, () => hud.Scale, chosen => hud.Scale = chosen));
        }

        var opacity = new ToolStripMenuItem(texts.Get("tray.hud.opacity"));
        foreach (var value in OpacityChoices)
        {
            opacity.DropDownItems.Add(Choice($"{value}%", value, () => hud.Opacity, chosen => hud.Opacity = chosen));
        }

        return new ToolStripMenuItem(
            texts.Get("tray.hud"),
            null,
            Toggle(texts.Get("tray.hud.visible"), () => hud.Visible, value => hud.Visible = value),
            Toggle(texts.Get("tray.hud.flyouts"), () => hud.ShowFlyouts, value => hud.ShowFlyouts = value),
            Toggle(texts.Get("tray.hud.hideFullscreen"), () => hud.HideInFullscreen, value => hud.HideInFullscreen = value),
            scale,
            opacity);
    }

    private static ToolStripMenuItem Toggle(string text, Func<bool> get, Action<bool> set)
    {
        var item = new ToolStripMenuItem(text) { Checked = get(), CheckOnClick = true };
        item.CheckedChanged += (_, _) => set(item.Checked);
        return item;
    }

    private static ToolStripMenuItem Choice(string text, int value, Func<int> get, Action<int> set)
    {
        var item = new ToolStripMenuItem(text) { Checked = get() == value };
        item.Click += (_, _) =>
        {
            set(value);
            foreach (ToolStripMenuItem sibling in item.Owner!.Items)
            {
                sibling.Checked = sibling == item;
            }
        };
        return item;
    }
}

/// <summary>Что умеет меню трея. Значение null убирает пункт.</summary>
internal sealed record TrayActions(
    HudSettings? Hud,
    Action? OnShowcase,
    Action OnGrantCoins,
    Action OnGrantCycle,
    Action OnRecoveryProbe,
    Action OnRefreshQuests,
    Action OnShop,
    Action OnQuests,
    Action OnProgress,
    Action OnStats,
    Action OnLocks,
    Action OnExit,
    string EmergencyHotkey,
    Action<ToolStripMenuItem>? FillHardships = null,
    Action<ToolStripMenuItem>? FillEvents = null,
    Action? OnCosmetics = null,
    Action? OnBets = null,
    Action? OnCards = null,
    Autostart? Autostart = null);

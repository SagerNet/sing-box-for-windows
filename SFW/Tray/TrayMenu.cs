using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SagerNet;
using SFW.Profiles;
using SFW.Services;
using SFW.Settings;

namespace SFW.Tray;

internal sealed partial class TrayMenu
{
    private readonly RuntimeController _runtime;
    private readonly ProfileStore _profiles;
    private readonly Preferences _preferences;
    private readonly Action _open;
    private readonly Action _toggleService;
    private readonly Action<RemoteServer?> _selectServer;
    private readonly Action _quit;
    private RuntimeController? _local;
    private bool _refreshPending;

    internal TrayMenu(RuntimeController runtime, ProfileStore profiles, Preferences preferences, Action open,
        Action toggleService, Action<RemoteServer?> selectServer, Action quit)
    {
        _runtime = runtime;
        _profiles = profiles;
        _preferences = preferences;
        _open = open;
        _toggleService = toggleService;
        _selectServer = selectServer;
        _quit = quit;
    }

    private void Refresh()
    {
        if (_refreshPending || _host is not { } host) return;
        _refreshPending = true;
        host.DispatcherQueue.TryPost(() =>
        {
            if (_host != host) return;
            _refreshPending = false;
            for (var i = 0; i < _levels.Count; i++) _levels[i].Refresh();
        });
    }

    private void MainMenu(Level level)
    {
        Action? updateRemote = null;
        if (_runtime.Remote != null)
        {
            updateRemote = DeviceSection(level, _runtime);
            level.Items.Add(new MenuFlyoutSeparator());
        }
        var updateLocal = DeviceSection(level, _runtime.Local);
        var profiles = Branch(level, L.Get("Profiles"), ProfilesMenu, AppIcons.Document);
        level.Items.Add(new MenuFlyoutSeparator());
        level.Items.Add(Item(L.Get("Open"), AppIcons.Open, _open, closeOnInvoke: true));
        level.Items.Add(Item(L.Get("Quit"), AppIcons.Power, _quit, closeOnInvoke: true));
        level.Update = () =>
        {
            updateRemote?.Invoke();
            updateLocal();
            profiles.KeyboardAcceleratorTextOverride = _profiles.Selected?.Name ?? "";
        };
    }

    private Action DeviceSection(Level level, RuntimeController runtime)
    {
        var updating = false;
        var service = new ToggleSwitch { Style = AppTheme.Style("SettingsToggleSwitchStyle"), HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(service, L.Get("Service"));
        service.Toggled += (_, _) =>
        {
            if (!updating) _toggleService();
        };
        var connecting = new ProgressRing { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Right };
        var content = new Grid
        {
            Padding = new Thickness(15, 2, 15, 2),
            MinWidth = Math.Min(240, level.Presenter.MaxWidth - 2),
            MinHeight = 40,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
        };
        var title = new TextBlock
        {
            Style = AppTheme.Style("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var canSelectServer = runtime == _runtime && (runtime.Remote != null || _preferences.Servers.Count > 0);
        if (canSelectServer)
        {
            var glyph = AppIcons.Create(AppIcons.ChevronUpDown, 12);
            glyph.Style = AppTheme.Style("TrayMenuDeviceGlyphStyle");
            Grid.SetColumn(glyph, 1);
            var label = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
                ColumnSpacing = 6,
                Children = { title, glyph },
            };
            var device = new Button { Style = AppTheme.Style("TrayMenuHeaderButtonStyle"), Content = label };
            AutomationProperties.SetName(device, L.Get("RemoteControl"));
            device.Click += (_, _) => Expand(level, device, ServersMenu, device.FocusState == FocusState.Keyboard);
            content.Padding = new Thickness(4, 2, 4, 2);
            content.Children.Add(device);
            service.Margin = new Thickness(12, 0, -1, 0);
            connecting.Margin = new Thickness(12, 0, 11, 0);
        }
        else
        {
            title.Text = runtime == _runtime ? "sing-box" : L.Get("ThisPC");
            content.Children.Add(title);
            service.Margin = new Thickness(12, 0, -12, 0);
            connecting.Margin = new Thickness(12, 0, 0, 0);
        }
        Grid.SetColumn(service, 1);
        Grid.SetColumn(connecting, 1);
        content.Children.Add(service);
        content.Children.Add(connecting);
        level.Items.Add(new MenuFlyoutSeparator { Style = AppTheme.Style("TrayMenuHeaderStyle"), Tag = content });
        var groups = Branch(level, L.Get("Groups"), child => GroupsMenu(child, runtime), AppIcons.Layer);
        return () =>
        {
            var remote = runtime.Remote;
            var waiting = runtime.Phase == ServicePhase.Connecting;
            if (canSelectServer) title.Text = remote?.DisplayName ?? L.Get("ThisPC");
            updating = true;
            service.IsOn = runtime.Running || runtime.Busy;
            updating = false;
            service.IsEnabled = runtime.LocalServiceAvailable && !runtime.Busy && (runtime.Running || _profiles.Selected != null);
            service.Visibility = remote != null || waiting ? Visibility.Collapsed : Visibility.Visible;
            connecting.IsActive = waiting;
            connecting.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
            var hasGroups = runtime.Client != null && runtime.Groups.Any(group => group.Selectable);
            groups.Visibility = hasGroups || IsExpanded(groups) ? Visibility.Visible : Visibility.Collapsed;
            groups.IsEnabled = hasGroups;
        };
    }

    private void ServersMenu(Level level)
    {
        var servers = _preferences.Servers.Prepend<RemoteServer?>(null).ToArray();
        foreach (var server in servers)
            level.Items.Add(Radio(server?.DisplayName ?? L.Get("ThisPC"), "tray-servers", _ => _selectServer(server)));
        level.Update = () =>
        {
            for (var i = 0; i < servers.Length; i++)
                ((RadioMenuFlyoutItem)level.Items[i]).IsChecked = servers[i]?.Id == _runtime.Remote?.Id;
        };
    }

    private void ProfilesMenu(Level level)
    {
        Profile[]? profiles = null;
        level.Update = () =>
        {
            if (profiles == null || !_profiles.Items.SequenceEqual(profiles))
            {
                profiles = _profiles.Items.ToArray();
                level.ResetRows(0);
                foreach (var profile in profiles)
                    level.Items.Add(Radio(profile.Name, "tray-profiles", _ => _profiles.Select(profile.Id)));
                if (profiles.Length == 0) level.Items.Add(new MenuFlyoutItem { Text = L.Get("EmptyProfiles"), IsEnabled = false });
            }
            for (var i = 0; i < profiles.Length; i++)
                ((RadioMenuFlyoutItem)level.Items[i]).IsChecked = profiles[i].Id == _profiles.Selected?.Id;
        };
    }

    private void GroupsMenu(Level level, RuntimeController runtime)
    {
        level.Items.Add(Item(L.Get("URLTestAll"), AppIcons.TopSpeed, () =>
        {
            foreach (var group in runtime.Groups)
            {
                if (group.Selectable) _ = runtime.RunAsync(c => c.URLTest(group.Tag));
            }
        }));
        level.Items.Add(Item(L.Get("CloseAllConnections"), AppIcons.Dismiss, () => _ = runtime.RunAsync(c => c.CloseConnections())));
        level.Items.Add(new MenuFlyoutSeparator());
        string[] tags = [];
        level.Update = () =>
        {
            var groups = runtime.Groups.Where(group => group.Selectable).ToArray();
            level.Presenter.IsEnabled = runtime.Client != null && groups.Length > 0;
            if (!level.Presenter.IsEnabled) return;
            if (!groups.Select(group => group.Tag).SequenceEqual(tags))
            {
                tags = groups.Select(group => group.Tag).ToArray();
                var active = level.Items.OfType<MenuFlyoutItem>().FirstOrDefault(IsExpanded);
                if (active != null && !tags.Contains(active.Text)) CloseFrom(_levels.IndexOf(level) + 1);
                level.ResetRows(3);
                foreach (var tag in tags)
                {
                    if (active?.Text == tag) level.Items.Add(active);
                    else Branch(level, tag, child => GroupMenu(child, runtime, tag));
                }
            }
            for (var i = 0; i < groups.Length; i++)
                ((MenuFlyoutItem)level.Items[i + 3]).KeyboardAcceleratorTextOverride = runtime.SelectedOutbound(groups[i]);
        };
    }

    private void GroupMenu(Level level, RuntimeController runtime, string tag)
    {
        OutboundGroup group = default;
        level.Items.Add(Item(L.Get("URLTestAction"), AppIcons.TopSpeed, () => _ = runtime.RunAsync(c => c.URLTest(tag))));
        level.Items.Add(new MenuFlyoutSeparator());
        level.Update = () =>
        {
            group = runtime.Groups.FirstOrDefault(g => g.Tag == tag);
            level.Presenter.IsEnabled = runtime.Client != null && group.Selectable;
            if (!level.Presenter.IsEnabled) return;
            var items = group.Items ?? [];
            if (items.Length != level.Items.Count - 2)
            {
                level.ResetRows(2);
                foreach (var item in items)
                    level.Items.Add(Radio(item.Tag, "tray-group:" + tag, outbound => _ = runtime.SelectOutboundAsync(group, outbound)));
            }
            var selected = runtime.SelectedOutbound(group);
            for (var i = 0; i < items.Length; i++)
            {
                var item = items[i];
                var radio = (RadioMenuFlyoutItem)level.Items[i + 2];
                radio.Text = item.Tag;
                radio.IsChecked = item.Tag == selected;
                // WinUI only checks for accelerator text when it binds the items source.
                radio.KeyboardAcceleratorTextOverride = item.URLTestDelay > 0 ? $"{item.URLTestDelay}ms" : "\u200B";
            }
        };
    }

    private MenuFlyoutItem Item(string text, string glyph, Action click, bool closeOnInvoke = false)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = AppIcons.Create(glyph) };
        item.Click += OnInvoke(click, closeOnInvoke);
        return item;
    }

    private RadioMenuFlyoutItem Radio(string text, string group, Action<string> select, bool closeOnInvoke = false)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = group };
        item.Click += OnInvoke(() => select(item.Text), closeOnInvoke);
        return item;
    }

    private RoutedEventHandler OnInvoke(Action click, bool closeOnInvoke) => (_, _) =>
    {
        if (closeOnInvoke) Hide();
        click();
    };
}

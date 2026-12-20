using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SagerNet;
using SFW.Profiles;
using SFW.Settings;
using Windows.System;

namespace SFW.Tools;

internal sealed partial class ToolsPage
{
    private static StatusTone TunnelStateTone(string state) => state switch
    {
        "connected" => StatusTone.Good,
        "auth-pending" => StatusTone.Caution,
        "connecting" => StatusTone.Caution,
        "error" => StatusTone.Bad,
        _ => StatusTone.Neutral,
    };

    private static void FocusWhenLoaded(Control control)
    {
        control.Loaded += Focus;

        void Focus(object sender, RoutedEventArgs args)
        {
            control.Loaded -= Focus;
            control.Focus(FocusState.Programmatic);
        }
    }

    private static SettingsCard VerifyingCard() => new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                new ProgressRing { IsActive = true, Width = 16, Height = 16 },
                new TextBlock { Text = L.Get("Verifying"), VerticalAlignment = VerticalAlignment.Center },
            },
        },
    };

    private static SettingsCard MessageCard(string text, bool secondary = false) => new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Content = new TextBlock
        {
            Text = text,
            Style = secondary ? AppTheme.Style("DetailStyle") : null,
            TextWrapping = TextWrapping.Wrap,
        },
    };

    private string VpnTitle(VPNEndpointStatus endpoint) =>
        _vpnEndpoints.Any(e => e.ProtocolName == endpoint.ProtocolName && e.EndpointTag != endpoint.EndpointTag)
            ? $"{endpoint.ProtocolName}: {endpoint.EndpointTag}"
            : endpoint.ProtocolName;

    private sealed class VpnEndpointPage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly string _tag;
        private readonly ScrollViewer _scroll;
        private readonly SettingsGroup _statusGroup = new();
        private readonly StackPanel _authSection = new() { Visibility = Visibility.Collapsed };
        private readonly SettingsGroup _authGroup = new();

        private readonly record struct Row(string Label, string Value, bool Mono = false);
        private (string State, string Text) _state;
        private Row[] _rows = [];
        private string _lastError = "";
        private VPNAuthTarget? _target;
        private DispatcherTimer? _countdown;

        public override UIElement View => _scroll;

        public VpnEndpointPage(ToolsPage page, VPNEndpointStatus endpoint) : base(page.VpnTitle(endpoint))
        {
            _page = page;
            _tag = endpoint.EndpointTag;
            var root = ToolUI.PageStack();
            root.Children.Add(ToolUI.SectionHeading(L.Get("Status"), first: true));
            root.Children.Add(_statusGroup);
            _authSection.Children.Add(ToolUI.SectionHeading(L.Get("Authentication")));
            _authSection.Children.Add(_authGroup);
            root.Children.Add(_authSection);
            _scroll = ToolUI.PageScroll(root);

            _page.VpnUpdated += Refresh;
            Update(endpoint);
        }

        private void Refresh()
        {
            foreach (var endpoint in _page._vpnEndpoints)
            {
                if (endpoint.EndpointTag != _tag) continue;
                Title = _page.VpnTitle(endpoint);
                Update(endpoint);
                return;
            }
            _page.PopIfCurrent(this);
        }

        private void Update(VPNEndpointStatus endpoint)
        {
            VPNAuthTarget? target = endpoint.HasAuthChallenge ? endpoint.AuthChallenge.Target : null;
            var error = endpoint.HasAuthChallenge ? endpoint.AuthChallenge.Error : "";
            if (error.Length == 0) error = endpoint.Error.Length > 0 ? endpoint.Error : endpoint.LastError;
            if (error.Length > 0 && (error != _lastError || target != _target)) _page.ShowError(error);
            _lastError = error;
            UpdateStatus(endpoint);

            if (_target == target) return;
            _target = target;
            _countdown?.Stop();
            _countdown = null;
            _authGroup.Items.Clear();
            _authGroup.IsEnabled = true;
            _authSection.Visibility = endpoint.HasAuthChallenge ? Visibility.Visible : Visibility.Collapsed;
            if (endpoint.HasAuthChallenge) BuildChallenge(endpoint);
        }

        private void UpdateStatus(VPNEndpointStatus endpoint)
        {
            var state = (endpoint.State, endpoint.StateText);
            var info = endpoint.TunnelInfo;
            Row[] rows = endpoint.HasTunnelInfo ?
            [
                new(L.Get("Server"), info.Server),
                new(L.Get("Flavor"), info.Flavor),
                new(L.Get("Transport"), info.Transport),
                new(L.Get("Network"), info.Network),
                new(L.Get("Cipher"), info.Cipher),
                new(L.Get("Authentication"), info.AuthMethod),
                new(L.Get("LocalAddress"), info.LocalAddress, true),
                new(L.Get("RemoteAddress"), info.RemoteAddress, true),
                new("IPv4", string.Join(", ", info.IPv4), true),
                new("IPv6", string.Join(", ", info.IPv6), true),
                new("DNS", string.Join(", ", info.DNS), true),
                new("MTU", info.MTU > 0 ? info.MTU.ToString() : "", true),
                new(L.Get("Connected"), info.ConnectedSince > 0 ? ToolUI.FormatRelativeTime(info.ConnectedSince) : ""),
            ] : [];
            if (_state == state && _rows.SequenceEqual(rows)) return;
            _state = state;
            _rows = rows;
            _statusGroup.Items.Clear();
            _statusGroup.Items.Add(ToolUI.KeyValueCard(L.Get("State"), "", customValue: StatePill(TunnelStateTone(endpoint.State), endpoint.StateText)));
            foreach (var row in rows)
                if (row.Value.Length > 0) _statusGroup.Items.Add(ToolUI.KeyValueCard(row.Label, row.Value, row.Mono));
        }

        private void BuildChallenge(VPNEndpointStatus endpoint)
        {
            var challenge = endpoint.AuthChallenge;
            if (challenge.Banner.Length > 0) _authGroup.Items.Add(MessageCard(challenge.Banner, secondary: true));
            if (challenge.Message.Length > 0) _authGroup.Items.Add(MessageCard(challenge.Message));
            if (challenge.Username.Length > 0) _authGroup.Items.Add(ToolUI.KeyValueCard(L.Get("UsernameLabel"), challenge.Username));
            if (challenge.Deadline > 0) ShowCountdown(challenge.Deadline);
            if (challenge.HasForm)
                BuildForm(challenge);
            else if (challenge.HasBrowser)
                BuildBrowserAction(endpoint);
            else if (challenge.OpenURL.Length > 0)
            {
                _authGroup.Items.Add(ToolUI.ActionCard(L.Get("OpenAuthURL"), AppIcons.Open, onClick: async () =>
                {
                    try { await OpenUrlAsync(challenge.OpenURL); }
                    catch (Exception error) { _page.ShowError(error.Message); }
                }));
                _authGroup.Items.Add(ToolUI.ActionCard(L.Get("ShowAuthURLQRCode"), AppIcons.QrCode, onClick: async () =>
                {
                    try { await ProfileShare.ShowLinkAsync(_page.XamlRoot, challenge.OpenURL, L.Get("AuthURL"), showAddress: true); }
                    catch (Exception error) { _page.ShowError(error.Message); }
                }));
            }
            else if (challenge.Message.Length == 0)
                _authGroup.Items.Add(VerifyingCard());

            var cancel = ToolUI.ActionCard(L.Get("Cancel"), destructive: true);
            cancel.Click += async (_, _) =>
            {
                if (_page._signIn?.Target == challenge.Target) _page.CloseSignIn();
                await RespondAsync(challenge, cancel, client => client.CancelVPNAuthChallenge(challenge.Target));
            };
            _authGroup.Items.Add(cancel);
        }

        private void ShowCountdown(long deadline)
        {
            var expires = ToolUI.ValueText();
            _authGroup.Items.Add(ToolUI.KeyValueCard(L.Get("Expires"), "", customValue: expires));

            void Tick()
            {
                var remaining = Math.Max(0, deadline - DateTimeOffset.Now.ToUnixTimeSeconds());
                expires.Text = $"{remaining / 60}:{remaining % 60:D2}";
                if (remaining > 0) return;
                _countdown?.Stop();
                _countdown = null;
            }

            _countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _countdown.Tick += (_, _) => Tick();
            _countdown.Start();
            Tick();
        }

        private async Task RespondAsync(VPNAuthChallenge challenge, SettingsCard action, Action<CommandClient> send)
        {
            if (!_authGroup.IsEnabled || _page._client is not { } client) return;
            action.IsBusy = true;
            _authGroup.IsEnabled = false;
            try { await Task.Run(() => send(client)); }
            catch (Exception error)
            {
                if (client != _page._client || _target != challenge.Target) return;
                action.IsBusy = false;
                _authGroup.IsEnabled = true;
                _page.ShowError(error.Message);
            }
        }

        private void BuildBrowserAction(VPNEndpointStatus endpoint)
        {
            var signIn = ToolUI.ActionCard(L.Get("Continue"));
            signIn.Click += async (_, _) =>
            {
                signIn.IsEnabled = false;
                try
                {
                    if (await _page.SignInAsync(endpoint) is not { } result) return;
                    var challenge = endpoint.AuthChallenge;
                    await RespondAsync(challenge, signIn, client => client.SubmitVPNBrowserResponse(challenge.Target, result));
                }
                catch (Exception error) { _page.ShowError(error.Message); }
                finally { signIn.IsEnabled = true; }
            };
            _authGroup.Items.Add(signIn);
        }

        private void BuildForm(VPNAuthChallenge challenge)
        {
            var fields = challenge.Form.Fields;
            var submit = ToolUI.ActionCard(fields.Length == 0 ? L.Get("Continue") : L.Get("Submit"));
            var answers = new List<Func<VPNFormValue>>();

            var focused = false;
            foreach (var field in fields)
            {
                var (input, read) = FormControl(field);
                AutomationProperties.SetName(input, field.Label);
                _authGroup.Items.Add(ToolUI.ControlCard(field.Label, input));
                answers.Add(() => new VPNFormValue(field.SubmissionKey, read()));
                if (input is ComboBox) continue;
                if (!focused && field.Value.Length == 0)
                {
                    FocusWhenLoaded(input);
                    focused = true;
                }
                input.KeyDown += async (_, args) =>
                {
                    if (args.Key != VirtualKey.Enter) return;
                    args.Handled = true;
                    await SubmitAsync();
                };
            }

            Task SubmitAsync()
            {
                var values = answers.Select(read => read()).ToArray();
                return RespondAsync(challenge, submit, client => client.SubmitVPNFormResponse(challenge.Target, values));
            }

            submit.Click += async (_, _) => await SubmitAsync();
            _authGroup.Items.Add(submit);
        }

        private static (Control Input, Func<string> Read) FormControl(VPNAuthFormField field)
        {
            switch (field.Kind)
            {
                case "select":
                    var choices = new ComboBox
                    {
                        Style = AppTheme.Style("SettingsComboBoxStyle"),
                        ItemsSource = field.Options.Select(o => o.Label).ToArray(),
                        SelectedIndex = Array.FindIndex(field.Options, option => option.Value == field.Value),
                        Width = 240,
                    };
                    return (choices, () => field.Options[choices.SelectedIndex].Value);
                case "password":
                    var password = new PasswordBox { Style = AppTheme.Style("SettingsPasswordBoxStyle"), Password = field.Value };
                    return (password, () => password.Password);
                default:
                    var text = new TextBox { Style = AppTheme.Style("SettingsTextBoxStyle"), Text = field.Value };
                    return (text, () => text.Text);
            }
        }

        public override void OnNavigatedFrom() => _countdown?.Stop();
        public override void OnNavigatedTo() => _countdown?.Start();

        public override void Dispose()
        {
            _countdown?.Stop();
            _page.VpnUpdated -= Refresh;
        }
    }
}

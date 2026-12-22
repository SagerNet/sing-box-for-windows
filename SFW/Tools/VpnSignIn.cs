using System.Security.Cryptography;
using System.Text;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using SagerNet;
using Windows.Graphics;
using Windows.System;

namespace SFW.Tools;

internal sealed partial class ToolsPage
{
    private SignInWindow? _signIn;

    private async Task<VPNBrowserResult?> SignInAsync(VPNEndpointStatus endpoint)
    {
        if (_signIn != null)
        {
            if (!_signIn.IsDismissed) _signIn.Activate();
            return null;
        }
        var window = new SignInWindow(endpoint, (FrameworkElement)_window.Content);
        _signIn = window;
        try
        {
            var result = await window.RunAsync();
            return _signIn == window ? result : null;
        }
        finally
        {
            if (window == _signIn) _signIn = null;
        }
    }

    private void CloseSignIn()
    {
        var window = _signIn;
        _signIn = null;
        window?.Dismiss();
    }
}

internal sealed partial class SignInWindow : Window
{
    private static readonly SizeInt32 DefaultSize = new(980, 760);
    private static readonly string IconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico");

    private readonly VPNBrowserRequest _request;
    private readonly (string Directory, string Name) _profile;
    private readonly FrameworkElement _owner;
    private readonly WebView2 _browser = new();
    private readonly TaskCompletionSource<VPNBrowserResult?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Window> _popups = [];
    private readonly HashSet<Window> _finalPages = [];
    private readonly Dictionary<string, VPNBrowserHeader> _headers = new(StringComparer.OrdinalIgnoreCase);
    private CoreWebView2Environment? _environment;
    private CoreWebView2CookieManager? _cookies;
    private DispatcherQueueTimer? _cookieTimer;
    private bool _checkingCookies;
    private bool _closed;

    public VPNAuthTarget Target { get; }
    public bool IsDismissed => _closed;
    private bool Finished => _closed || _result.Task.IsCompleted;
    private string CookieScope => _request.Cookies.FinalURL.Length == 0 ? _request.URL : "";

    public SignInWindow(VPNEndpointStatus endpoint, FrameworkElement owner)
    {
        Target = endpoint.AuthChallenge.Target;
        _request = endpoint.AuthChallenge.Browser;
        _profile = BrowserProfile(Target.EndpointType, _request.StorageID);
        _owner = owner;
        Title = Target.EndpointTag.Length == 0 ? endpoint.ProtocolName : $"{endpoint.ProtocolName} · {Target.EndpointTag}";
        AppWindow.SetIcon(IconPath);
        AppWindow.Resize(DefaultSize);
        Content = new Grid { Children = { _browser } };
        ApplyTheme(this);
        _owner.ActualThemeChanged += OnThemeChanged;
        _browser.Loaded += Initialize;
        Closed += (_, _) =>
        {
            _closed = true;
            _owner.ActualThemeChanged -= OnThemeChanged;
            _result.TrySetResult(null);
            _cookieTimer?.Stop();
            foreach (var popup in _popups.ToArray()) popup.Close();
            _browser.Close();
        };
    }

    private void OnThemeChanged(FrameworkElement sender, object args)
    {
        foreach (var window in _popups.Prepend(this)) ApplyTheme(window);
    }

    private void ApplyTheme(Window window)
    {
        ((FrameworkElement)window.Content).RequestedTheme = _owner.ActualTheme;
        window.AppWindow.TitleBar.PreferredTheme = _owner.ActualTheme == ElementTheme.Dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
    }

    public async Task<VPNBrowserResult?> RunAsync()
    {
        Activate();
        try { return await _result.Task; }
        finally { Dismiss(); }
    }

    public void Dismiss()
    {
        if (!_closed) Close();
    }

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        _browser.Loaded -= Initialize;
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SagerNet", "SFW", _profile.Directory);
            _environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, directory, null);
            if (_closed) return;
            await _browser.EnsureCoreWebView2Async(_environment, ControllerOptions());
            if (_closed) return;
            var core = _browser.CoreWebView2;
            Attach(core, this);
            if (_request.HasCookies)
            {
                var cookies = core.CookieManager;
                var requested = _request.Cookies.Names.Concat(_request.Cookies.EarlyNames).ToHashSet(StringComparer.Ordinal);
                foreach (var cookie in await cookies.GetCookiesAsync(CookieScope))
                {
                    if (requested.Contains(cookie.Name)) cookies.DeleteCookie(cookie);
                }
                if (_closed) return;
                _cookies = cookies;
                _cookieTimer = DispatcherQueue.CreateTimer();
                _cookieTimer.Interval = TimeSpan.FromMilliseconds(250);
                _cookieTimer.Tick += (_, _) => _ = CheckCookiesAsync();
                _cookieTimer.Start();
            }
            core.Navigate(_request.URL);
        }
        catch (Exception error) { _result.TrySetException(error); }
    }

    private static (string Directory, string Name) BrowserProfile(string endpointType, string storageID)
    {
        var (directory, prefix, key) = endpointType == "openconnect"
            ? ("OpenConnect", "openconnect-", storageID)
            : ("VPN", "vpn-", $"{endpointType}:{storageID}");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];
        return (directory, prefix + hash);
    }

    private CoreWebView2ControllerOptions ControllerOptions()
    {
        var options = _environment!.CreateCoreWebView2ControllerOptions();
        options.ProfileName = _profile.Name;
        return options;
    }

    private void Attach(CoreWebView2 core, Window host)
    {
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        if (_request.HasHeaders)
        {
            var documents = new HashSet<string>(StringComparer.Ordinal);
            core.NavigationStarting += (_, e) =>
            {
                if (!e.IsRedirected) documents.Clear();
                documents.Add(e.Uri);
            };
            core.WebResourceResponseReceived += (_, e) =>
            {
                if (!Finished && documents.Contains(e.Request.Uri)) CollectHeaders(e.Response.Headers);
            };
        }
        core.NavigationStarting += (_, e) =>
        {
            _finalPages.Remove(host);
            if (AcceptCallback(e.Uri))
                e.Cancel = true;
            else if (!AllowedNavigation(e.Uri))
            {
                e.Cancel = true;
                Fail(L.Format("SignInPageBlocked", e.Uri));
            }
        };
        core.NavigationCompleted += (sender, e) =>
        {
            if (e.HttpStatusCode >= 400)
            {
                Fail(L.Format("SignInPageHTTPError", e.HttpStatusCode));
                return;
            }
            if (!e.IsSuccess)
            {
                if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Fail(L.Format("SignInPageLoadFailed", e.WebErrorStatus));
                return;
            }
            if (!_request.HasCookies) return;
            var finalURL = _request.Cookies.FinalURL;
            if (finalURL.Length > 0)
            {
                if (core.Source != finalURL) return;
                _finalPages.Add(host);
            }
            _ = CheckCookiesAsync();
        };
        core.NewWindowRequested += NewWindowRequested;
        core.WindowCloseRequested += (_, _) => host.Close();
        core.DownloadStarting += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                await Task.Yield();
                if (Finished || SaveFileDialog.PickPath(host, Path.GetFileName(e.ResultFilePath)) is not { } path)
                    e.Cancel = true;
                else
                    e.ResultFilePath = path;
            }
            catch (Exception error)
            {
                e.Cancel = true;
                await ErrorDialog.ShowAsync(host.Content.XamlRoot, L.Get("CouldntSaveFile"), error);
            }
            finally { deferral.Complete(); }
        };
        core.ProcessFailed += (_, _) => Fail(L.Get("SignInBrowserUnresponsive"));
    }

    private async void NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        var uri = args.Uri;
        if (AcceptCallback(uri)) return;
        if (!AllowedNavigation(uri))
        {
            if (Scheme(uri) is "mailto" or "tel")
                _ = Launcher.LaunchUriAsync(new Uri(uri));
            else
                Fail(L.Format("SignInPageBlocked", uri));
            return;
        }
        var deferral = args.GetDeferral();
        try
        {
            if (await OpenPopupAsync(args.WindowFeatures) is { } popup) args.NewWindow = popup;
        }
        catch (Exception error) { _result.TrySetException(error); }
        finally { deferral.Complete(); }
    }

    private async Task<CoreWebView2?> OpenPopupAsync(CoreWebView2WindowFeatures features)
    {
        var browser = new WebView2();
        var popup = new Window
        {
            Title = Title,
            Content = new Grid { Children = { browser } },
        };
        ApplyTheme(popup);
        popup.AppWindow.SetIcon(IconPath);
        var scale = Content.XamlRoot?.RasterizationScale ?? 1;
        popup.AppWindow.Resize(features.HasSize
            ? new SizeInt32((int)(features.Width * scale), (int)(features.Height * scale))
            : DefaultSize);
        var loaded = new TaskCompletionSource();
        _popups.Add(popup);
        popup.Closed += (_, _) =>
        {
            _popups.Remove(popup);
            _finalPages.Remove(popup);
            loaded.TrySetResult();
            browser.Close();
        };
        browser.Loaded += (_, _) => loaded.TrySetResult();
        popup.Activate();
        await loaded.Task;
        if (Finished || !_popups.Contains(popup)) return null;
        await browser.EnsureCoreWebView2Async(_environment, ControllerOptions());
        if (Finished || !_popups.Contains(popup)) return null;
        var core = browser.CoreWebView2;
        Attach(core, popup);
        core.DocumentTitleChanged += (_, _) => popup.Title = core.DocumentTitle;
        return core;
    }

    private bool AcceptCallback(string uri)
    {
        if (!_request.HasCallback || !_request.Callback.Prefixes.Any(prefix => uri.StartsWith(prefix, StringComparison.Ordinal)))
            return false;
        _result.TrySetResult(new VPNBrowserResult(uri, [], []));
        return true;
    }

    private static string Scheme(string uri)
    {
        var colon = uri.IndexOf(':');
        return colon > 0 ? uri[..colon].ToLowerInvariant() : "";
    }

    private static bool AllowedNavigation(string uri) => Scheme(uri) is "http" or "https" or "data" or "about" or "blob";

    private void Fail(string message) => _result.TrySetException(new InvalidOperationException(message));

    private async Task CheckCookiesAsync()
    {
        if (_cookies is not { } store || _checkingCookies || Finished) return;
        _checkingCookies = true;
        try
        {
            var request = _request.Cookies;
            IEnumerable<CoreWebView2Cookie> cookies = await store.GetCookiesAsync(CookieScope);
            if (Finished) return;
            var early = cookies.FirstOrDefault(c => request.EarlyNames.Contains(c.Name) && c.Value.Length > 0);
            if (early != null)
            {
                _result.TrySetResult(new VPNBrowserResult("", [new VPNBrowserCookie(early.Name, early.Value)], []));
                return;
            }
            if (request.FinalURL.Length > 0)
            {
                if (_finalPages.Count == 0) return;
                var preferred = await store.GetCookiesAsync(request.FinalURL);
                if (Finished || _finalPages.Count == 0) return;
                cookies = preferred.Concat(cookies);
            }
            var accepted = request.Names
                .Select(name => cookies.FirstOrDefault(c => c.Name == name && c.Value.Length > 0))
                .OfType<CoreWebView2Cookie>()
                .Select(c => new VPNBrowserCookie(c.Name, c.Value))
                .ToArray();
            if (accepted.Length == request.Names.Length)
                _result.TrySetResult(new VPNBrowserResult(request.FinalURL, accepted, []));
        }
        catch (Exception error) { _result.TrySetException(error); }
        finally { _checkingCookies = false; }
    }

    private void CollectHeaders(CoreWebView2HttpResponseHeaders headers)
    {
        var request = _request.Headers;
        var names = request.Required.Concat(request.Alternatives);
        foreach (var requested in names)
        {
            if (!headers.Contains(requested)) continue;
            var value = headers.GetHeader(requested);
            if (value.Trim().Length > 0)
                _headers[requested] = new VPNBrowserHeader(requested, [value]);
        }
        if (!request.Required.All(_headers.ContainsKey)) return;
        if (request.Alternatives.Length > 0 && !request.Alternatives.Any(_headers.ContainsKey)) return;
        var ordered = names.Where(_headers.ContainsKey).Select(name => _headers[name]).ToArray();
        _result.TrySetResult(new VPNBrowserResult("", [], ordered));
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SagerNet;
using SFW.Services;

namespace SFW.Settings;

public sealed partial class SettingsPage
{
    private bool _loadingSecurity;
    private bool _securityEnabled;

    private void InitializeCoreSettings()
    {
        DisableWarnings.IsOn = _preferences.Read("disable-deprecated-warnings") == "true";
        DisableWarnings.Toggled += (_, _) =>
        {
            _preferences.Write("disable-deprecated-warnings", DisableWarnings.IsOn);
            DeprecationPreferenceChanged?.Invoke();
        };
    }

    private async Task RefreshCacheAsync()
    {
        try
        {
            var bytes = await Task.Run(() =>
            {
                var folder = new DirectoryInfo(Preferences.CacheDirectory);
                if (!folder.Exists) return 0L;
                return folder.EnumerateFiles("*", new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
                }).Sum(file => file.Length);
            });
            CacheSize.Text = Libbox.FormatMemoryBytes(bytes);
            ClearCacheCard.Visibility = bytes > 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearCacheCard.IsEnabled = true;
        }
        catch (Exception error)
        {
            ClearCacheCard.Visibility = Visibility.Collapsed;
            CacheSize.Text = "";
            await ErrorDialog.ShowAsync(XamlRoot, L.Get("FailedToReadCacheSize"), error);
        }
    }

    private async void ClearCache(object sender, RoutedEventArgs e)
    {
        ClearCacheCard.IsEnabled = false;
        CacheSize.Text = "";
        try { await Task.Run(() => Directory.Delete(Preferences.CacheDirectory, true)); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) { Error?.Invoke(error.Message); }
        await RefreshCacheAsync();
    }

    private async Task RefreshStorageAsync()
    {
        SecuritySection.Visibility = Visibility.Collapsed;
        WorkingSize.Text = "";
        ClearWorkingCard.IsEnabled = _runtime.LocalServiceAvailable;
        if (!_runtime.LocalServiceAvailable) return;
        await Task.WhenAll(RefreshSecurityAsync(), RefreshWorkingSizeAsync());
    }

    private async Task RefreshSecurityAsync()
    {
        try
        {
            var security = await Task.Run(() =>
            {
                using var client = Libbox.NewStandaloneCommandClient()!;
                return client.GetSecuritySettings();
            });
            SecuritySection.Visibility = security.Available ? Visibility.Visible : Visibility.Collapsed;
            _loadingSecurity = true;
            InsecureMode.IsOn = _securityEnabled = security.InsecureModeEnabled;
            _loadingSecurity = false;
        }
        catch (Exception error)
        {
            await ErrorDialog.ShowAsync(XamlRoot, L.Get("FailedToLoadCoreSettings"), error);
        }
    }

    private async Task RefreshWorkingSizeAsync()
    {
        WorkingSizeSpinner.IsActive = true;
        WorkingSizeSpinner.Visibility = Visibility.Visible;
        try
        {
            var working = await Task.Run(() =>
            {
                using var client = Libbox.NewStandaloneCommandClient()!;
                return client.GetWorkingDirectory();
            });
            WorkingSize.Text = Libbox.FormatMemoryBytes(working.Size);
        }
        catch (Exception)
        {
            WorkingSize.Text = L.Get("Unavailable");
        }
        finally
        {
            WorkingSizeSpinner.IsActive = false;
            WorkingSizeSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private async void ChangeSecurity(object sender, RoutedEventArgs e)
    {
        if (_loadingSecurity || InsecureMode.IsOn == _securityEnabled) return;
        InsecureMode.IsEnabled = false;
        try
        {
            if (InsecureMode.IsOn) await WindowsService.EnableInsecureModeAsync();
            else await Task.Run(() =>
            {
                using var client = Libbox.NewStandaloneCommandClient()!;
                client.SetInsecureModeEnabled(false);
            });
        }
        catch (Exception error)
        {
            InsecureMode.IsOn = _securityEnabled;
            Error?.Invoke(error.Message);
        }
        finally
        {
            await RefreshSecurityAsync();
            InsecureMode.IsEnabled = true;
        }
    }

    private async void ClearWorking(object sender, RoutedEventArgs e)
    {
        var running = _runtime.Local.Running || _runtime.Local.Busy;
        if (running)
        {
            var confirmed = false;
            await DialogQueue.ShowAlertAsync(new AlertState(
                Title: L.Get("ServiceRunningTitle"),
                Message: L.Get("DestroyWorkingDirectoryPrompt"),
                Actions:
                [
                    new AlertAction(L.Get("StopServiceAndContinue"), AlertRole.Destructive, IsDefault: true, Perform: () => confirmed = true),
                    new AlertAction(L.Get("Cancel"), AlertRole.Cancel),
                ]), XamlRoot);
            if (!confirmed) return;
        }
        ClearWorkingCard.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                using var client = Libbox.NewStandaloneCommandClient()!;
                if (running) client.ServiceClose();
                client.DestroyWorkingDirectory();
            });
        }
        catch (Exception error) { Error?.Invoke(error.Message); }
        finally { await RefreshStorageAsync(); }
    }
}

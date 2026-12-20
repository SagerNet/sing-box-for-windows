using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SagerNet;
using SFW.Services;
using Windows.System;

namespace SFW.Updates;

public sealed partial class UpdateDialog : ContentDialog
{
    private readonly UpdateInfo _info;
    private readonly RuntimeController _runtime;
    private readonly CancellationToken _closing;
    private bool _busy;
    private bool _focused;

    internal UpdateDialog(UpdateInfo info, RuntimeController runtime, CancellationToken closing)
    {
        _info = info;
        _runtime = runtime;
        _closing = closing;
        InitializeComponent();
        Title = info.IsPrerelease ? L.Get("ANewBetaReleaseIsAvailable") : L.Get("ANewReleaseIsAvailable");
        VersionText.Text = L.Format("VersionLabel", info.VersionName) +
            (info.FileSize > 0 ? $" ({Libbox.FormatBytes(info.FileSize)})" : "");
        if (string.IsNullOrWhiteSpace(info.ReleaseNotes))
        {
            NotesScroll.Visibility = Visibility.Collapsed;
        }
        else
        {
            ReleaseNotes.Render(NotesBlock, info.ReleaseNotes);
        }
        DialogQueue.TrackRootSize(this, size => NotesScroll.MaxHeight = Math.Clamp(size.Height - 300, 80, 360));
    }

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (!_focused)
        {
            _focused = true;
            UpdateButton.Focus(FocusState.Programmatic);
        }
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (!DialogQueue.IsSuspended(this) && _busy)
        {
            args.Cancel = true;
        }
    }

    private void OnViewReleaseClick(object sender, RoutedEventArgs e)
    {
        if (Uri.TryCreate(_info.ReleaseURL, UriKind.Absolute, out var uri))
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (!_busy) DialogQueue.Close(this);
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true, L.Get("Downloading"), indeterminate: true);
        FileStream? installer = null;
        try
        {
            var progress = new Progress<int>(percent =>
            {
                if (!_busy || _closing.IsCancellationRequested) return;
                ProgressBar.IsIndeterminate = false;
                ProgressBar.Value = percent;
            });
            installer = await Task.Run(() => _info.DownloadAsync(progress, _closing), _closing);
            _closing.ThrowIfCancellationRequested();
            var path = installer.Name;

            AutomationProperties.SetName(ProgressBar, L.Get("Installing"));
            ProgressBar.IsIndeterminate = true;
            if (_runtime.LocalServiceAvailable)
            {
                var result = await Task.Run(() =>
                {
                    using var client = Libbox.NewStandaloneCommandClient()!;
                    return client.InstallUpdate(path);
                }, _closing);
                if (result != Libbox.UpdateStarted)
                {
                    SetBusy(false);
                    var confirmed = false;
                    await DialogQueue.ShowAlertAsync(new AlertState(
                        Title: result switch
                        {
                            Libbox.UpdateSignerMismatch => L.Get("SignatureMismatch"),
                            Libbox.UpdateNotNewer => L.Get("NotANewerVersion"),
                            _ => throw new InvalidOperationException(L.Get("UnknownUpdateResult")),
                        },
                        Message: L.Get("ContinueInstallation"),
                        Actions:
                        [
                            new AlertAction(L.Get("Continue"), AlertRole.Destructive, IsDefault: true, Perform: () => confirmed = true),
                            new AlertAction(L.Get("Cancel"), AlertRole.Cancel),
                        ]), XamlRoot);
                    if (!confirmed || _closing.IsCancellationRequested)
                    {
                        return;
                    }
                    SetBusy(true, L.Get("Installing"), indeterminate: true);
                    RunInstaller(path);
                }
            }
            else RunInstaller(path);
            SetBusy(false);
            DialogQueue.Close(this);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            SetBusy(false);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            SetBusy(false);
        }
        catch (Exception error)
        {
            SetBusy(false);
            if (!_closing.IsCancellationRequested)
            {
                await ErrorDialog.ShowAsync(XamlRoot, L.Get("CouldntUpdateSingBox"), error);
            }
        }
        finally
        {
            installer?.Dispose();
        }
    }

    private static void RunInstaller(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = "--updated --force-run",
            WorkingDirectory = Path.GetDirectoryName(path)!,
        }) ?? throw new InvalidOperationException(L.Get("CouldNotStartTheInstaller"));
    }

    private void SetBusy(bool busy, string stage = "", bool indeterminate = false)
    {
        _busy = busy;
        UpdateButton.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
        ProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ProgressBar.IsIndeterminate = indeterminate;
        if (!indeterminate) ProgressBar.Value = 0;
        AutomationProperties.SetName(ProgressBar, stage);
    }
}

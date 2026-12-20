using Microsoft.UI.Xaml.Controls;
using SFW.Services;
using SFW.Settings;
using SFW.Tools;

namespace SFW.Dashboard;

internal sealed partial class ServiceSetupView : UserControl
{
    private readonly RuntimeController _runtime;
    private readonly SettingsCard _action;

    public ServiceSetupView(RuntimeController runtime)
    {
        _runtime = runtime;
        _action = ToolUI.ActionCard("", onClick: Perform);
        var group = new SettingsGroup();
        group.Items.Add(_action);
        var stack = ToolUI.PageStack();
        stack.Children.Add(group);
        Content = ToolUI.PageScroll(stack);
    }

    public void Refresh()
    {
        _action.Description = _runtime.PhaseError;
        switch (_runtime.Phase)
        {
            case ServicePhase.Unavailable:
                _action.Header = L.Get("Retry");
                _action.Glyph = AppIcons.ArrowClockwise;
                break;
            case ServicePhase.NotInstalled:
                _action.Header = L.Get("InstallService");
                _action.Glyph = AppIcons.ShieldLock;
                break;
            case ServicePhase.NotRunning:
                _action.Header = L.Get("StartService");
                _action.Glyph = AppIcons.Play;
                break;
            case ServicePhase.OwnedByOtherUser:
                _action.Header = L.Get("TakeOverService");
                _action.Glyph = AppIcons.ArrowSwap;
                break;
        }
    }

    private async void Perform()
    {
        var phase = _runtime.Phase;
        if (phase == ServicePhase.Unavailable)
        {
            _runtime.Reconnect();
            return;
        }
        if (phase == ServicePhase.OwnedByOtherUser)
        {
            var confirmed = false;
            await DialogQueue.ShowAlertAsync(new AlertState(
                Title: L.Get("ServiceInUseByAnotherUser"),
                Message: L.Get("TakeOverServicePrompt"),
                Actions:
                [
                    new AlertAction(L.Get("StopServiceAndTakeOver"), AlertRole.Destructive, IsDefault: true, Perform: () => confirmed = true),
                    new AlertAction(L.Get("Cancel"), AlertRole.Cancel),
                ]), XamlRoot);
            if (!confirmed || _runtime.Phase != phase) return;
        }
        _action.IsEnabled = false;
        _action.IsBusy = true;
        try
        {
            if (phase == ServicePhase.OwnedByOtherUser) await _runtime.TakeOverAsync();
            else await _runtime.RepairAsync();
        }
        catch (Exception error)
        {
            var title = phase switch
            {
                ServicePhase.NotInstalled => L.Get("CouldntInstallService"),
                ServicePhase.NotRunning => L.Get("CouldntStartService"),
                _ => L.Get("CouldntTakeOverService"),
            };
            await ErrorDialog.ShowAsync(XamlRoot, title, error);
        }
        finally
        {
            _action.IsBusy = false;
            _action.IsEnabled = true;
        }
    }
}

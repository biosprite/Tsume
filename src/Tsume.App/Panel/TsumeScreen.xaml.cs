using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Tsume.App.ViewModels;

namespace Tsume.App.Panel;

public partial class TsumeScreen
{
    public TsumeScreen()
    {
        InitializeComponent();
        ScreenList.Configure(List);
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is PanelViewModel oldPanel)
            oldPanel.Settings.Tsume.Settled -= OnSettled;

        if (e.NewValue is PanelViewModel newPanel)
            newPanel.Settings.Tsume.Settled += OnSettled;
    }

    private void OnSettled() => Dispatcher.BeginInvoke(
        DispatcherPriority.Input, () =>
        {
            if (DataContext is not PanelViewModel panel || !panel.Settings.Tsume.IsOpen) return;
            if (Keyboard.FocusedElement is UIElement { IsVisible: true, IsEnabled: true } now && IsAncestorOf(now)) return;

            // Keep controller focus right on whichever update action replaced the button that was just pressed.
            UIElement? target = InstallButton is { IsVisible: true, IsEnabled: true } ? InstallButton
                : DownloadButton is { IsVisible: true, IsEnabled: true } ? DownloadButton
                : CancelDownloadButton is { IsVisible: true, IsEnabled: true } ? CancelDownloadButton
                : CancelCheckButton is { IsVisible: true, IsEnabled: true } ? CancelCheckButton
                : CheckButton is { IsVisible: true, IsEnabled: true } ? CheckButton
                : null;

            if (target is not null) target.Focus();
            else Controls.Screen.KeepFocus(this);
        });
}

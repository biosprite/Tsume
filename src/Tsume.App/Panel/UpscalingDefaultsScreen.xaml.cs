using System.Windows;
using Tsume.App.ViewModels;

namespace Tsume.App.Panel;

public partial class UpscalingDefaultsScreen
{
    public UpscalingDefaultsScreen()
    {
        InitializeComponent();
        ScreenList.Configure(List);

        // Toggling Auto-install disables controls while installing, which drops keyboard/controller focus.
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is PanelViewModel oldPanel) oldPanel.Upscaling.Defaults.Settled -= OnDefaultsSettled;
        if (e.NewValue is PanelViewModel newPanel) newPanel.Upscaling.Defaults.Settled += OnDefaultsSettled;
    }

    private void OnDefaultsSettled() => Controls.Screen.KeepFocus(this);
}

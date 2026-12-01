using System.Windows;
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

    private void OnSettled() => Controls.Screen.KeepFocus(this);
}

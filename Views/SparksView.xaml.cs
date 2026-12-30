using System.Windows;
using System.Windows.Controls;
using SparkDesk.Services;

namespace SparkDesk.Views;

public partial class SparksView : UserControl
{
    public SparksView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// UI-only switch between the guest empty state and the sample member preview.
    /// Wiring real account data later means replacing these two presentations' data source.
    /// </summary>
    public void SetLoggedIn(bool loggedIn)
    {
        GuestPanel.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        MemberPanel.Visibility = Visibility.Collapsed;
        ResultsPanel.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        if (!loggedIn)
        {
            ResultsPanel.SetSnapshot(null);
            SetSyncText("启动时同步一次");
        }
    }

    public void SetSnapshot(SparkSnapshot? snapshot)
    {
        ResultsPanel.SetSnapshot(snapshot);
    }

    public void SetSyncText(string text)
    {
        CadenceChipText.Text = text;
    }

    private void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.BeginInteractiveLogin();
        }
    }
}

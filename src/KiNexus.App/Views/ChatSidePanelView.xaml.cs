using System.Windows;
using System.Windows.Controls;
using KiNexus.App.ViewModels;

namespace KiNexus.App.Views;

public partial class ChatSidePanelView : UserControl
{
    public ChatSidePanelView()
    {
        InitializeComponent();
    }

    private async void OnRefreshContext(object sender, RoutedEventArgs e)
    {
        if (DataContext is ChatSessionViewModel session)
        {
            await session.RefreshContextAsync();
        }
    }
}

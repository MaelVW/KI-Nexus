using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KiNexus.App.ViewModels;

namespace KiNexus.App.Views;

/// <summary>Seitenleiste. Hier nur Tastatur: F2 = umbenennen, Entf = löschen, Enter/Esc im Namensfeld.</summary>
public partial class ChatSidebarView : UserControl
{
    public ChatSidebarView()
    {
        InitializeComponent();
    }

    private ChatListViewModel? ViewModel => DataContext as ChatListViewModel;
    private Point _dragStart;

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel?.SelectedItem is not { IsEditing: false } item || e.OriginalSource is TextBox)
        {
            return;
        }

        if (e.Key == Key.F2)
        {
            ViewModel.StartRenameCommand.Execute(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            ViewModel.DeleteCommand.Execute(item);
            e.Handled = true;
        }
    }

    private void OnRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChatListItem item } || ViewModel is null)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            ViewModel.CommitRenameCommand.Execute(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel.CancelRenameCommand.Execute(item);
            e.Handled = true;
        }
    }

    private void OnRenameLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatListItem { IsEditing: true } item })
        {
            ViewModel?.CommitRenameCommand.Execute(item);
        }
    }

    /// <summary>Sobald das Namensfeld erscheint: Fokus hinein und alles markieren.</summary>
    private void OnRenameVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } box)
        {
            // Erst wenn das Feld gezeichnet ist (Priorität "Loaded"), kann es den Fokus sicher bekommen.
            box.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                Keyboard.Focus(box);
                box.SelectAll();
            });
        }
    }

    private void OnChatDragStart(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
    }

    private void OnChatDragMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed
            || sender is not FrameworkElement { DataContext: ChatListItem item } element)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        DragDrop.DoDragDrop(element, item, DragDropEffects.Move);
    }

    private void OnProjectDragOver(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChatProjectGroupViewModel target })
        {
            return;
        }

        var dragged = e.Data.GetData(typeof(ChatListItem)) as ChatListItem;
        foreach (var group in ViewModel?.ProjectGroups ?? [])
        {
            group.IsDropTarget = dragged is not null
                                 && group == target
                                 && dragged.Chat.ProjectId != target.ProjectId;
        }

        e.Effects = dragged is not null && dragged.Chat.ProjectId != target.ProjectId
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnProjectDragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatProjectGroupViewModel target })
        {
            target.IsDropTarget = false;
        }
    }

    private async void OnProjectDrop(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatProjectGroupViewModel target }
            && e.Data.GetData(typeof(ChatListItem)) is ChatListItem item
            && ViewModel is { } viewModel)
        {
            await viewModel.MoveChatToProjectAsync(item, target);
        }

        e.Handled = true;
    }
}

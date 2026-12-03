using System.Collections.ObjectModel;
using System.IO;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core;
using KiNexus.Core.Chats;
using KiNexus.Core.Settings;

namespace KiNexus.App.ViewModels;

/// <summary>Ein Eintrag in der Seitenleiste.</summary>
public sealed partial class ChatListItem(ChatRecord chat) : ObservableObject
{
    public long Id => Chat.Id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(DateText))]
    private ChatRecord _chat = chat;

    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _editTitle = "";
    [ObservableProperty] private bool _isSelected;

    public string Title => Chat.Title;

    /// <summary>Für Screenreader: Die Chat-Liste liest den Titel vor (statt des Klassennamens).</summary>
    public override string ToString() => Title;

    /// <summary>"14:03" für heute, "Gestern", sonst das Datum.</summary>
    public string DateText
    {
        get
        {
            var date = Chat.UpdatedAt.LocalDateTime;
            return date.Date == DateTime.Today ? date.ToString("HH:mm", CultureInfo.InvariantCulture)
                : date.Date == DateTime.Today.AddDays(-1) ? "Gestern"
                : date.ToString("dd.MM.yy", CultureInfo.InvariantCulture);
        }
    }
}

public sealed partial class ChatProjectGroupViewModel(long? projectId, string name, bool isProject) : ObservableObject
{
    public long? ProjectId { get; } = projectId;
    public string Name { get; } = name;
    public bool IsProject { get; } = isProject;
    public ObservableCollection<ChatListItem> Chats { get; } = [];

    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private bool _isDropTarget;
}

/// <summary>
/// Die einklappbare Seitenleiste mit allen Chats: neu, umbenennen, löschen, suchen (Bauplan 8.2).
/// </summary>
public sealed partial class ChatListViewModel : ObservableObject
{
    private readonly ChatService _chats;
    private readonly ChatSessionViewModel _session;
    private readonly IDialogService _dialogs;
    private readonly ISettingsService _settings;
    private readonly IShellService _shell;
    private CancellationTokenSource? _searchDelay;
    private bool _selectingFromSession;

    public ChatListViewModel(ChatService chats, ChatSessionViewModel session, IDialogService dialogs, ISettingsService settings, IShellService shell)
    {
        _shell = shell;
        _chats = chats;
        _session = session;
        _dialogs = dialogs;
        _settings = settings;
        _isOpen = settings.Current.Chat.IsSidebarOpen;
        _session.ChatSaved += (_, chat) => OnChatSaved(chat);
    }

    public ObservableCollection<ChatProjectGroupViewModel> ProjectGroups { get; } = [];

    [ObservableProperty] private ChatListItem? _selectedItem;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isOpen;

    public bool IsEmpty => ProjectGroups.All(group => group.Chats.Count == 0);

    /// <summary>Beim Start: Liste laden und den zuletzt offenen Chat öffnen.</summary>
    public async Task InitializeAsync()
    {
        await ReloadAsync();
        var last = ProjectGroups.SelectMany(group => group.Chats).FirstOrDefault(i => i.Id == _settings.Current.Chat.LastChatId);
        if (last is not null)
        {
            SelectedItem = last;
        }
        else
        {
            _session.StartNewChat();
        }
    }

    [RelayCommand]
    private void NewChat()
    {
        _selectingFromSession = true;
        SelectedItem = null;
        _selectingFromSession = false;
        _session.StartNewChat();
    }

    [RelayCommand]
    private void NewChatInGroup(ChatProjectGroupViewModel? group)
    {
        _selectingFromSession = true;
        SelectedItem = null;
        _selectingFromSession = false;
        _session.StartNewChat(group?.ProjectId);
    }

    [RelayCommand]
    private void SelectChat(ChatListItem? item) => SelectedItem = item;

    [RelayCommand]
    private void ToggleSidebar() => IsOpen = !IsOpen;

    [RelayCommand]
    private void StartRename(ChatListItem item)
    {
        foreach (var other in ProjectGroups.SelectMany(group => group.Chats))
        {
            other.IsEditing = false;
        }

        item.EditTitle = item.Title;
        item.IsEditing = true;
    }

    [RelayCommand]
    private async Task CommitRenameAsync(ChatListItem item)
    {
        if (!item.IsEditing)
        {
            return;
        }

        item.IsEditing = false;
        var title = item.EditTitle.Trim();
        if (title.Length == 0 || title == item.Title)
        {
            return;
        }

        var updated = await _chats.UpdateChatAsync(item.Chat with { Title = title.Length > ChatTitles.MaxLength ? title[..ChatTitles.MaxLength] : title }, CancellationToken.None);
        item.Chat = updated;
        if (_session.Chat?.Id == updated.Id)
        {
            _session.Chat = updated;
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private void CancelRename(ChatListItem item) => item.IsEditing = false;

    [RelayCommand]
    private async Task DeleteAsync(ChatListItem item)
    {
        if (_session.IsBusy && _session.Chat?.Id == item.Id)
        {
            return;
        }

        if (!_dialogs.Confirm("Chat löschen", $"Den Chat \"{item.Title}\" mit allen Nachrichten und Bildern löschen? Das geht nicht rückgängig.", "Löschen"))
        {
            return;
        }

        await _chats.DeleteChatAsync(item.Id, CancellationToken.None);
        foreach (var group in ProjectGroups)
        {
            group.Chats.Remove(item);
        }

        OnPropertyChanged(nameof(IsEmpty));
        if (_session.Chat?.Id == item.Id)
        {
            NewChat();
        }
    }

    /// <summary>Export (Bauplan Module): als PDF (Bilder eingebettet) oder als Markdown mit Medienordner.</summary>
    [RelayCommand]
    private async Task ExportAsync(ChatListItem item)
    {
        var target = _dialogs.PickExportFile(ChatExporter.FileName(item.Title));
        if (target is null)
        {
            return;
        }

        try
        {
            var messages = await _chats.GetMessagesAsync(item.Id, CancellationToken.None);
            string message;
            if (Path.GetExtension(target).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var temp = Path.Combine(Path.GetTempPath(), "KiNexus", "export", Guid.NewGuid().ToString("N"));
                try
                {
                    var markdown = await ChatExporter.WriteMarkdownAsync(item.Chat, messages, Path.Combine(temp, "chat.md"), false, CancellationToken.None);
                    await ChatPdfPrinter.PrintAsync(markdown.MarkdownPath, target, item.Title);
                    message = $"Gespeichert als PDF:\n{target}";
                }
                finally
                {
                    try
                    {
                        Directory.Delete(temp, recursive: true);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            else
            {
                var result = await ChatExporter.WriteMarkdownAsync(item.Chat, messages, target, true, CancellationToken.None);
                message = $"Gespeichert als Markdown:\n{target}"
                    + (result.MediaFolder is null ? "" : $"\n\n{result.MediaCount} Medien im Ordner {Path.GetFileName(result.MediaFolder)} daneben.")
                    + (result.SkippedMedia > 0 ? $"\n{result.SkippedMedia} Dateien gibt es nicht mehr." : "");
            }

            if (_dialogs.Confirm("Chat exportiert", message, "Ordner öffnen"))
            {
                _shell.OpenFolder(Path.GetDirectoryName(target)!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Runtime.InteropServices.COMException or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            _dialogs.Confirm("Export fehlgeschlagen", $"Der Chat liess sich nicht exportieren: {ex.Message}", "OK");
        }
    }

    [RelayCommand]
    private async Task CreateProjectAsync()
    {
        var name = _dialogs.AskText("Neues Projekt", "Wie soll das Projekt heissen?", "");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var project = await _chats.CreateProjectAsync(name.Trim(), CancellationToken.None);
        await ReloadAsync();
        if (ProjectGroups.FirstOrDefault(group => group.ProjectId == project.Id) is { } createdGroup)
        {
            createdGroup.IsExpanded = true;
        }
    }

    [RelayCommand]
    private async Task RenameProjectAsync(ChatProjectGroupViewModel? group)
    {
        if (group is not { IsProject: true, ProjectId: not null })
        {
            return;
        }

        var name = _dialogs.AskText("Projekt umbenennen", "Neuer Projektname", group.Name);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        await _chats.UpdateProjectAsync(new ChatProject(group.ProjectId.Value, name.Trim()), CancellationToken.None);
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task DeleteProjectAsync(ChatProjectGroupViewModel? group)
    {
        if (group is not { IsProject: true, ProjectId: not null }
            || !_dialogs.Confirm("Projekt löschen", $"Das Projekt \"{group.Name}\" löschen? Die Chats bleiben erhalten und werden unter „Ohne Projekt“ einsortiert.", "Löschen"))
        {
            return;
        }

        await _chats.DeleteProjectAsync(group.ProjectId.Value, CancellationToken.None);
        if (_session.Chat is { } chat && chat.ProjectId == group.ProjectId)
        {
            _session.Chat = chat with { ProjectId = null };
        }

        await ReloadAsync();
    }

    public async Task MoveChatToProjectAsync(ChatListItem item, ChatProjectGroupViewModel group)
    {
        if (item.Chat.ProjectId == group.ProjectId)
        {
            return;
        }

        var updated = await _chats.UpdateChatAsync(item.Chat with { ProjectId = group.ProjectId }, CancellationToken.None);
        item.Chat = updated;
        if (_session.Chat?.Id == updated.Id)
        {
            _session.Chat = updated;
        }

        await ReloadAsync();
    }

    partial void OnSelectedItemChanged(ChatListItem? value)
    {
        foreach (var item in ProjectGroups.SelectMany(group => group.Chats))
        {
            item.IsSelected = item == value;
        }

        // Ein angefangenes Umbenennen wird übernommen, sobald man woanders hinklickt.
        foreach (var editing in ProjectGroups.SelectMany(group => group.Chats).Where(i => i.IsEditing && i != value).ToList())
        {
            _ = CommitRenameAsync(editing);
        }

        if (value is not null && !_selectingFromSession)
        {
            _ = _session.OpenChatAsync(value.Id);
        }
    }

    /// <summary>Suche mit kurzer Verzögerung, damit nicht bei jedem Buchstaben gesucht wird.</summary>
    partial void OnSearchTextChanged(string value)
    {
        _searchDelay?.Cancel();
        _searchDelay = new CancellationTokenSource();
        _ = SearchAfterDelayAsync(_searchDelay.Token);
    }

    partial void OnIsOpenChanged(bool value)
    {
        var settings = JsonDefaults.Clone(_settings.Current);
        settings.Chat.IsSidebarOpen = value;
        _ = _settings.SaveAsync(settings, CancellationToken.None);
    }

    private async Task SearchAfterDelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct);
            await ReloadAsync();
        }
        catch (OperationCanceledException)
        {
            // Es wurde weitergetippt.
        }
    }

    private async Task ReloadAsync()
    {
        var chats = await _chats.ListChatsAsync(SearchText, CancellationToken.None);
        var projects = await _chats.ListProjectsAsync(CancellationToken.None);
        var selectedId = SelectedItem?.Id ?? _session.Chat?.Id;
        var expandedProjects = ProjectGroups
            .Where(group => group.ProjectId is not null)
            .ToDictionary(group => group.ProjectId!.Value, group => group.IsExpanded);
        var unassignedExpanded = ProjectGroups.FirstOrDefault(group => group.ProjectId is null)?.IsExpanded ?? true;
        _selectingFromSession = true;
        ProjectGroups.Clear();

        var unassigned = new ChatProjectGroupViewModel(null, "Ohne Projekt", isProject: false)
        {
            IsExpanded = unassignedExpanded,
        };
        ProjectGroups.Add(unassigned);

        foreach (var project in projects)
        {
            var group = new ChatProjectGroupViewModel(project.Id, project.Name, isProject: true)
            {
                IsExpanded = expandedProjects.GetValueOrDefault(project.Id, true),
            };
            ProjectGroups.Add(group);
        }

        foreach (var chat in chats)
        {
            var group = chat.ProjectId is { } projectId
                ? ProjectGroups.FirstOrDefault(candidate => candidate.ProjectId == projectId)
                : unassigned;
            (group ?? unassigned).Chats.Add(new ChatListItem(chat));
        }

        SelectedItem = ProjectGroups.SelectMany(group => group.Chats).FirstOrDefault(i => i.Id == selectedId);
        _selectingFromSession = false;
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Ein Chat wurde neu angelegt oder hat einen Titel bekommen: nach oben und markieren.</summary>
    private void OnChatSaved(ChatRecord chat) => _ = ReloadAsync();
}

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using KiNexus.Core.Chats;
using KiNexus.Core.Tools;

namespace KiNexus.App.ViewModels;

/// <summary>Ein Tool zum Ein- und Ausschalten pro Chat (Seitenleiste, Bauplan W1).</summary>
public sealed partial class ToolToggleViewModel(ITool tool, Action<ToolToggleViewModel> changed) : ObservableObject
{
    public ITool Tool { get; } = tool;
    public string Name => Tool.Name;
    public string DisplayName => Tool.DisplayName;
    public string Description => Tool.ShortDescription;

    [ObservableProperty] private bool _isOn;

    /// <summary>Warum es mit dieser KI nicht geht. Leer = geht.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable))]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private string _problem = "";

    public bool IsAvailable => Problem.Length == 0;

    public string ToolTipText => IsAvailable ? Description : $"{Description}\n\nGeht gerade nicht: {Problem}";

    /// <summary>Beim Laden eines Chats ohne Rückmeldung setzen.</summary>
    private bool _silent;

    public void SetSilently(bool on)
    {
        _silent = true;
        IsOn = on;
        _silent = false;
    }

    partial void OnIsOnChanged(bool value)
    {
        if (!_silent)
        {
            changed(this);
        }
    }
}

/// <summary>Eine Gruppe im +-Menü: links die Gruppen, rechts erscheinen ihre Tools.</summary>
public sealed partial class ToolCategoryViewModel(string name, string hint, IReadOnlyList<ToolToggleViewModel> tools) : ObservableObject
{
    public string Name { get; } = name;
    public string Hint { get; } = hint;
    public IReadOnlyList<ToolToggleViewModel> Tools { get; } = tools;

    [ObservableProperty] private bool _isSelected;

    /// <summary>Gruppe pro Tool. Unbekannte Tools (z.B. neue) landen in „Recherche“.</summary>
    public static readonly IReadOnlyList<(string Name, string Hint, string[] Tools)> Groups =
    [
        ("Sinne und Medien", "Bild, Bildbearbeitung, Texterkennung, Video, Szenen, Musik, Sprechen", ["bild", "bildbearbeitung", "texterkennung", "video", "szenen", "musik", "sprechen"]),
        ("Recherche", "Websuche, Browser, PC steuern, Rechner, Code, externe Tools", ["websuche", "browser", "pc", "rechner", "code", "externe_tools"]),
        ("Gedächtnis", "Gedächtnis, Wissen, Dateien", ["gedaechtnis", "wissen", "protokoll", "dateien"]),
        ("Rezepte", "Gespeicherte Abläufe aus mehreren Tools", ["rezepte"]),
    ];

    public static IReadOnlyList<ToolCategoryViewModel> Build(IReadOnlyList<ToolToggleViewModel> tools) =>
    [
        .. Groups.Select(g => new ToolCategoryViewModel(g.Name, g.Hint,
            [.. tools.Where(t => g.Tools.Contains(t.Name) || (g.Name == "Recherche" && !Groups.Any(x => x.Tools.Contains(t.Name))))]))
            .Where(c => c.Tools.Count > 0),
    ];

    public override string ToString() => Name;
}

/// <summary>Eine Tool-Karte in einer Antwort. Standard: zugeklappt (Entscheid W1).</summary>
public sealed partial class ToolRunViewModel : ObservableObject
{
    public ToolRunViewModel(string displayName, string task)
    {
        DisplayName = displayName;
        Task = task;
        _isRunning = true;
    }

    public ToolRunViewModel(ToolRun run)
        : this(run.DisplayName, run.Task)
    {
        Finish(run);
    }

    public string DisplayName { get; }
    public string Task { get; }
    public ObservableCollection<ToolStep> Steps { get; } = [];

    /// <summary>Geänderte Dateien mit Diff: sichtbar auch bei zugeklappter Karte (wie in Claude Code).</summary>
    public ObservableCollection<FileChangeViewModel> Changes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private bool _isRunning;

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private string _result = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private bool _failed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private string _summary = "";

    /// <summary>Kopfzeile: live der letzte Schritt, danach die Zusammenfassung.</summary>
    public string Header => IsRunning
        ? $"{DisplayName} arbeitet … {(Steps.Count > 0 ? Steps[^1].Title : "")}"
        : Summary;

    public void Add(ToolStep step)
    {
        Steps.Add(step);
        AddChange(step);
        OnPropertyChanged(nameof(Header));
    }

    private void AddChange(ToolStep step)
    {
        if (step.Kind != "änderung")
        {
            return;
        }

        var lines = step.Detail.Split('\n')
            .Select(l => new DiffLineViewModel(l, l.Length == 0 ? " " : l[0] is '+' or '-' ? l[0].ToString() : l.StartsWith('…') ? "…" : " "))
            .ToList();
        Changes.Add(new FileChangeViewModel(step.Title, lines));
    }

    public void Finish(ToolRun run)
    {
        Steps.Clear();
        Changes.Clear();
        foreach (var step in run.Steps)
        {
            Steps.Add(step);
            AddChange(step);
        }

        Result = run.Result;
        Failed = run.Failed;
        Summary = run.Summary;
        IsRunning = false;
    }
}

/// <summary>Eine geänderte Datei in der Tool-Karte: Name mit +/− und die Diff-Zeilen.</summary>
public sealed record FileChangeViewModel(string Title, IReadOnlyList<DiffLineViewModel> Lines);

/// <summary>Eine Diff-Zeile. Kind: "+" neu, "-" weg, " " gleich, "…" Lücke.</summary>
public sealed record DiffLineViewModel(string Text, string Kind);

/// <summary>Ein Stück im Kontext-Balken der Seitenleiste.</summary>
public sealed record ContextPartViewModel(string Key, string Label, int Tokens, string Detail, double Share)
{
    public const double BarWidth = 268;

    public double Width => Math.Max(Tokens > 0 ? 2 : 0, Share * BarWidth);

    public string TokensText => Tokens.ToString("N0", CultureInfo.InvariantCulture).Replace(",", "'", StringComparison.Ordinal) + " Token";

    public string PercentText => string.Create(CultureInfo.InvariantCulture, $"{Share * 100:0.#} %");

    public static IReadOnlyList<ContextPartViewModel> From(ContextBreakdown breakdown) =>
        [.. breakdown.Parts.Select(p => new ContextPartViewModel(p.Key, p.Label, p.Tokens, p.Detail,
            breakdown.ContextLength <= 0 ? 0 : p.Tokens / (double)breakdown.ContextLength))];
}

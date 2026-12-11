using System.IO;
using KiNexus.Core.Paths;

namespace KiNexus.App.ViewModels;

/// <summary>
/// Tab Arena (Bauplan A0): Roboterkampf in 3D. Die Seite (three.js + Rapier) liegt neben der App in Arena\web,
/// die Ansicht zeigt sie in WebView2. Der Kampf läuft ganz in der Seite und ist deterministisch (gleicher Seed = gleicher Kampf).
/// </summary>
public sealed class ArenaViewModel(AppPaths paths) : TabViewModel("arena", "Arena", Glyphs.Game)
{
    /// <summary>Ordner mit index.html, Bibliotheken und Modellen (wird beim Bauen neben die App kopiert).</summary>
    public string WebFolder { get; } = Path.Combine(AppContext.BaseDirectory, "Arena", "web");

    /// <summary>Eigenes WebView2-Profil der Arena (getrennt vom KI-Browser).</summary>
    public string ProfileFolder { get; } = Path.Combine(paths.DataDirectory, "arena", "webview");
}

using KiNexus.Core.Mods;

namespace KiNexus.Core.Tests;

public class ModLoaderTests
{
    private static string Manifest(string id = "notizen", string game = "ki-nexus", string gameVersion = "1.22.0", string kind = "tab",
        string entry = "index.html", string extra = "") =>
        $$"""
        { "format": 1, "id": "{{id}}", "name": "Notizen", "version": "1.0.0", "game": "{{game}}", "gameVersion": "{{gameVersion}}",
          "kind": "{{kind}}", "entry": "{{entry}}"{{extra}} }
        """;

    private static string AddMod(TempDirectory temp, string folder, string? manifest, bool withEntry = true)
    {
        var dir = Directory.CreateDirectory(temp.Combine("mods", folder)).FullName;
        if (manifest is not null)
        {
            File.WriteAllText(Path.Combine(dir, "mod.json"), manifest);
        }

        if (withEntry)
        {
            File.WriteAllText(Path.Combine(dir, "index.html"), "<p>hallo</p>");
        }

        return dir;
    }

    [Fact]
    public void Scan_LoadsValidTab_WithKnownPermissionsOnly()
    {
        using var temp = new TempDirectory();
        AddMod(temp, "notizen", Manifest(extra: """, "permissions": ["ki", "root", "netz"]"""));

        var result = ModLoader.Scan(temp.Combine("mods"), "1.22.0");

        var mod = Assert.Single(result.Mods);
        Assert.Empty(result.Problems);
        Assert.Equal("Notizen", mod.Name);
        Assert.Equal(["ki", "netz"], mod.Permissions);
        Assert.False(mod.Allows("dateien"));
    }

    [Fact]
    public void Scan_ReportsBrokenMods_AndNeverThrows()
    {
        using var temp = new TempDirectory();
        AddMod(temp, "kaputt", "{ nicht json");
        AddMod(temp, "ohne", null);
        AddMod(temp, "anders", Manifest(id: "falsch"));
        AddMod(temp, "spiel", Manifest(id: "spiel", game: "lost-in-space"));
        AddMod(temp, "neu", Manifest(id: "neu", gameVersion: "9.0.0"));
        AddMod(temp, "art", Manifest(id: "art", kind: "mod"));
        AddMod(temp, "weg", Manifest(id: "weg", entry: "../aussen.html"));
        AddMod(temp, "leer", Manifest(id: "leer"), withEntry: false);

        var result = ModLoader.Scan(temp.Combine("mods"), "1.22.0");

        Assert.Empty(result.Mods);
        Assert.Equal(8, result.Problems.Count);
    }

    [Fact]
    public void Scan_IgnoresDisabledFolder_AndMissingDirectory()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("mods.aus", "notizen"));
        File.WriteAllText(temp.Combine("mods.aus", "notizen", "mod.json"), Manifest());

        var result = ModLoader.Scan(temp.Combine("mods"), "1.22.0");

        Assert.Empty(result.Mods);
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void ReadSettings_UsesDefaults_AndValidSavedValues()
    {
        using var temp = new TempDirectory();
        var dir = AddMod(temp, "notizen", Manifest(extra: """
            , "options": [
              { "id": "farbe", "type": "choice", "choices": ["hell", "dunkel"], "default": "dunkel" },
              { "id": "anzahl", "type": "number", "min": 1, "max": 50, "default": 10 },
              { "id": "aktiv", "type": "bool", "default": false }
            ]
            """));
        File.WriteAllText(Path.Combine(dir, "einstellungen.json"), """{ "farbe": "hell", "anzahl": 99, "aktiv": "ja" }""");
        var mod = Assert.Single(ModLoader.Scan(temp.Combine("mods"), "1.22.0").Mods);

        var settings = ModLoader.ReadSettings(mod);

        Assert.Equal("hell", (string?)settings["farbe"]);
        Assert.Equal(10, (int?)settings["anzahl"]);
        Assert.False((bool?)settings["aktiv"]);
    }

    [Theory]
    [InlineData("index.html", true)]
    [InlineData("daten/a.txt", true)]
    [InlineData("../x.txt", false)]
    [InlineData("daten/../../x.txt", false)]
    [InlineData("C:/Windows/win.ini", false)]
    [InlineData("", false)]
    public void ResolveInside_StaysInFolder(string relative, bool allowed)
    {
        using var temp = new TempDirectory();

        Assert.Equal(allowed, ModLoader.ResolveInside(temp.Path, relative) is not null);
    }
}

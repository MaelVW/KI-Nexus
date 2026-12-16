using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KiNexus.Core.Mods;

/// <summary>Eine Einstellung, die der Spieler für eine Erweiterung wählen kann (aus mod.json "options").</summary>
public sealed record ModOption(string Id, string Label, string Type, JsonNode? Default, double? Min, double? Max, IReadOnlyList<string> Choices);

/// <summary>Eine gültige Erweiterung (Elios-Format 1) aus mods/&lt;id&gt;/mod.json.</summary>
public sealed record ModInfo(
    string Id,
    string Name,
    string Version,
    string Author,
    string Description,
    string Kind,
    string Folder,
    string Entry,
    string? IconPath,
    IReadOnlyList<ModOption> Options,
    IReadOnlyList<string> Permissions)
{
    /// <summary>Steht dieses Recht ("netz", "ki", "dateien") in mod.json?</summary>
    public bool Allows(string permission) => Permissions.Contains(permission);
}

/// <summary>Eine Erweiterung, die nicht geladen wurde, und warum.</summary>
public sealed record ModProblem(string Folder, string Reason);

public sealed record ModScanResult(IReadOnlyList<ModInfo> Mods, IReadOnlyList<ModProblem> Problems);

/// <summary>
/// Liest Erweiterungen nach der Elios-Vorgabe (Nexus-Launcher docs/erweiterungen.md): nur &lt;KI-Nexus&gt;/mods/*/mod.json,
/// nie mods.aus/. Fehlerhafte Erweiterungen werden übersprungen und gemeldet, es fliegt nie eine Ausnahme.
/// </summary>
public static partial class ModLoader
{
    public const string GameId = "ki-nexus";
    public const string FolderName = "mods";
    public const string ManifestFile = "mod.json";
    public const string SettingsFile = "einstellungen.json";

    /// <summary>Rechte, die KI-Nexus kennt. Andere Einträge in "permissions" werden nicht freigegeben.</summary>
    public static readonly IReadOnlyList<string> KnownPermissions = ["netz", "ki", "dateien"];

    /// <summary>Arten, die KI-Nexus laden kann.</summary>
    public static readonly IReadOnlyList<string> SupportedKinds = ["tab"];

    private const long MaxManifestBytes = 256 * 1024;

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex IdPattern();

    public static ModScanResult Scan(string modsDirectory, string appVersion)
    {
        var mods = new List<ModInfo>();
        var problems = new List<ModProblem>();
        if (!Directory.Exists(modsDirectory))
        {
            return new ModScanResult(mods, problems);
        }

        string[] folders;
        try
        {
            folders = Directory.GetDirectories(modsDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(new ModProblem(modsDirectory, $"Ordner nicht lesbar: {ex.Message}"));
            return new ModScanResult(mods, problems);
        }

        foreach (var folder in folders.Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var mod = Read(folder, appVersion, out var reason);
                if (mod is null)
                {
                    problems.Add(new ModProblem(Path.GetFileName(folder), reason));
                }
                else
                {
                    mods.Add(mod);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                problems.Add(new ModProblem(Path.GetFileName(folder), ex.Message));
            }
        }

        return new ModScanResult(mods, problems);
    }

    private static ModInfo? Read(string folder, string appVersion, out string reason)
    {
        var folderName = Path.GetFileName(folder);
        var manifestPath = Path.Combine(folder, ManifestFile);
        if (!File.Exists(manifestPath))
        {
            reason = "mod.json fehlt.";
            return null;
        }

        if (new FileInfo(manifestPath).Length > MaxManifestBytes)
        {
            reason = "mod.json ist zu gross.";
            return null;
        }

        if (JsonNode.Parse(File.ReadAllText(manifestPath)) is not JsonObject json)
        {
            reason = "mod.json ist kein JSON-Objekt.";
            return null;
        }

        if (Number(json["format"]) != 1)
        {
            reason = "Nur \"format\": 1 wird unterstützt.";
            return null;
        }

        var id = Text(json["id"]);
        if (id is null || !IdPattern().IsMatch(id) || id != folderName)
        {
            reason = "\"id\" fehlt, hat ungültige Zeichen (nur a–z, 0–9, -) oder passt nicht zum Ordnernamen.";
            return null;
        }

        if (!string.Equals(Text(json["game"]), GameId, StringComparison.Ordinal))
        {
            reason = $"\"game\" ist nicht \"{GameId}\".";
            return null;
        }

        var gameVersion = Text(json["gameVersion"]);
        if (gameVersion is not null)
        {
            if (ParseVersion(gameVersion) is not { } needed)
            {
                reason = $"\"gameVersion\" \"{gameVersion}\" ist keine Version.";
                return null;
            }

            if (ParseVersion(appVersion) is { } current && needed > current)
            {
                reason = $"Braucht KI-Nexus {gameVersion} oder neuer (installiert: {appVersion}).";
                return null;
            }
        }

        var kind = Text(json["kind"]) ?? "";
        if (!SupportedKinds.Contains(kind))
        {
            reason = $"Art \"{kind}\" kann KI-Nexus nicht laden (nur: {string.Join(", ", SupportedKinds)}).";
            return null;
        }

        var entry = Text(json["entry"]) ?? "index.html";
        if (ResolveInside(folder, entry) is not { } entryPath || !File.Exists(entryPath))
        {
            reason = $"Einstiegsdatei \"{entry}\" fehlt oder liegt ausserhalb des Ordners.";
            return null;
        }

        var name = Text(json["name"]) is { Length: > 0 } n ? n : id;
        var icon = Text(json["icon"]) is { Length: > 0 } iconName && ResolveInside(folder, iconName) is { } iconPath && File.Exists(iconPath) ? iconPath : null;
        var permissions = json["permissions"] is JsonArray list
            ? list.Select(Text).Where(p => p is not null && KnownPermissions.Contains(p)).Select(p => p!).Distinct().ToList()
            : [];

        reason = "";
        return new ModInfo(id, name.Length > 40 ? name[..40] : name, Text(json["version"]) ?? "", Text(json["author"]) ?? "", Text(json["description"]) ?? "",
            kind, Path.GetFullPath(folder), entry.Replace('\\', '/'), icon, ReadOptions(json["options"]), permissions);
    }

    private static List<ModOption> ReadOptions(JsonNode? node)
    {
        var options = new List<ModOption>();
        if (node is not JsonArray array)
        {
            return options;
        }

        foreach (var item in array.OfType<JsonObject>())
        {
            var id = Text(item["id"]);
            var type = Text(item["type"]);
            if (id is null || type is not ("bool" or "number" or "choice" or "text"))
            {
                continue;
            }

            var choices = item["choices"] is JsonArray c ? c.Select(Text).Where(x => x is not null).Select(x => x!).ToList() : [];
            options.Add(new ModOption(id, Text(item["label"]) ?? id, type, item["default"]?.DeepClone(), NumberOrNull(item["min"]), NumberOrNull(item["max"]), choices));
        }

        return options;
    }

    /// <summary>
    /// Die gewählten Einstellungen: die "default"-Werte, überschrieben von einstellungen.json, soweit Typ und Grenzen stimmen.
    /// </summary>
    public static JsonObject ReadSettings(ModInfo mod)
    {
        JsonObject? saved = null;
        var path = Path.Combine(mod.Folder, SettingsFile);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= MaxManifestBytes)
            {
                saved = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            saved = null;
        }

        var result = new JsonObject();
        foreach (var option in mod.Options)
        {
            var value = saved?[option.Id] is { } chosen && Fits(option, chosen) ? chosen : option.Default;
            result[option.Id] = value?.DeepClone();
        }

        return result;
    }

    private static bool Fits(ModOption option, JsonNode value)
    {
        if (value is not JsonValue v)
        {
            return false;
        }

        return option.Type switch
        {
            "bool" => v.TryGetValue<bool>(out _),
            "number" => v.TryGetValue<double>(out var d) && (option.Min is not { } min || d >= min) && (option.Max is not { } max || d <= max),
            "choice" => v.TryGetValue<string>(out var s) && (option.Choices.Count == 0 || option.Choices.Contains(s)),
            "text" => v.TryGetValue<string>(out _),
            _ => false,
        };
    }

    /// <summary>
    /// Ein relativer Pfad innerhalb des Erweiterungsordners. Null, wenn er hinausführt (.., absolute Pfade, Laufwerke).
    /// </summary>
    public static string? ResolveInside(string folder, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':'))
        {
            return null;
        }

        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static Version? ParseVersion(string text)
    {
        var core = text.Split('+', '-')[0].Trim();
        return Version.TryParse(core.Count(c => c == '.') == 0 ? core + ".0" : core, out var version) ? version : null;
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null;

    private static double? NumberOrNull(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    private static double Number(JsonNode? node) => NumberOrNull(node) ?? double.NaN;
}

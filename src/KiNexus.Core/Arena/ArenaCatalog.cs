using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace KiNexus.Core.Arena;

/// <summary>Ergebnis der Prüfung eines Bauplans.</summary>
public sealed record ArenaCheck(IReadOnlyList<string> Errors, int Points, double Mass)
{
    public bool Ok => Errors.Count == 0;
}

/// <summary>
/// Teile-Katalog der Arena (Bauplan A1, Datei Arena\web\katalog.json). Prüft Baupläne der KI genau wie katalog.js in der Seite:
/// Teile vorhanden, Punkte und Masse im Budget, Regeln gültig. Bots sind nur Daten, nie Code.
/// </summary>
public sealed class ArenaCatalog
{
    public static readonly string[] PartKinds = ["rumpf", "antrieb", "waffe", "panzerung", "batterie", "aufrichter", "zusatz"];

    /// <summary>Teile, die ältere Baupläne noch nicht kennen, bekommen diesen Standard (wie STANDARD in katalog.js).</summary>
    private static readonly Dictionary<string, string> Defaults = new() { ["zusatz"] = "keine" };
    private static readonly string[] Flags = ["waffeBereit", "nahAnWand", "grubeOffen", "nahAnGrube", "aufDemRuecken"];

    private readonly JsonObject _root;

    public ArenaCatalog(JsonObject root) => _root = root;

    public static ArenaCatalog Load(string path) =>
        new(JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path} ist kein Katalog."));

    public int Budget => (int)_root["budget"]!;

    public double MaxMass => (double)_root["maxMasse"]!;

    public int MaxRules => (int)_root["maxRegeln"]!;

    public IReadOnlyList<string> Conditions => [.. _root["bedingungen"]!.AsArray().Select(n => (string)n!)];

    public IReadOnlyList<string> Turns => [.. _root["drehen"]!.AsArray().Select(n => (string)n!)];

    public IEnumerable<JsonObject> Parts(string kind) => _root[kind]!.AsArray().OfType<JsonObject>();

    public JsonObject? Part(string kind, string? id) => Parts(kind).FirstOrDefault(p => (string?)p["id"] == id);

    private (double Min, double Max) Range(string key)
    {
        var a = _root["frei"]![key]!.AsArray();
        return ((double)a[0]!, (double)a[1]!);
    }

    /// <summary>Prüft einen Bauplan. Modus "gleich" (nur Teile) oder "frei" (auch Grösse und Form).</summary>
    public ArenaCheck Check(JsonObject? plan, string mode)
    {
        var errors = new List<string>();
        if (plan is null)
        {
            return new ArenaCheck(["Kein Bauplan (JSON-Objekt erwartet)."], 0, 0);
        }

        var parts = new Dictionary<string, JsonObject>();
        foreach (var kind in PartKinds)
        {
            var id = Text(plan[kind]) ?? Defaults.GetValueOrDefault(kind);
            if (Part(kind, id) is { } part)
            {
                parts[kind] = part;
            }
            else
            {
                errors.Add($"{kind}: „{id}“ gibt es nicht. Erlaubt: {string.Join(", ", Parts(kind).Select(p => (string?)p["id"]))}");
            }
        }

        var name = Text(plan["name"])?.Trim() ?? "";
        if (name.Length == 0)
        {
            errors.Add("name fehlt (höchstens 24 Zeichen).");
        }

        var color = Text(plan["farbe"]) ?? "";
        if (color.Length != 7 || color[0] != '#' || !int.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            errors.Add("farbe muss so aussehen: #ff8800.");
        }

        if (errors.Count > 0)
        {
            return new ArenaCheck(errors, 0, 0);
        }

        // Rumpf, im freien Modus mit eigener Grösse (gleiche Rechnung wie katalog.js)
        var hull = parts["rumpf"];
        double l0 = (double)hull["laenge"]!, w0 = (double)hull["breite"]!, h0 = (double)hull["hoehe"]!;
        double l = l0, w = w0, h = h0;
        if (plan["form"] is JsonObject form)
        {
            if (mode != "frei")
            {
                errors.Add("form (eigene Grösse) gibt es nur in freien Matches.");
            }
            else
            {
                double Take(string key, double fallback)
                {
                    if (form[key] is null)
                    {
                        return fallback;
                    }

                    var (min, max) = Range(key);
                    var v = Number(form[key]);
                    if (v is null || v < min || v > max)
                    {
                        errors.Add(string.Create(CultureInfo.InvariantCulture, $"form.{key} muss zwischen {min} und {max} liegen."));
                        return fallback;
                    }

                    return v.Value;
                }

                l = Take("laenge", l);
                w = Take("breite", w);
                h = Take("hoehe", h);
                if ((string?)hull["form"] == "keil")
                {
                    var angle = Take("keilwinkel", 18);
                    h = Math.Min(h, Math.Tan(angle * Math.PI / 180) * l);
                }
            }
        }

        var scale = l * w * h / (l0 * w0 * h0);
        var rules = plan["verhalten"] as JsonArray;
        if (rules is null || rules.Count == 0)
        {
            errors.Add("verhalten braucht mindestens eine Regel.");
        }
        else
        {
            if (rules.Count > MaxRules)
            {
                errors.Add($"Höchstens {MaxRules} Regeln.");
            }

            for (var i = 0; i < Math.Min(rules.Count, MaxRules); i++)
            {
                CheckRule(rules[i] as JsonObject, i + 1, errors);
            }
        }

        var points = PartKinds.Sum(k => (int)parts[k]["punkte"]!);
        var mass = Math.Round((double)hull["masse"]! * scale + PartKinds.Skip(1).Sum(k => (double)parts[k]["masse"]!), 2);
        if (points > Budget)
        {
            errors.Add($"Zu teuer: {points} Punkte, erlaubt sind {Budget}.");
        }

        if (mass > MaxMass)
        {
            errors.Add(string.Create(CultureInfo.InvariantCulture, $"Zu schwer: {mass} kg, erlaubt sind {MaxMass} kg."));
        }

        return new ArenaCheck(errors, points, mass);
    }

    private void CheckRule(JsonObject? rule, int number, List<string> errors)
    {
        if (rule?["wenn"] is JsonObject when)
        {
            foreach (var key in when.Select(p => p.Key).Where(k => !Conditions.Contains(k)))
            {
                errors.Add($"Regel {number}: Bedingung „{key}“ gibt es nicht.");
            }
        }

        if (rule?["dann"] is not JsonObject then)
        {
            errors.Add($"Regel {number}: dann fehlt.");
            return;
        }

        if (Number(then["fahren"]) is not { } drive || drive < -1 || drive > 1)
        {
            errors.Add($"Regel {number}: fahren muss zwischen -1 und 1 liegen.");
        }

        if (!Turns.Contains(Text(then["drehen"]) ?? ""))
        {
            errors.Add($"Regel {number}: drehen muss eines davon sein: {string.Join(", ", Turns)}.");
        }
    }

    /// <summary>JSON-Schema für die Antwort der KI (llama.cpp erzwingt damit gültiges JSON mit erlaubten Teilen).</summary>
    public JsonObject Schema(string mode)
    {
        JsonObject Enum(string kind) => new() { ["type"] = "string", ["enum"] = new JsonArray([.. Parts(kind).Select(p => (JsonNode?)(string?)p["id"])]) };
        var bool_ = new JsonObject { ["type"] = "boolean" };
        var when = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["gegnerDistanz"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["min"] = new JsonObject { ["type"] = "number" }, ["max"] = new JsonObject { ["type"] = "number" } },
                },
                ["waffeBereit"] = bool_.DeepClone(),
                ["nahAnWand"] = bool_.DeepClone(),
                ["lebenUnter"] = new JsonObject { ["type"] = "number" },
                ["grubeOffen"] = bool_.DeepClone(),
                ["nahAnGrube"] = bool_.DeepClone(),
                ["aufDemRuecken"] = bool_.DeepClone(),
            },
        };
        var then = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["fahren"] = new JsonObject { ["type"] = "number", ["minimum"] = -1, ["maximum"] = 1 },
                ["drehen"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Turns.Select(t => (JsonNode?)t)]) },
            },
            ["required"] = new JsonArray("fahren", "drehen"),
        };
        var properties = new JsonObject
        {
            ["idee"] = new JsonObject { ["type"] = "string", ["maxLength"] = 300 },
            ["name"] = new JsonObject { ["type"] = "string", ["maxLength"] = 24 },
            ["farbe"] = new JsonObject { ["type"] = "string" },
        };
        foreach (var kind in PartKinds)
        {
            properties[kind] = Enum(kind);
        }

        var required = new JsonArray("idee", "name", "farbe", "rumpf", "antrieb", "waffe", "panzerung", "batterie", "aufrichter", "zusatz", "verhalten");
        if (mode == "frei")
        {
            properties["form"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["laenge"] = new JsonObject { ["type"] = "number" },
                    ["breite"] = new JsonObject { ["type"] = "number" },
                    ["hoehe"] = new JsonObject { ["type"] = "number" },
                    ["keilwinkel"] = new JsonObject { ["type"] = "number" },
                },
            };
        }

        properties["verhalten"] = new JsonObject
        {
            ["type"] = "array",
            ["minItems"] = 1,
            ["maxItems"] = MaxRules,
            ["items"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["wenn"] = when, ["dann"] = then }, ["required"] = new JsonArray("wenn", "dann") },
        };
        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
    }

    /// <summary>Der Katalog als kurzer Text für die Anleitung der KI.</summary>
    public string Describe(string mode)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Budget: {Budget} Punkte. Höchstgewicht: {MaxMass} kg.\n");
        foreach (var kind in PartKinds)
        {
            text.Append(kind).Append(":\n");
            foreach (var p in Parts(kind))
            {
                text.Append(CultureInfo.InvariantCulture, $"- {p["id"]}: {p["punkte"]} Punkte, {p["masse"]} kg");
                foreach (var key in new[] { "leben", "tempo", "schub", "schaden", "reichweite", "schutz", "laden" })
                {
                    if (p[key] is not null)
                    {
                        text.Append(CultureInfo.InvariantCulture, $", {key} {p[key]}");
                    }
                }

                if (p["info"] is not null)
                {
                    text.Append(". ").Append((string?)p["info"]);
                }

                text.Append('\n');
            }
        }

        if (mode == "frei")
        {
            var (l, L) = Range("laenge");
            var (b, B) = Range("breite");
            var (h, H) = Range("hoehe");
            var (k, K) = Range("keilwinkel");
            text.Append(CultureInfo.InvariantCulture,
                $"form (freiwillig): laenge {l}–{L} m, breite {b}–{B} m, hoehe {h}–{H} m, keilwinkel {k}–{K} Grad. Grösser = mehr Leben, aber schwerer.\n");
        }

        return text.ToString();
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Jede JSON-Zahl (auch ganze Zahlen wie 1), egal ob geparst oder im Code gebaut.</summary>
    private static double? Number(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
            ? double.Parse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture)
            : null;
}

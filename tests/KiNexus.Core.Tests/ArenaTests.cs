using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using KiNexus.Core.Arena;
using KiNexus.Core.Inference;

namespace KiNexus.Core.Tests;

public sealed class ArenaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ArenaCatalog Catalog()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KI-Nexus.sln")))
        {
            dir = dir.Parent;
        }

        return ArenaCatalog.Load(Path.Combine(dir!.FullName, "src", "KiNexus.App", "Arena", "web", "katalog.json"));
    }

    private static JsonObject Plan(string waffe = "flipper", string panzerung = "leicht", string rumpf = "keil") => new()
    {
        ["name"] = "Test", ["farbe"] = "#ff3b2f", ["rumpf"] = rumpf, ["antrieb"] = "stark", ["waffe"] = waffe,
        ["panzerung"] = panzerung, ["batterie"] = "klein", ["aufrichter"] = "ja",
        ["verhalten"] = new JsonArray(new JsonObject { ["wenn"] = new JsonObject(), ["dann"] = new JsonObject { ["fahren"] = 1, ["drehen"] = "zumGegner" } }),
    };

    [Fact]
    public void Check_AcceptsValidPlan_LikeTheTemplateInTheBrowser()
    {
        var check = Catalog().Check(Plan(), "gleich");
        Assert.True(check.Ok, string.Join("; ", check.Errors));
        Assert.Equal(91, check.Points); // gleich wie katalog.js für „Roter Keil“
        Assert.Equal(52, check.Mass);
    }

    [Fact]
    public void Check_RejectsTooExpensiveUnknownAndBadRules()
    {
        var catalog = Catalog();
        Assert.Contains(catalog.Check(Plan("drehbalken", "schwer", "schwer"), "gleich").Errors, e => e.StartsWith("Zu teuer", StringComparison.Ordinal));
        Assert.Contains(catalog.Check(Plan("laser"), "gleich").Errors, e => e.StartsWith("waffe:", StringComparison.Ordinal));
        var plan = Plan();
        plan["verhalten"] = new JsonArray(new JsonObject { ["wenn"] = new JsonObject { ["hack"] = true }, ["dann"] = new JsonObject { ["fahren"] = 3, ["drehen"] = "x" } });
        Assert.Equal(3, catalog.Check(plan, "gleich").Errors.Count);
        Assert.False(catalog.Check(null, "gleich").Ok);
    }

    [Fact]
    public void Check_FormOnlyInFreeMode_AndWithinRange()
    {
        var catalog = Catalog();
        var plan = Plan();
        plan["form"] = new JsonObject { ["laenge"] = 1.3 };
        Assert.Contains(catalog.Check(plan, "gleich").Errors, e => e.Contains("freien", StringComparison.Ordinal));
        Assert.True(catalog.Check(plan, "frei").Ok);
        plan["form"] = new JsonObject { ["laenge"] = 5 };
        Assert.Contains(catalog.Check(plan, "frei").Errors, e => e.StartsWith("form.laenge", StringComparison.Ordinal));
    }

    [Fact]
    public void Schema_ListsOnlyCatalogParts()
    {
        var schema = Catalog().Schema("gleich");
        var weapons = schema["properties"]!["waffe"]!["enum"]!.AsArray().Select(n => (string)n!).ToList();
        Assert.Contains("flipper", weapons);
        Assert.Null(schema["properties"]!["form"]);
        Assert.NotNull(Catalog().Schema("frei")["properties"]!["form"]);
    }

    [Fact]
    public async Task Builder_RetriesWithErrorsUntilValid()
    {
        var answers = new Queue<string>(["{\"name\":\"X\",\"farbe\":\"#112233\",\"rumpf\":\"schwer\",\"antrieb\":\"stark\",\"waffe\":\"drehbalken\",\"panzerung\":\"schwer\",\"batterie\":\"gross\",\"aufrichter\":\"ja\",\"verhalten\":[{\"wenn\":{},\"dann\":{\"fahren\":1,\"drehen\":\"zumGegner\"}}]}",
            "```json\n" + Plan().ToJsonString() + "\n```"]);
        var requests = new List<ChatRequest>();
        async IAsyncEnumerable<ChatChunk> Stream(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            requests.Add(request);
            await Task.Yield();
            yield return ChatChunk.FromText(answers.Dequeue());
        }

        var result = await new ArenaBotBuilder(Stream).BuildAsync(ArenaBotBuilder.ArenaModel(), Catalog(), "gleich", "schnell", null, null,
            TimeSpan.FromMinutes(1), Ct);
        Assert.Equal(2, result.Attempts);
        Assert.NotNull(result.Plan);
        Assert.Equal("keil", (string?)result.Plan!["rumpf"]);
        Assert.NotNull(requests[0].ResponseSchema);
        Assert.Contains(requests[1].Messages, m => m.Content.Contains("Zu teuer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Builder_GivesUpWhenTimeIsOver()
    {
        async IAsyncEnumerable<ChatChunk> Slow(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            yield return ChatChunk.FromText("{}");
        }

        var result = await new ArenaBotBuilder(Slow).BuildAsync(ArenaBotBuilder.ArenaModel(), Catalog(), "gleich", "", null, null,
            TimeSpan.FromMilliseconds(200), Ct);
        Assert.Null(result.Plan);
    }

    [Fact]
    public async Task Tactician_ParsesAnswerAndRejectsUnknownTactics()
    {
        var answers = new Queue<string>(["{\"kommentar\":\"Ab in die Grube!\",\"taktik\":\"angreifen\",\"tempo\":0.8}", "{\"kommentar\":\"x\",\"taktik\":\"fliegen\",\"tempo\":1}"]);
        async IAsyncEnumerable<ChatChunk> Stream(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Assert.NotNull(request.ResponseSchema);
            await Task.Yield();
            yield return ChatChunk.FromText(answers.Dequeue());
        }

        var tactician = new ArenaTactician(Stream);
        var situation = new JsonObject { ["zeitRest"] = 90 };
        var first = await tactician.DecideAsync(ArenaBotBuilder.ArenaModel(), "Keil", situation, Ct);
        Assert.Equal(new ArenaTactic("angreifen", 0.8, "Ab in die Grube!"), first);
        Assert.Null(await tactician.DecideAsync(ArenaBotBuilder.ArenaModel(), "Keil", situation, Ct));
    }

    [Fact]
    public async Task Network_HostRelaysMessagesBothWays()
    {
        using var host = new ArenaNetwork();
        using var client = new ArenaNetwork();
        var atHost = new TaskCompletionSource<(string, JsonObject)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var atClient = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.MessageReceived += (from, m) => atHost.TrySetResult((from, m));
        host.Disconnected += from => gone.TrySetResult(from);
        client.MessageReceived += (_, m) => atClient.TrySetResult(m);
        host.Host("Testraum", port: 0, discoveryPort: 47999);
        await client.JoinAsync("127.0.0.1", host.HostPort, Ct);

        client.Send("host", new JsonObject { ["typ"] = "eingabe", ["bot"] = 1 });
        var (from, message) = await atHost.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal("p1", from);
        Assert.Equal("eingabe", (string?)message["typ"]);

        host.Send("alle", new JsonObject { ["typ"] = "takt", ["bis"] = 8 });
        Assert.Equal(8, (int?)(await atClient.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct))["bis"]);

        client.Stop();
        Assert.Equal("p1", await gone.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public void RelayUri_BuildsWebSocketAddress()
    {
        Assert.Equal("wss://a.workers.dev/raum/K7F2QX?rolle=host", ArenaNetwork.RelayUri("https://a.workers.dev/", "K7F2QX", true).ToString());
        Assert.Equal("ws://unraid:8080/raum/K7F2QX?rolle=spieler", ArenaNetwork.RelayUri("http://unraid:8080", "K7F2QX", false).ToString());
        Assert.Matches("^[A-HJ-NP-Z2-9]{6}$", ArenaNetwork.NewCode());
    }

    /// <summary>Echter Lauf gegen einen laufenden Arena-Server: KINEXUS_ARENA_RELAY=http://127.0.0.1:8099 (server/arena-relay, node server.mjs).</summary>
    [Fact]
    public async Task RealRun_RelayHostAndPlayerExchangeMessages()
    {
        var server = Environment.GetEnvironmentVariable("KINEXUS_ARENA_RELAY");
        Assert.SkipWhen(string.IsNullOrEmpty(server), "Nur mit KINEXUS_ARENA_RELAY.");
        using var host = new ArenaNetwork();
        using var player = new ArenaNetwork();
        var atHost = new TaskCompletionSource<(string, JsonObject)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var atPlayer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.MessageReceived += (from, m) => atHost.TrySetResult((from, m));
        host.Disconnected += from => gone.TrySetResult(from);
        player.MessageReceived += (_, m) => atPlayer.TrySetResult(m);
        var code = ArenaNetwork.NewCode();

        // Erster Server ist tot: der zweite muss genommen werden.
        Assert.Equal(server, await host.RelayAsync(["http://127.0.0.1:1", server!], code, true, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ArenaNetwork().RelayAsync([server!], "ZZZZZZ", false, Ct));
        await player.RelayAsync([server!], code, false, Ct);

        player.Send("host", new JsonObject { ["typ"] = "hallo" });
        var (from, message) = await atHost.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal("p1", from);
        Assert.Equal("hallo", (string?)message["typ"]);
        host.Send("alle", new JsonObject { ["typ"] = "takt", ["bis"] = 8 });
        Assert.Equal(8, (int?)(await atPlayer.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct))["bis"]);
        player.Stop();
        Assert.Equal("p1", await gone.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public void Check_NewPartsCostTheSameAsInTheBrowser()
    {
        var plan = Plan("axt", "leicht", "mittel");
        plan["antrieb"] = "stark";
        plan["aufrichter"] = "nein";
        plan["zusatz"] = "sporne";
        var check = Catalog().Check(plan, "gleich");
        Assert.True(check.Ok, string.Join("; ", check.Errors));
        Assert.Equal(91, check.Points); // „Holzfäller“ in katalog.js
        Assert.Equal(52, check.Mass);
        plan["zusatz"] = "raketen";
        Assert.Contains(Catalog().Check(plan, "gleich").Errors, e => e.StartsWith("zusatz:", StringComparison.Ordinal));
    }

    [Fact]
    public void Repair_MakesTooExpensiveBotValidAndKeepsTheWeapon()
    {
        var plan = Plan("drehbalken", "schwer", "schwer");
        plan["batterie"] = "gross";
        plan["zusatz"] = "sporne";
        plan["farbe"] = "blau";
        plan["verhalten"] = new JsonArray(new JsonObject { ["wenn"] = new JsonObject { ["hack"] = 1 }, ["dann"] = new JsonObject { ["fahren"] = 5, ["drehen"] = "x" } });
        var catalog = Catalog();
        Assert.False(catalog.Check(plan, "gleich").Ok);
        var (fixedPlan, changes) = catalog.Repair(plan, "gleich")!.Value;
        Assert.True(catalog.Check(fixedPlan, "gleich").Ok, string.Join("; ", catalog.Check(fixedPlan, "gleich").Errors));
        Assert.Equal("drehbalken", (string?)fixedPlan["waffe"]);
        Assert.Contains("Farbe gesetzt", changes);
        Assert.NotEmpty(changes);
    }
}

using KiNexus.Core.Tools;

namespace KiNexus.Core.Tests;

public sealed class RecipeToolTests
{
    [Fact]
    public void Parse_ReadsNameDescriptionToolsAndSteps()
    {
        var recipe = RecipeTool.Parse("# Wochenbericht\nBeschreibung: Fasst die Woche zusammen\nTools: Websuche, dateien\n\n1. Suchen\n2. Speichern\n", @"C:\x\wochenbericht.md", builtIn: false);

        Assert.Equal("Wochenbericht", recipe.Name);
        Assert.Equal("wochenbericht", recipe.Id);
        Assert.Equal("Fasst die Woche zusammen", recipe.Description);
        Assert.Equal(["websuche", "dateien"], recipe.Tools);
        Assert.Equal("1. Suchen\n2. Speichern", recipe.Steps);
    }

    [Fact]
    public async Task Run_GivesStepsAndOwnRecipeReplacesBuiltIn()
    {
        var root = Directory.CreateTempSubdirectory("kinexus-rezepte-").FullName;
        try
        {
            var builtIn = Directory.CreateDirectory(Path.Combine(root, "mit")).FullName;
            var own = Directory.CreateDirectory(Path.Combine(root, "eigen")).FullName;
            File.WriteAllText(Path.Combine(builtIn, "bericht.md"), "# Bericht\nBeschreibung: alt\n\nAlte Schritte");
            File.WriteAllText(Path.Combine(own, "bericht.md"), "# Bericht\nBeschreibung: neu\nTools: websuche\n\nNeue Schritte");
            File.WriteAllText(Path.Combine(builtIn, "bild.md"), "# Bild zu Video\nBeschreibung: b\n\nBild dann Video");
            var tool = new RecipeTool(() => [builtIn, own]);

            Assert.Equal(2, tool.LoadAll().Count);
            Assert.Contains("Bericht (neu)", tool.ShortDescription);
            var result = await tool.RunAsync(new ToolInvocation(1, new KiNexus.Core.Kis.KiProfile { Id = "x", DisplayName = "x" }, "Nutze das Rezept Bericht für KI-News", []),
                new QuietHost(), TestContext.Current.CancellationToken);

            Assert.Contains("Neue Schritte", result.Text);
            Assert.Contains("websuche", result.Text);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class QuietHost : IToolHost
    {
        public IAsyncEnumerable<KiNexus.Core.Inference.ChatChunk> StreamAsync(KiNexus.Core.Inference.ChatRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> ConfirmAsync(string title, string message, string confirmText) => Task.FromResult(false);

        public void Report(ToolStep step)
        {
        }
    }
}

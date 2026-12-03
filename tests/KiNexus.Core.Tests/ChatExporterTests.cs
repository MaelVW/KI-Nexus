using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Tools;

namespace KiNexus.Core.Tests;

public sealed class ChatExporterTests
{
    [Fact]
    public async Task WriteMarkdown_CopiesMediaAndLinksRelative()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("kinexus-export-").FullName;
        try
        {
            var image = Path.Combine(folder, "quelle.png");
            await File.WriteAllBytesAsync(image, [1, 2, 3], ct);
            var chat = new ChatRecord(1, "Ferien: Plan?", "gemma", DateTimeOffset.Now, DateTimeOffset.Now, false, null);
            MessageRecord[] messages =
            [
                new() { Role = ChatRole.System, Content = "geheim" },
                new() { Role = ChatRole.User, Content = "Mach ein Bild", AttachmentPaths = [image], CreatedAt = DateTimeOffset.Now },
                new()
                {
                    Role = ChatRole.Assistant, Content = "Hier ist es.", Thinking = "Erst überlegen", CreatedAt = DateTimeOffset.Now,
                    AttachmentPaths = [image, Path.Combine(folder, "weg.png")],
                    ToolRuns = [new ToolRun { Tool = "bild", DisplayName = "Bild", Task = "Strand\nim Sommer" }],
                },
            ];
            var target = Path.Combine(folder, "out", ChatExporter.FileName(chat.Title) + ".md");

            var result = await ChatExporter.WriteMarkdownAsync(chat, messages, target, includeThinking: true, ct);
            var text = await File.ReadAllTextAsync(target, ct);

            Assert.Equal("Ferien_ Plan_.md", Path.GetFileName(target));
            Assert.Equal(1, result.MediaCount);
            Assert.Equal(1, result.SkippedMedia);
            Assert.True(File.Exists(Path.Combine(result.MediaFolder!, "001.png")));
            Assert.Contains("![Bild](Ferien_%20Plan__medien/001.png)", text);
            Assert.Contains("# Ferien: Plan?", text);
            Assert.Contains("> Tool **Bild**: Strand im Sommer", text);
            Assert.Contains("> Erst überlegen", text);
            Assert.DoesNotContain("geheim", text);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

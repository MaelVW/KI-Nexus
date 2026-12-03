using System.Globalization;
using System.Text;
using KiNexus.Core.Inference;

namespace KiNexus.Core.Chats;

/// <summary>Ergebnis eines Exports: die Markdown-Datei und der Ordner mit den Medien (null = keine Medien).</summary>
public sealed record ChatExportResult(string MarkdownPath, string? MediaFolder, int MediaCount, int SkippedMedia);

/// <summary>
/// Export (Bauplan Module): ein Chat als Markdown. Bilder, Videos und Ton werden in einen Ordner neben der Datei kopiert
/// (<c>&lt;name&gt;_medien</c>) und relativ verlinkt, damit alles zusammen weitergegeben werden kann. Das PDF macht die App daraus.
/// </summary>
public static class ChatExporter
{
    public static string MediaFolderFor(string markdownPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(markdownPath))!, Path.GetFileNameWithoutExtension(markdownPath) + "_medien");

    public static async Task<ChatExportResult> WriteMarkdownAsync(ChatRecord chat, IReadOnlyList<MessageRecord> messages, string markdownPath,
        bool includeThinking, CancellationToken ct)
    {
        var mediaFolder = MediaFolderFor(markdownPath);
        var mediaName = Path.GetFileName(mediaFolder);
        var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;

        string? Copy(string source)
        {
            if (copied.TryGetValue(source, out var known))
            {
                return known;
            }

            if (!File.Exists(source))
            {
                skipped++;
                return null;
            }

            Directory.CreateDirectory(mediaFolder);
            var name = $"{copied.Count + 1:000}{Path.GetExtension(source).ToLowerInvariant()}";
            File.Copy(source, Path.Combine(mediaFolder, name), overwrite: true);
            var link = $"{Uri.EscapeDataString(mediaName)}/{name}";
            copied[source] = link;
            return link;
        }

        var text = new StringBuilder();
        text.Append("# ").Append(chat.Title.Trim().Length > 0 ? chat.Title.Trim() : ChatRecord.DefaultTitle).Append("\n\n");
        text.Append($"*Exportiert aus KI-Nexus am {DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(chat.KiId))
        {
            text.Append($" · KI: {chat.KiId}");
        }

        text.Append("*\n\n");

        foreach (var message in messages.Where(m => m.Role is ChatRole.User or ChatRole.Assistant))
        {
            var who = message.Role == ChatRole.User ? "Du" : "KI";
            text.Append("---\n\n### ").Append(who)
                .Append(" · ").Append(message.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)).Append("\n\n");

            if (includeThinking && message.Thinking.Trim().Length > 0)
            {
                text.Append("> **Nachgedacht:**\n");
                foreach (var line in message.Thinking.Trim().Split('\n'))
                {
                    text.Append("> ").Append(line.TrimEnd('\r')).Append('\n');
                }

                text.Append('\n');
            }

            foreach (var run in message.ToolRuns)
            {
                text.Append($"> Tool **{(run.DisplayName.Length > 0 ? run.DisplayName : run.Tool)}**: {OneLine(run.Task)}{(run.Failed ? " (fehlgeschlagen)" : "")}\n\n");
            }

            if (message.Content.Trim().Length > 0)
            {
                text.Append(message.Content.Trim()).Append("\n\n");
            }

            foreach (var media in message.AttachmentPaths)
            {
                if (AttachmentStore.IsVideo(media))
                {
                    var thumbnail = AttachmentStore.ThumbnailFor(media);
                    var link = Copy(media);
                    var preview = File.Exists(thumbnail) ? Copy(thumbnail) : null;
                    if (link is not null)
                    {
                        text.Append(preview is null ? $"[Video]({link})\n\n" : $"[![Video]({preview})]({link})\n\n");
                    }
                }
                else if (Copy(media) is { } link)
                {
                    text.Append(AttachmentStore.IsAudio(media) ? $"[Ton anhören]({link})\n\n" : $"![Bild]({link})\n\n");
                }
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(markdownPath))!);
        await File.WriteAllTextAsync(markdownPath, text.ToString().TrimEnd() + "\n", new UTF8Encoding(false), ct).ConfigureAwait(false);
        return new ChatExportResult(markdownPath, copied.Count > 0 ? mediaFolder : null, copied.Count, skipped);
    }

    /// <summary>Dateiname aus dem Chat-Titel (ohne verbotene Zeichen).</summary>
    public static string FileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string([.. title.Trim().Select(c => invalid.Contains(c) ? '_' : c)]).Trim('.', ' ');
        return clean.Length == 0 ? "Chat" : clean.Length > 80 ? clean[..80].Trim() : clean;
    }

    private static string OneLine(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length > 200 ? line[..200] + " …" : line;
    }
}

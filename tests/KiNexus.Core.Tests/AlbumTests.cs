using KiNexus.Core.Video;

namespace KiNexus.Core.Tests;

public class AlbumTests
{
    private static VideoEntry Image(int index, int count, string? albumId = null, int second = 0) => new()
    {
        Id = $"b{index}",
        Kind = VideoEntry.ImageKind,
        Prompt = "Katze",
        Seed = 7,
        BatchIndex = index,
        BatchCount = count,
        AlbumId = albumId,
        CreatedAt = new DateTimeOffset(2026, 11, 12, 10, 0, second, TimeSpan.Zero).AddMilliseconds(-index),
    };

    [Fact]
    public void AlbumKey_GroupsVariants()
    {
        Assert.Equal(Image(0, 4, "album-1").AlbumKey, Image(3, 4, "album-1").AlbumKey);
        Assert.Null(Image(0, 1).AlbumKey);
        Assert.Null(new VideoEntry { Id = "v", Prompt = "x", BatchCount = 4 }.AlbumKey); // Videos nie
    }

    [Fact]
    public void AlbumKey_OlderEntriesWithoutIdUsePromptSeedAndTime()
    {
        Assert.Equal(Image(0, 2, second: 5).AlbumKey, Image(1, 2, second: 5).AlbumKey);
        Assert.NotEqual(Image(0, 2, second: 5).AlbumKey, Image(0, 2, second: 30).AlbumKey);
    }
}

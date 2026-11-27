namespace DeskBox.Tests;

public sealed class TodoAttachmentThumbnailLifecycleContractTests
{
    [Fact]
    public void ThumbnailLoad_DropsResultsFromAnEarlierReleaseGeneration()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/ViewModels/TodoAttachmentViewModel.cs"));

        Assert.Contains("private int _thumbnailGeneration;", source, StringComparison.Ordinal);
        Assert.Contains("int loadGeneration = Volatile.Read(ref _thumbnailGeneration);", source, StringComparison.Ordinal);
        Assert.Contains("BitmapImage? loadedThumbnail = await IconHelper.GetIconAsync(", source, StringComparison.Ordinal);
        Assert.Contains("if (loadGeneration == Volatile.Read(ref _thumbnailGeneration))", source, StringComparison.Ordinal);
        Assert.Contains("Interlocked.Increment(ref _thumbnailGeneration);", source, StringComparison.Ordinal);

        int load = source.IndexOf("BitmapImage? loadedThumbnail = await IconHelper.GetIconAsync(", StringComparison.Ordinal);
        int assign = source.IndexOf("Thumbnail = loadedThumbnail;", load, StringComparison.Ordinal);
        Assert.True(load >= 0 && assign > load);
    }

    [Fact]
    public void ThumbnailAttemptState_IsOnlyUpdatedForTheCurrentGeneration()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/ViewModels/TodoAttachmentViewModel.cs"));
        int finallyMarker = source.IndexOf("finally", source.IndexOf("EnsureThumbnailAsync", StringComparison.Ordinal), StringComparison.Ordinal);
        int attempted = source.IndexOf("_thumbnailLoadAttempted = Thumbnail is not null;", finallyMarker, StringComparison.Ordinal);
        int guard = source.LastIndexOf("if (loadGeneration == Volatile.Read(ref _thumbnailGeneration))", attempted, StringComparison.Ordinal);
        Assert.True(finallyMarker >= 0 && attempted > finallyMarker && guard >= 0 && guard < attempted);
    }
}

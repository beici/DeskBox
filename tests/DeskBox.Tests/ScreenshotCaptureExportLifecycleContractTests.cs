namespace DeskBox.Tests;

public sealed class ScreenshotCaptureExportLifecycleContractTests
{
    [Fact]
    public void ExportAndPin_StopAfterWindowCloseAtAsyncBoundaries()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Views/ScreenshotCaptureWindow.xaml.cs"))
            .ReplaceLineEndings("\n");

        int crop = source.IndexOf(
            "CapturedFrame frame = await Task.Run(() => ScreenCaptureService.Crop(",
            StringComparison.Ordinal);
        int cropGuard = source.IndexOf("if (_isClosed || frame.Width <= 0", crop, StringComparison.Ordinal);
        Assert.True(crop >= 0 && cropGuard > crop);

        int build = source.IndexOf("CapturedFrame? exported = await BuildExportFrameAsync(cancellationToken);", StringComparison.Ordinal);
        int exportGuard = source.IndexOf("if (_isClosed || exported is not { } frame)", build, StringComparison.Ordinal);
        Assert.True(build >= 0 && exportGuard > build);

        int encode = source.IndexOf("await ScreenCaptureService.TryEncodePngToStreamAsync(frame, stream, cancellationToken)", exportGuard, StringComparison.Ordinal);
        int clipboard = source.IndexOf("await CopyBitmapWithRetryAsync(dataPackage, cancellationToken);", encode, StringComparison.Ordinal);
        Assert.True(encode >= 0 && clipboard > encode);
        Assert.True(source.IndexOf("if (_isClosed)", encode, StringComparison.Ordinal) < clipboard);
        Assert.True(source.IndexOf("if (_isClosed)", clipboard, StringComparison.Ordinal) > clipboard);

        int picker = source.IndexOf("await FileSavePickerService.PickSaveFileAsync(", clipboard, StringComparison.Ordinal);
        int saveGuard = source.IndexOf("if (_isClosed || destinationPath is null)", picker, StringComparison.Ordinal);
        Assert.True(picker >= 0 && saveGuard > picker);

        int pinInit = source.IndexOf("await pin.InitializeAsync(", StringComparison.Ordinal);
        int pinGuard = source.IndexOf("if (_isClosed)", pinInit, StringComparison.Ordinal);
        Assert.True(pinInit >= 0 && pinGuard > pinInit);
        Assert.Contains("pin.Close();", source, StringComparison.Ordinal);
        Assert.Contains("private readonly CancellationTokenSource _exportCancellation", source, StringComparison.Ordinal);
        Assert.Contains("_exportCancellation.Cancel();", source, StringComparison.Ordinal);
        Assert.Contains("TryEncodePngAsync(frame, destinationPath, cancellationToken)", source, StringComparison.Ordinal);
        Assert.Contains("catch (OperationCanceledException) when (_exportCancellation.IsCancellationRequested)", source, StringComparison.Ordinal);
        Assert.Contains("if (!_isClosed)\n            {\n                SelectionHintText.Text", source, StringComparison.Ordinal);
        string interaction = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Views/ScreenshotCaptureWindow.Interaction.cs"));
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", interaction, StringComparison.Ordinal);
        Assert.Contains("cancellationToken)", interaction, StringComparison.Ordinal);

        string service = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/ScreenCaptureService.cs"));
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", service, StringComparison.Ordinal);
    }
}

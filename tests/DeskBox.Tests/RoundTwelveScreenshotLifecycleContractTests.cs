namespace DeskBox.Tests;

public sealed class RoundTwelveScreenshotLifecycleContractTests
{
    [Fact]
    public void ScreenshotAsyncLoads_DoNotPublishImagesAfterTheirWindowCloses()
    {
        string pin = File.ReadAllText(TestPaths.FromRepository("src/DeskBox/Views/ScreenshotPinWindow.xaml.cs"));
        int decode = pin.IndexOf("await image.SetSourceAsync(stream);", StringComparison.Ordinal);
        int pinClosed = pin.IndexOf("if (_closed)", decode, StringComparison.Ordinal);
        int publish = pin.IndexOf("PinImage.Source = image;", pinClosed, StringComparison.Ordinal);
        Assert.True(decode >= 0 && pinClosed > decode && publish > pinClosed);

        string capture = File.ReadAllText(TestPaths.FromRepository("src/DeskBox/Views/ScreenshotCaptureWindow.xaml.cs"));
        int write = capture.IndexOf("await pixels.WriteAsync(frame.Pixels);", StringComparison.Ordinal);
        int captureClosed = capture.IndexOf("if (_isClosed)", write, StringComparison.Ordinal);
        int frozenPublish = capture.IndexOf("FrozenScreenImage.Source = image;", captureClosed, StringComparison.Ordinal);
        Assert.True(write >= 0 && captureClosed > write && frozenPublish > captureClosed);
        Assert.Contains("_frozenFrame = null;", capture, StringComparison.Ordinal);
        Assert.Contains("FrozenScreenImage.Source = null;", capture, StringComparison.Ordinal);
    }
}

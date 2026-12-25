using ChordLibrary.Native;
using ChordLibrary.Shared;

namespace ChordLibrary.Native.Tests;

public sealed class NativePerformanceOutputTests
{
    private static readonly ReaderOutput Frame = new("Title", "  Sample\nText", 16, 0.25);

    [Fact]
    public void ProjectionRequiresExactlyOneEligibleDisplay()
    {
        static string? Target(params string[] available) =>
            NativePerformanceOutput.SingleTarget(available, screen => screen != "host");
        Assert.Null(Target());
        Assert.Null(Target("host"));
        Assert.Equal("projector", Target("host", "projector"));
        Assert.Null(Target("projector", "host", "audience"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SuspensionOrExitRestoresTheWindowAndDropsExternalContent(bool suspend)
    {
        var display = new Display();
        var reader = new NativePerformanceOutput(display);
        Assert.False(reader.Show(Frame, opening: true));
        Assert.False(reader.SetFullscreen(true));
        Assert.False(reader.KeepAwake);
        reader.SetActive(true);
        Assert.True(reader.KeepAwake);
        Assert.True(reader.SetFullscreen(true));
        Assert.False(reader.Show(Frame, opening: false));
        Assert.True(reader.Show(Frame, opening: true));
        Assert.Equal(Frame, display.Content);
        Assert.True(reader.Scroll(0.5));
        Assert.Equal(0.5, display.Position);

        if (suspend) reader.SetForeground(false);
        else reader.SetActive(false);
        Assert.False(reader.KeepAwake);
        Assert.False(display.Fullscreen);
        Assert.Null(display.Content);
        Assert.False(reader.Show(Frame, opening: true));
        Assert.False(reader.SetFullscreen(true));
        Assert.False(reader.Scroll(0.8));
        if (suspend) reader.SetForeground(true);
        else reader.SetActive(true);
        Assert.True(reader.KeepAwake);
        Assert.False(reader.Scroll(0.8));
        Assert.False(reader.Show(Frame with { Title = "Stale" }, opening: false));
        Assert.Equal(1, display.Opens);
        Assert.False(display.Fullscreen);
        Assert.Null(display.Content);
        Assert.True(reader.Show(Frame, opening: true));
        Assert.Equal(2, display.Opens);
    }

    [Fact]
    public void AnUpdateAfterDisconnectCannotSelectAnotherMonitor()
    {
        var display = new Display();
        var reader = new NativePerformanceOutput(display);
        reader.SetActive(true);
        Assert.True(reader.Show(Frame, opening: true));
        display.Content = null; // The OS has closed the window.
        Assert.False(reader.Show(Frame with { Title = "Next" }, opening: false));
        Assert.False(reader.Show(Frame with { Title = "Another" }, opening: false));
        Assert.Equal(1, display.Opens);
        Assert.Null(display.Content);
        Assert.True(reader.Show(Frame, opening: true)); // User reconnects.
        Assert.Equal(2, display.Opens);
        Assert.True(reader.Show(null, opening: false));
        Assert.Null(display.Content);
        Assert.False(reader.Scroll(0.5));
        Assert.False(reader.Show(Frame, opening: false));
    }

    [Fact]
    public void QueuedFrameAfterFailedScrollCannotReopenOutput()
    {
        var display = new Display();
        var reader = new NativePerformanceOutput(display);
        reader.SetActive(true);
        Assert.True(reader.Show(Frame, opening: true));
        display.Content = null;
        Assert.False(reader.Scroll(0.5));
        Assert.False(reader.Show(Frame with { Title = "Queued" }, opening: false));
        Assert.Null(display.Content);
        Assert.Equal(1, display.Opens);
        Assert.True(reader.Show(Frame, opening: true));
    }

    [Fact]
    public void UnconfirmedCloseBlocksNewFramesUntilCleanupSucceeds()
    {
        var display = new Display();
        var reader = new NativePerformanceOutput(display);
        reader.SetActive(true);
        Assert.True(reader.Show(Frame, opening: true));
        display.Failing = true;
        Assert.False(reader.Show(null, opening: false));
        Assert.False(reader.Show(Frame, opening: false));
        Assert.False(reader.Show(Frame, opening: true));
        Assert.Equal(1, display.Opens);
        display.Failing = false;
        Assert.True(reader.Show(null, opening: false));
        Assert.True(reader.Show(Frame, opening: true));
        Assert.Equal(2, display.Opens);
    }

    [Fact]
    public void DisplayFailureDoesNotBlockOtherCleanup()
    {
        var display = new Display { Failing = true };
        var reader = new NativePerformanceOutput(display);
        reader.SetActive(true);
        Assert.False(reader.SetFullscreen(true));
        Assert.False(display.Fullscreen);
        Assert.False(reader.Show(Frame, opening: true));
        Assert.Null(display.Content);
        display.Failing = false;
        Assert.True(reader.Show(Frame, opening: true));
        Assert.True(reader.SetFullscreen(true));
        display.Failing = true;
        reader.SetActive(false);
        Assert.False(display.Fullscreen);
        Assert.False(reader.KeepAwake);
    }

    [Fact]
    public void PresentationUsesBoundedFontAndProgressAndPreservesText()
    {
        var display = new Display();
        var reader = new NativePerformanceOutput(display);
        reader.SetActive(true);
        Assert.True(reader.Show(Frame with { FontSize = int.MaxValue, Progress = double.NaN }, opening: true));
        Assert.Equal(Frame with { FontSize = 24, Progress = 0 }, display.Content);
        Assert.True(reader.Show(Frame with { FontSize = 2, Progress = 2 }, opening: false));
        Assert.Equal(Frame with { FontSize = 10, Progress = 1 }, display.Content);
        Assert.True(reader.Scroll(-0.1));
        Assert.Equal(0, display.Position);
        Assert.Equal(1, display.Opens);
    }

    private sealed class Display : IReaderDisplay
    {
        public int Opens;
        public bool Fullscreen, Failing;
        public ReaderOutput? Content;
        public double Position;

        public bool SetFullscreen(bool enabled)
        {
            Fullscreen = enabled;
            if (Failing && enabled) throw new InvalidOperationException();
            return true;
        }

        public bool Show(ReaderOutput output, bool opening)
        {
            if (opening) Opens++;
            else if (Content is null) return false;
            Content = output;
            if (Failing) throw new InvalidOperationException();
            return true;
        }

        public bool Scroll(double progress)
        {
            Position = progress;
            return Content is not null;
        }

        public bool Close()
        {
            Content = null;
            if (Failing) throw new InvalidOperationException();
            return true;
        }
    }
}

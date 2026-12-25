using ChordLibrary.Shared;

namespace ChordLibrary.Native;

internal interface IReaderDisplay
{
    bool SetFullscreen(bool enabled);
    bool Show(ReaderOutput output, bool opening);
    bool Scroll(double progress);
    bool Close();
}

/// <summary>All calls run on the main thread. A suspended session must never reopen a display by itself.</summary>
internal sealed class NativePerformanceOutput(IReaderDisplay display)
{
    private bool active;
    private bool foreground = true;
    private bool projecting;
    private bool closePending;
    public bool KeepAwake => active && foreground;

    public void SetActive(bool value)
    {
        active = value;
        if (!active) Reset();
    }

    public void SetForeground(bool value)
    {
        foreground = value;
        if (!foreground) Reset();
    }

    public bool SetFullscreen(bool enabled)
    {
        if (enabled && !KeepAwake) return false;
        if (Try(() => display.SetFullscreen(enabled))) return true;
        if (enabled) Try(() => display.SetFullscreen(false));
        return false;
    }

    // With multiple eligible displays, guessing could expose the sheet on the wrong screen.
    internal static T? SingleTarget<T>(IEnumerable<T>? displays, Func<T, bool> eligible) where T : class =>
        displays?.Where(eligible).Take(2).ToArray() is [var target] ? target : null;

    public bool Show(ReaderOutput? output, bool opening)
    {
        if (output is null) return Close();
        if (!KeepAwake || (!projecting && !opening)) return false;
        if (closePending && !Close()) return false;
        var frame = output with
        {
            Progress = Fraction(output.Progress),
            FontSize = Math.Clamp(output.FontSize, 10, 24)
        };
        // Only a user action can open the display. Delayed frames must never reopen it.
        if (Try(() => display.Show(frame, opening: opening && !projecting)))
        {
            projecting = true;
            return true;
        }
        Close();
        return false;
    }

    public bool Scroll(double progress)
    {
        if (!projecting || !KeepAwake) return false;
        if (Try(() => display.Scroll(Fraction(progress)))) return true;
        Close();
        return false;
    }

    private static double Fraction(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private void Reset()
    {
        Close();
        SetFullscreen(false);
    }

    private bool Close()
    {
        projecting = false;
        closePending = !Try(display.Close);
        return !closePending;
    }

    // Windows and Android can invalidate a display between enumeration and presentation.
    internal static bool Try(Action action) => Try(() => { action(); return true; });

    internal static bool Try(Func<bool> action)
    {
        try { return action(); }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
#if ANDROID
        catch (Java.Lang.RuntimeException) { return false; }
#endif
    }
}

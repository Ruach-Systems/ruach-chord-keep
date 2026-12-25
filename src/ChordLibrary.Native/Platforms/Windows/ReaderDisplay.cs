using ChordLibrary.Shared;
using Microsoft.UI.Windowing;
using static ChordLibrary.Native.NativePerformanceOutput;
using Xaml = Microsoft.UI.Xaml;
using Controls = Microsoft.UI.Xaml.Controls;
using Window = Microsoft.UI.Xaml.Window;

namespace ChordLibrary.Native;

internal sealed class ReaderDisplay : IReaderDisplay
{
    private AppWindow? fullscreenWindow;
    private AppWindowPresenter? previousPresenter;
    private Window? output;
    private AppWindow? host, audience;
    private ulong? selectedId;
    private DisplayAreaWatcher? watcher;
    private Controls.TextBlock? heading, sheet;
    private Controls.ScrollViewer? scroller;
    private double position;

    private static AppWindow? MainWindow =>
        (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Window)?.AppWindow;

    public bool SetFullscreen(bool enabled)
    {
        if (!enabled)
        {
            if (fullscreenWindow is { } window && previousPresenter is { } previous)
                window.SetPresenter(previous);
            fullscreenWindow = null;
            previousPresenter = null;
            return true;
        }
        if (MainWindow is not { } current) return false;
        if (current.Presenter.Kind == AppWindowPresenterKind.FullScreen) return true;
        fullscreenWindow = current;
        previousPresenter = current.Presenter;
        current.SetPresenter(AppWindowPresenterKind.FullScreen);
        return true;
    }

    public bool Show(ReaderOutput frame, bool opening)
    {
        if (opening && !Open()) return false;
        if (output is null || heading is null || sheet is null || !OnSelectedScreen()) return false;
        position = frame.Progress;
        heading.Text = frame.Title;
        sheet.FontSize = frame.FontSize * 1.6;
        sheet.Text = frame.Text;
        if (opening) output.AppWindow.Show(false); // Keep keyboard and pedal focus in the MAUI window.
        return Scroll(position);
    }

    private bool Open()
    {
        if (MainWindow is not { } main || output is not null) return false;
        var current = DisplayArea.GetFromWindowId(main.Id, DisplayAreaFallback.Nearest);
        if (current is null) return false;
        var target = SingleTarget(DisplayArea.FindAll(), area => area.DisplayId.Value != current.DisplayId.Value);
        if (target is null) return false;

        var layout = new Controls.Grid
        {
            Background = Brush(0x14, 0x18, 0x21),
            Padding = new Xaml.Thickness(32, 24, 32, 24),
            IsHitTestVisible = false
        };
        layout.RowDefinitions.Add(new Controls.RowDefinition { Height = Xaml.GridLength.Auto });
        layout.RowDefinitions.Add(new Controls.RowDefinition { Height = new Xaml.GridLength(1, Xaml.GridUnitType.Star) });
        heading = new Controls.TextBlock
        {
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = Brush(0xef, 0x59, 0x67),
            TextTrimming = Xaml.TextTrimming.CharacterEllipsis,
            Margin = new Xaml.Thickness(0, 0, 0, 16)
        };
        sheet = new Controls.TextBlock
        {
            FontFamily = new Xaml.Media.FontFamily("Consolas"),
            Foreground = Brush(0xf7, 0xf3, 0xed),
            TextWrapping = Xaml.TextWrapping.NoWrap
        };
        scroller = new Controls.ScrollViewer
        {
            Content = sheet,
            HorizontalScrollBarVisibility = Controls.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Controls.ScrollBarVisibility.Hidden
        };
        sheet.SizeChanged += UpdatePosition;
        scroller.SizeChanged += UpdatePosition;
        Controls.Grid.SetRow(scroller, 1);
        layout.Children.Add(heading);
        layout.Children.Add(scroller);

        output = new Window { Title = "ChordKeep", Content = layout };
        output.Closed += OutputClosed;
        var app = output.AppWindow;
        app.IsShownInSwitchers = false;
        app.MoveAndResize(target.OuterBounds);
        app.SetPresenter(AppWindowPresenterKind.FullScreen);
        selectedId = target.DisplayId.Value;
        host = main;
        audience = app;
        host.Changed += WindowMoved;
        audience.Changed += WindowMoved;
        watcher = DisplayArea.CreateWatcher();
        watcher.Removed += MonitorRemoved;
        watcher.Start();
        return OnSelectedScreen();
    }

    private bool OnSelectedScreen() =>
        host is not null && audience is not null && selectedId is { } id
        && DisplayArea.GetFromWindowId(host.Id, DisplayAreaFallback.None) is { } main && main.DisplayId.Value != id
        && DisplayArea.GetFromWindowId(audience.Id, DisplayAreaFallback.None)?.DisplayId.Value == id;

    private void WindowMoved(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (selectedId is not null && (sender == host || sender == audience)
            && !Try(() => !args.DidPositionChange || OnSelectedScreen())) Try(Close);
    }

    private static Xaml.Media.SolidColorBrush Brush(byte r, byte g, byte b) =>
        new(global::Windows.UI.Color.FromArgb(255, r, g, b));

    private void UpdatePosition(object sender, Xaml.SizeChangedEventArgs args)
    {
        // Wait for the ScrollViewer to measure its new extent after the sheet or DPI changed.
        if (scroller is { } current)
            Try(() => current.DispatcherQueue.TryEnqueue(() =>
            {
                if (selectedId is not null && current == scroller && !Try(() => Scroll(position))) Try(Close);
            }));
    }

    public bool Scroll(double progress)
    {
        if (scroller is null || !OnSelectedScreen()) return false;
        position = progress;
        scroller.ChangeView(null, progress * scroller.ScrollableHeight, null, true);
        return true;
    }

    private void MonitorRemoved(DisplayAreaWatcher sender, DisplayArea removed) =>
        Try(() => MainThread.BeginInvokeOnMainThread(() =>
        {
            // Do not allow Windows to move an audience window onto a remaining monitor.
            if (selectedId is { } id && sender == watcher &&
                !Try(() => removed.DisplayId.Value != id && OnSelectedScreen())) Try(Close);
        }));

    private void OutputClosed(object sender, Xaml.WindowEventArgs args)
    {
        if (ReferenceEquals(sender, output)) Release();
    }

    public bool Close()
    {
        if (output is not { } window) return true;
        // Redact first. Keep the handle for a retry if the system cannot confirm closure.
        selectedId = null;
        if (heading is { } title) Try(() => title.Text = "");
        if (sheet is { } body) Try(() => body.Text = "");
        Try(() => window.Content = null);
        Try(() => window.AppWindow.Hide());
        var closed = Try(window.Close);
        if (output is null) return true; // Window.Closed already ran.
        if (!closed || !Try(() => !window.AppWindow.IsVisible)) return false;
        Release();
        return true;
    }

    private void Release()
    {
        if (output is { } window) Try(() => window.Closed -= OutputClosed);
        if (host is { } main) Try(() => main.Changed -= WindowMoved);
        if (audience is { } external) Try(() => external.Changed -= WindowMoved);
        if (sheet is { } body) Try(() => body.SizeChanged -= UpdatePosition);
        if (scroller is { } scroll) Try(() => scroll.SizeChanged -= UpdatePosition);
        output = null;
        host = audience = null;
        selectedId = null;
        heading = sheet = null;
        scroller = null;
        if (watcher is not { } current) return;
        watcher = null;
        Try(() => current.Removed -= MonitorRemoved);
        Try(current.Stop);
    }
}

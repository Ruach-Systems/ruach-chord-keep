using Android.App;
using Android.Content;
using Android.Hardware.Display;
using Android.Views;
using Android.Widget;
using AndroidX.Core.View;
using ChordLibrary.Shared;
using static ChordLibrary.Native.NativePerformanceOutput;
using Color = Android.Graphics.Color;
using Params = Android.Views.ViewGroup.LayoutParams;
using ScrollView = Android.Widget.ScrollView;
using Typeface = Android.Graphics.Typeface;
using View = Android.Views.View;

namespace ChordLibrary.Native;

internal sealed class ReaderDisplay : IReaderDisplay
{
    private WindowInsetsControllerCompat? fullscreen;
    private int previousBehavior, previousBars;
    private Presentation? output;
    private int? selectedId;
    private TextView? heading, sheet;
    private ScrollView? scroller;
    private double position;

    public bool SetFullscreen(bool enabled)
    {
        var status = WindowInsetsCompat.Type.StatusBars();
        var navigation = WindowInsetsCompat.Type.NavigationBars();
        if (!enabled)
        {
            if (fullscreen is not { } controller) return true;
            fullscreen = null;
            controller.SystemBarsBehavior = previousBehavior;
            if (previousBars != 0) controller.Show(previousBars);
            var hidden = (status | navigation) & ~previousBars;
            if (hidden != 0) controller.Hide(hidden);
            return true;
        }
        if (fullscreen is not null) return true;
        if (Platform.CurrentActivity?.Window is not { } window ||
            ViewCompat.GetRootWindowInsets(window.DecorView) is not { } insets) return false;
        if (WindowCompat.GetInsetsController(window, window.DecorView) is not { } bars) return false;
        previousBars = (insets.IsVisible(status) ? status : 0) | (insets.IsVisible(navigation) ? navigation : 0);
        previousBehavior = bars.SystemBarsBehavior;
        fullscreen = bars;
        bars.SystemBarsBehavior = WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
        bars.Hide(status | navigation);
        return true;
    }

    public bool Show(ReaderOutput frame, bool opening)
    {
        if (opening && !Open()) return false;
        if (output is null || heading is null || sheet is null || !OnSelectedScreen()) return false;
        position = frame.Progress;
        heading.Text = frame.Title;
        sheet.TextSize = frame.FontSize * 1.6f;
        sheet.Text = frame.Text;
        if (opening) output.Show();
        return Scroll(position);
    }

    private bool Open()
    {
        var host = Platform.CurrentActivity;
        if (output is not null || host?.GetSystemService(Context.DisplayService) is not DisplayManager manager ||
            host.Window?.DecorView.Display is not { } current) return false;
        var target = SingleTarget(manager.GetDisplays(DisplayManager.DisplayCategoryPresentation),
            display => display.IsValid && display.DisplayId != current.DisplayId);
        if (target is null) return false;

        output = new Presentation(host, target);
        selectedId = target.DisplayId;
        output.DismissEvent += OutputDismissed;
        output.Window?.AddFlags(WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchable);
        // Presentation.Context has the external display's own density and dimensions.
        var context = output.Context;
        var unit = (int)Math.Round(8 * (context.Resources?.DisplayMetrics?.Density ?? 1));
        var layout = new LinearLayout(context) { Orientation = Orientation.Vertical };
        layout.SetPadding(4 * unit, 3 * unit, 4 * unit, 3 * unit);
        layout.SetBackgroundColor(Color.Rgb(0x14, 0x18, 0x21));
        heading = new TextView(context) { TextSize = 24, Typeface = Typeface.DefaultBold };
        heading.SetSingleLine(true);
        heading.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        heading.SetTextColor(Color.Rgb(0xef, 0x59, 0x67));
        heading.SetPadding(0, 0, 0, 2 * unit);
        sheet = new TextView(context) { Typeface = Typeface.Monospace };
        sheet.SetHorizontallyScrolling(true);
        sheet.SetLineSpacing(0, 1.25f);
        sheet.SetTextColor(Color.Rgb(0xf7, 0xf3, 0xed));
        scroller = new ScrollView(context) { VerticalScrollBarEnabled = false };
        scroller.AddView(sheet, Params.MatchParent, Params.WrapContent);
        scroller.LayoutChange += UpdatePosition;
        sheet.LayoutChange += UpdatePosition;
        layout.AddView(heading, Params.MatchParent, Params.WrapContent);
        layout.AddView(scroller, new LinearLayout.LayoutParams(Params.MatchParent, 0, 1));
        output.SetContentView(layout);
        return true;
    }

    private bool OnSelectedScreen() =>
        selectedId is { } id && output?.Display is { IsValid: true } target && target.DisplayId == id
        && Platform.CurrentActivity?.Window?.DecorView.Display is { } host && host.DisplayId != id;

    private void UpdatePosition(object? sender, View.LayoutChangeEventArgs args)
    {
        if (selectedId is not null && (sender == sheet || sender == scroller)
            && !Try(() => output?.IsShowing != true || Scroll(position))) Try(Close);
    }

    public bool Scroll(double progress)
    {
        if (output?.IsShowing != true || scroller is null || sheet is null || !OnSelectedScreen()) return false;
        position = progress;
        scroller.ScrollTo(0, (int)Math.Round(progress * Math.Max(0, sheet.Height - scroller.Height)));
        return true;
    }

    // Android dismisses a Presentation when its display is disconnected.
    private void OutputDismissed(object? sender, EventArgs args)
    {
        if (sender == output) Release();
    }

    public bool Close()
    {
        if (output is not { } presentation) return true;
        selectedId = null;
        if (heading is { } title) Try(() => title.Text = "");
        if (sheet is { } body) Try(() => body.Text = "");
        Try(presentation.Hide);
        var dismissed = Try(presentation.Dismiss);
        if (output is null) return true;
        if (!dismissed || !Try(() => !presentation.IsShowing)) return false;
        Release();
        return true;
    }

    private void Release()
    {
        if (output is { } presentation) Try(() => presentation.DismissEvent -= OutputDismissed);
        if (sheet is { } body) Try(() => body.LayoutChange -= UpdatePosition);
        if (scroller is { } scroll) Try(() => scroll.LayoutChange -= UpdatePosition);
        output = null;
        selectedId = null;
        heading = sheet = null;
        scroller = null;
    }
}

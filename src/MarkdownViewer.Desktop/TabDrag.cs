using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace MarkdownViewer.Desktop;

// A tab that reports the presses that may start a drag. TabViewItem changes to a faded drag look by itself
// once a pressed pointer moves, so its move handling is left out: here a dragged tab keeps its look.
// App.xaml names this type so that XAML knows its base type and gives it the default TabViewItem style.
public sealed partial class DocumentTab : TabViewItem
{
    protected override void OnPointerPressed(PointerRoutedEventArgs args)
    {
        base.OnPointerPressed(args);
        TabDrag.Press(this, args);
    }

    protected override void OnPointerMoved(PointerRoutedEventArgs args) => TabDrag.Move(this, args);
}

// Drags a tab as Chrome does (44, 45): it follows the pointer in its strip while the others make way, tears
// out into a window that follows the pointer, and drops into the tab strip of another window. The only tab of
// a window has nothing to change places with, so it takes its window along at once (49).
//
// WinUI's own tear-out (TabView.CanTearOutTabs) asks for a window on every press of a tab and activates it,
// which an app cannot prevent, so the reading window's shadow flickered on every click. It also draws no
// tab under the pointer. TabView still owns the strip, its layout, selection, scrolling and keyboard reordering.
//
// The window the drag started in holds the pointer until the end, even when its last tab has left. A press
// already delivered to the app cannot be handed to the window move loop of Windows, so windows are moved here.
internal sealed class TabDrag
{
    // How far above or below its strip a tab is pulled before it leaves (45).
    private const double LeaveDistance = 24;
    // The space TabView's add button takes after the last tab.
    private const double AddButton = 48;
    // WinUI's ControlFastAnimationDuration.
    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(167);
    private static readonly TimeSpan ScrollInterval = TimeSpan.FromMilliseconds(300);

    private static TabDrag? current;
    private static DocumentTab? pressed;
    private static PointInt32 pressedAt;

    private readonly MainWindow source;
    private readonly DocumentView view;
    // Another one in each window.
    private TabViewItem tab => view.Tab;
    // Where the tab is held: a share of its width, which differs between windows, and DIPs from its top.
    private readonly double grabX, grabY;
    private readonly Dictionary<TabViewItem, double> offsets = [];
    private readonly HashSet<ItemsControl> still = [];
    private MainWindow host;
    // The window that follows the pointer. It is kept, cloaked, while the tab is in a strip.
    private MainWindow? carrier;
    // A strip that already lay under the pointer, behind the window, when the drag began. It takes the tab only
    // after the pointer has been elsewhere: windows on top of each other would otherwise merge at once (49).
    private MainWindow? behind;
    private bool floating, busy, raised;
    // A window appears, or gives way to the one its tab went to, once the tab has been drawn there.
    private int framesToSettle;
    // A page closes at once, a frame or two before XAML draws what replaces it, and the window backdrop would
    // show through meanwhile. The page to be left in the window is therefore shown first.
    private int framesToLeave;
    private long lastScroll;

    internal static void Press(DocumentTab tab, PointerRoutedEventArgs args)
    {
        pressed = null;
        if (current is not null || args.Pointer.PointerDeviceType == PointerDeviceType.Touch) return;
        if (!args.GetCurrentPoint(tab).Properties.IsLeftButtonPressed) return;
        pressed = tab;
        GetCursorPos(out pressedAt);
    }

    internal static void Move(DocumentTab tab, PointerRoutedEventArgs args)
    {
        if (pressed != tab || current is not null) return;
        if (!args.GetCurrentPoint(tab).Properties.IsLeftButtonPressed) { pressed = null; return; }
        GetCursorPos(out var at);
        // The distance TabView itself waits for: twice the system's drag size.
        int slackX = 2 * GetSystemMetrics(SM_CXDRAG), slackY = 2 * GetSystemMetrics(SM_CYDRAG);
        int movedX = at.X - pressedAt.X, movedY = at.Y - pressedAt.Y;
        if (Math.Abs(movedX) <= slackX && Math.Abs(movedY) <= slackY) return;
        pressed = null;
        if (tab.Tag is not DocumentView view || !view.Owner.TabsShown) return;
        tab.ReleasePointerCaptures();
        if (!view.Owner.Strip.CapturePointer(args.Pointer)) return;
        // A window sets off from where it stands instead of making up for the distance waited for.
        var held = view.Owner.Strip.TabItems.Count > 1 ? pressedAt : new PointInt32(
            pressedAt.X + Math.Clamp(movedX, -slackX, slackX), pressedAt.Y + Math.Clamp(movedY, -slackY, slackY));
        current = new TabDrag(view, held);
        current.Track();
    }

    // Ends a drag where it stands, as releasing the pointer does.
    internal static bool Finish()
    {
        if (current is not { } drag) return false;
        drag.End();
        return true;
    }

    private TabDrag(DocumentView view, PointInt32 held)
    {
        this.view = view;
        source = host = view.Owner;
        source.Strip.SelectedItem = tab;
        var grab = source.FromScreen(held);
        grabX = (grab.X - Slot(tab, source)) / tab.ActualWidth;
        grabY = grab.Y - tab.TransformToVisual(source.Strip).TransformPoint(default).Y;
        source.Strip.PointerMoved += PointerMoved;
        source.Strip.PointerReleased += PointerEnded;
        source.Strip.PointerCaptureLost += CaptureLost;
        CompositionTarget.Rendering += Rendering;
        Canvas.SetZIndex(tab, 1);
        // Esc reaches the window through the tab, not through the page.
        tab.Focus(FocusState.Pointer);
    }

    private void PointerMoved(object sender, PointerRoutedEventArgs args) => Track();
    private void PointerEnded(object sender, PointerRoutedEventArgs args) => End();

    // The tab gave the pointer to the strip when the drag began, and that loss is reported here too.
    private void CaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (source.Strip.PointerCaptures is not { Count: > 0 }) End();
    }

    private void Rendering(object? sender, object args)
    {
        if (framesToSettle > 0 && --framesToSettle == 0) Settle();
        if (framesToLeave > 1) framesToLeave--;
        Track();
    }

    private void Track()
    {
        if (busy || current != this) return;
        busy = true;
        try
        {
            if (host.IsClosed || view.Owner != host) { End(); return; }
            GetCursorPos(out var at);
            if (floating)
            {
                var target = WindowUnder(at) is { } window && window.StripContains(at, 0) ? window : null;
                if (target != behind) behind = null;
                if (target is not null && behind is null) Join(target, at);
                else Follow(at);
            }
            else if (host.Strip.TabItems.Count > 1 && host.StripContains(at, LeaveDistance))
            {
                if (framesToLeave > 0) host.ShowNeighbor(null);
                framesToLeave = 0;
                Slide(at);
            }
            else Leave(at);
        }
        finally { busy = false; }
    }

    // Places the tab under the pointer in its strip and moves the tabs it has passed the middle of.
    private void Slide(PointInt32 at)
    {
        var items = host.Strip.TabItems;
        double width = tab.ActualWidth, slot = Slot(tab, host);
        int index = items.IndexOf(tab), last = items.Count - 1;
        var (left, right) = host.StripViewport(width);
        double wanted = host.FromScreen(at).X - grabX * width;
        double first = slot - index * width, end = slot + (last - index) * width;
        bool overflow = first < left - 1 || end + width > right + 1;
        // With room to spare the tab may go past the last place, up to where the add button still fits.
        double limit = overflow ? right - width : Math.Max(end, host.StripEnd - AddButton - width);
        double x = Math.Max(Math.Min(wanted, limit), Math.Max(left, first));
        MakeRoom(x > end ? x + width - left : 0);
        tab.Translation = new Vector3((float)(x - slot), 0, 0);
        int target = Math.Clamp(index + (int)Math.Round((x - slot) / width), 0, last);
        for (int i = 0; i <= last; i++)
        {
            if (i == index || items[i] is not TabViewItem other) continue;
            double offset = i > index && i <= target ? -width : i < index && i >= target ? width : 0;
            if (offsets.GetValueOrDefault(other) == offset) continue;
            offsets[other] = offset;
            Animate(other, null, offset);
        }
        // Held at an end with more tabs beyond it, the strip scrolls one tab at a time.
        int step = wanted < left && first < left - 1 ? -1 : wanted + width > right && end + width > right + 1 ? 1 : 0;
        if (step == 0) lastScroll = 0;
        else if (lastScroll == 0) lastScroll = Environment.TickCount64;
        else if (Environment.TickCount64 - lastScroll >= ScrollInterval.TotalMilliseconds)
        {
            lastScroll = Environment.TickCount64;
            // Keep the tab's own slot in view: TabView drops tabs far outside it from the visual tree.
            Commit(target);
            int next = Math.Clamp(target + step, 0, last);
            (items[next] as TabViewItem)?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = SystemAnimations });
        }
    }

    // Past the last place the list grows with the tab and pushes the add button along. It would clip the tab.
    private void MakeRoom(double width)
    {
        if (host.TabList is { } list && list.MinWidth != width) list.MinWidth = width;
    }

    // Takes the tab out of its strip: the only tab takes its window along, another one gets a window of its own.
    private void Leave(PointInt32 at)
    {
        if (host.Strip.TabItems.Count == 1)
        {
            carrier = host;
            if (WindowUnder(pressedAt) is { } window && window.StripContains(pressedAt, 0)) behind = window;
            carrier.RestoreForDrag();
        }
        else
        {
            if (carrier is null || carrier.IsClosed)
            {
                carrier = new MainWindow();
                carrier.SetCloak(true);
                carrier.SetTransitions(false);
                carrier.AppWindow.Resize(source.RestoredSize);
                carrier.AppWindow.Show(false);
            }
            // A new window has no tab strip to receive the tab until its content has loaded. The tab stays
            // where it is for those few frames.
            if (!carrier.Strip.IsLoaded) return;
            if (framesToLeave == 0)
            {
                host.ShowNeighbor(view);
                framesToLeave = 3;
            }
            if (framesToLeave > 1) return;
            framesToLeave = 0;
            var next = carrier;
            Hold(next);
            MakeRoom(0);
            tab.Translation = default;
            Rearrange(host, () => next.MoveHere(view, carried: true));
            framesToSettle = 2;
        }
        MakeRoom(0);
        tab.Translation = default;
        // Above the window it was pulled from, even if that one is always on top.
        if (source.AlwaysOnTop && !carrier.AlwaysOnTop) carrier.AlwaysOnTop = raised = true;
        host = carrier;
        floating = true;
        host.Strip.UpdateLayout();
        Follow(at);
    }

    private void Settle()
    {
        framesToSettle = 0;
        if (host.IsClosed) return;
        host.SetCloak(false);
        host.BringForward();
        if (!floating && carrier is { IsClosed: false }) carrier.SetCloak(true);
        tab.Focus(FocusState.Pointer);
    }

    private void Follow(PointInt32 at)
    {
        var corner = tab.TransformToVisual(host.Strip).TransformPoint(default);
        host.MoveTo(at, corner.X + grabX * tab.ActualWidth, corner.Y + grabY);
    }

    private void Join(MainWindow target, PointInt32 at)
    {
        var items = target.Strip.TabItems;
        int index = items.Count;
        if (items.OfType<TabViewItem>().FirstOrDefault(item => item.IsLoaded) is { ActualWidth: > 0 } known)
        {
            double width = known.ActualWidth, left = target.FromScreen(at).X - grabX * width;
            index = Math.Clamp(items.IndexOf(known) + (int)Math.Round((left - Slot(known, target)) / width), 0, items.Count);
        }
        floating = false;
        Rearrange(target, () => target.MoveHere(view, index, carried: true));
        host = target;
        framesToSettle = 2;
        Slide(at);
    }

    // Puts the tab at the place it is shown in. The tabs between are moved past it, so it stays selected,
    // focused and in the visual tree.
    private void Commit(int target)
    {
        var items = host.Strip.TabItems;
        int index = items.IndexOf(tab);
        double shown = Slot(tab, host) + tab.Translation.X;
        if (index != target) Rearrange(host, () =>
        {
            for (; index < target; index++)
            {
                var next = items[index + 1];
                items.RemoveAt(index + 1);
                items.Insert(index, next);
            }
            for (; index > target; index--)
            {
                var previous = items[index - 1];
                items.RemoveAt(index - 1);
                items.Insert(index, previous);
            }
        });
        tab.Translation = new Vector3((float)(shown - Slot(tab, host)), 0, 0);
    }

    private void End()
    {
        if (current != this) return;
        current = null;
        CompositionTarget.Rendering -= Rendering;
        source.Strip.PointerMoved -= PointerMoved;
        source.Strip.PointerReleased -= PointerEnded;
        source.Strip.PointerCaptureLost -= CaptureLost;
        source.Strip.ReleasePointerCaptures();
        if (!host.IsClosed && view.Owner == host)
        {
            if (framesToLeave > 0) host.ShowNeighbor(null);
            if (framesToSettle > 0) Settle();
            if (!floating)
            {
                double width = tab.ActualWidth;
                int index = host.Strip.TabItems.IndexOf(tab);
                Commit(Math.Clamp(index + (int)Math.Round(tab.Translation.X / width), 0, host.Strip.TabItems.Count - 1));
                double from = tab.Translation.X;
                MakeRoom(0);
                tab.Translation = default;
                Animate(tab, from, 0);
            }
        }
        Canvas.SetZIndex(tab, 0);
        if (carrier is { IsClosed: false })
        {
            if (raised) carrier.AlwaysOnTop = false;
            carrier.SetTransitions(true);
        }
        source.DispatcherQueue.TryEnqueue(() =>
        {
            foreach (var list in still) list.ClearValue(ItemsControl.ItemContainerTransitionsProperty);
            App.FinishCarry();
        });
    }

    // Changes the tabs of a strip and slides the ones that moved from where they were shown to their new
    // places.
    private void Rearrange(MainWindow window, Action change)
    {
        var before = window.Strip.TabItems.OfType<TabViewItem>().Where(item => item != tab && item.IsLoaded)
            .ToDictionary(item => item, item => Slot(item, window) + offsets.GetValueOrDefault(item));
        Hold(window);
        change();
        Canvas.SetZIndex(tab, 1);
        window.Strip.UpdateLayout();
        foreach (var (item, shown) in before)
        {
            double from = item.IsLoaded ? shown - Slot(item, window) : 0;
            if (Math.Abs(from) > 0.5 || offsets.GetValueOrDefault(item) != 0) Animate(item, from, 0);
        }
        offsets.Clear();
    }

    // Turns off TabView's own transitions, which fade a tab in where it is added, until the drag ends.
    private void Hold(MainWindow window)
    {
        if (window.TabList is { } list && still.Add(list)) list.ItemContainerTransitions = new TransitionCollection();
    }

    // The place layout gives a tab, without the distance it is shown away from it.
    private static double Slot(TabViewItem item, MainWindow window)
        => item.TransformToVisual(window.Strip).TransformPoint(default).X - item.Translation.X;

    private static bool SystemAnimations => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    private static void Animate(TabViewItem item, double? from, double to)
    {
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.Target = "Translation";
        animation.Duration = SystemAnimations ? SlideTime : TimeSpan.FromMilliseconds(1);
        if (from is { } start) animation.InsertKeyFrame(0, new Vector3((float)start, 0, 0));
        animation.InsertKeyFrame(1, new Vector3((float)to, 0, 0),
            compositor.CreateCubicBezierEasingFunction(new Vector2(0, 0), new Vector2(0, 1)));
        item.StartAnimation(animation);
    }

    // The reading window seen under the pointer, looking past the one being carried.
    private MainWindow? WindowUnder(PointInt32 at)
    {
        nint found = 0, carried = carrier?.Handle ?? 0;
        EnumWindows((window, _) =>
        {
            if (window == carried || !IsWindowVisible(window) || IsIconic(window)) return true;
            // Overlays that let clicks through do not cover a window.
            if ((GetWindowLongPtr(window, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0) return true;
            if (DwmGetWindowAttribute(window, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            if (!GetWindowRect(window, out var area)
                || at.X < area.Left || at.X >= area.Right || at.Y < area.Top || at.Y >= area.Bottom) return true;
            found = window;
            return false;
        }, 0);
        return App.Windows.FirstOrDefault(window => !window.IsClosed && window.Handle == found && window.TabsShown);
    }

    private const int SM_CXDRAG = 68, SM_CYDRAG = 69, GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, DWMWA_CLOAKED = 14;

    private struct Area { public int Left, Top, Right, Bottom; }
    private delegate bool WindowProc(nint window, nint data);

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointInt32 point);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc proc, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Area area);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}

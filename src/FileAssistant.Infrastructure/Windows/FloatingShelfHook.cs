using System.Diagnostics;
using System.Runtime.InteropServices;
using FileAssistant.Core.Settings;
using static FileAssistant.Infrastructure.Windows.RadialWheelWin32;

namespace FileAssistant.Infrastructure.Windows;

public enum FloatingShelfGestureKind { Hand, Shake, Edge, HandAway, End, Near, Hover, Instant }

public readonly record struct ShelfScreen(
    int Left, int Top, int Right, int Bottom,
    int WorkLeft, int WorkTop, int WorkRight, int WorkBottom, double Scale)
{
    internal bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

public readonly record struct FloatingShelfGesture(
    FloatingShelfGestureKind Kind, int X, int Y, ShelfScreen Screen, bool LeftEdge = false);

/// <summary>Passive drag observer driven by the shortcut wheel's mouse hook and owner window.</summary>
public sealed class FloatingShelfHook
{
    private const int HandDelay = 250;
    private const int HandDistance = 300;
    private const int EdgeWidth = 4;
    private const int EdgeDelay = 120;
    private const int ShakeWindow = 350;
    private const int ShakeStep = 4;
    private const int ShakeSpeed = 900;
    private const int DragWidthMetric = 68;
    private const int DragHeightMetric = 69;
    private const int ReleasePollGrace = 96;
    private const int UnavailableButtonPollIdle = 2000;

    private readonly Func<int, int, bool> isInsideShelf;
    private readonly Func<int, int, ShelfScreen> screenAt;
    private readonly Func<bool> isSystemDrag;
    private readonly Func<ShelfDragTrigger, bool> keyDown;
    private readonly Func<ShelfScreen, bool, int, bool> sharedEdge;
    private readonly int dragWidth, dragHeight;
    private Point origin, pointer, handAnchor;
    private uint? dragThread;
    private ShelfScreen screen;
    private long dragStart, edgeStart, lastMovement;
    private long? lastButtonDownPoll;
    private int edgeSide;
    private AxisShake horizontal, vertical;
    private bool showOnDrag, shake, edge, paused, nearShown;
    private ShelfDragTrigger trigger = ShelfDragTrigger.Off;
    private bool keyHeld, triggerPressed;
    private bool TracksDrag => showOnDrag || shake || edge || trigger != ShelfDragTrigger.Off || NearTarget is not null;
    private long? hoverStarted;
    private Point hoverAnchor;
    private bool hoverShown;
    public Func<int, int, bool>? HoverTarget { get; set; }
    public Func<int, int, bool>? NearTarget { get; set; }
    private bool handShown, handReinforced, handRetired, handAway, edgeShown, shakeFound;
    private FloatingShelfGesture? pendingEnd;

    public bool IsDragging { get; private set; }
    public bool IsSystemDragActive { get; private set; }
    internal static long Now => (long)(Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency));
    internal bool WantsMovement { get; private set; }
    internal bool NeedsPolling => IsDragging || pendingEnd.HasValue || hoverStarted.HasValue;
    public event Action<FloatingShelfGesture>? Gesture;

    public FloatingShelfHook(Func<int, int, bool> isInsideShelf)
        : this(isInsideShelf, GetScreen,
            Math.Max(1, GetSystemMetrics(DragWidthMetric)), Math.Max(1, GetSystemMetrics(DragHeightMetric)),
            null, ModifierDown, IsSharedEdge)
    {
    }

    internal FloatingShelfHook(Func<int, int, bool> isInsideShelf,
        Func<int, int, ShelfScreen> screenAt, int dragWidth, int dragHeight, Func<bool>? isSystemDrag,
        Func<ShelfDragTrigger, bool> keyDown, Func<ShelfScreen, bool, int, bool> sharedEdge)
    {
        this.isInsideShelf = isInsideShelf;
        this.screenAt = screenAt;
        this.isSystemDrag = isSystemDrag ?? HasDragCapture;
        this.keyDown = keyDown;
        this.sharedEdge = sharedEdge;
        this.dragWidth = dragWidth;
        this.dragHeight = dragHeight;
    }

    public void Configure(bool showOnDrag, bool shake, bool edge, bool paused, ShelfDragTrigger trigger = ShelfDragTrigger.Off)
    {
        this.showOnDrag = showOnDrag;
        this.shake = shake;
        this.edge = edge;
        this.paused = paused;
        if (this.trigger != trigger)
        {
            this.trigger = trigger;
            keyHeld = IsDragging && keyDown(trigger);
            triggerPressed = false;
        }
        if (paused || HoverTarget is null) ResetHover();
        if (paused || !TracksDrag) Release();
        if (!edge) edgeSide = 0;
        if (!shake) shakeFound = false;
    }

    private static bool ModifierDown(ShelfDragTrigger trigger) => trigger switch
    {
        ShelfDragTrigger.Alt => GetAsyncKeyState(0x12) < 0,
        ShelfDragTrigger.Shift => GetAsyncKeyState(0x10) < 0,
        _ => false
    };

    internal bool WatchesModifier => IsSystemDragActive && trigger is ShelfDragTrigger.Alt or ShelfDragTrigger.Shift;

    // Preserve taps that begin and end between drag timer samples. Never consume a modifier.
    internal void ObserveModifier(int key, bool down)
    {
        if (!WatchesModifier) return;
        bool matches = trigger == ShelfDragTrigger.Alt ? key is 0x12 or 0xA4 or 0xA5 : key is 0x10 or 0xA0 or 0xA1;
        if (!matches) return;
        if (down && !keyHeld) triggerPressed = true;
        keyHeld = down;
    }

    private bool HasDragCapture()
    {
        // The source can be a background Explorer tab or an inactive desktop.
        uint thread = dragThread ??= GlobalQuickLookHook.ThreadAt(origin);
        return GlobalQuickLookHook.HasOleDragCapture(thread) || thread != 0 && GlobalQuickLookHook.HasOleDragCapture(0);
    }

    // Explorer cancels a left-button drag when it sees a secondary press. The mouse
    // hook consumes that press only after a timer tick confirmed an OLE drag.
    internal bool TryPressRight()
    {
        if (trigger != ShelfDragTrigger.RightButton || !IsSystemDragActive) return false;
        triggerPressed = true;
        return true;
    }

    public static bool IsSharedEdge(ShelfScreen screen, bool left, int y) =>
        y >= screen.Top && y < screen.Bottom && MonitorFromPoint(new(left ? screen.Left - 1 : screen.Right, y), 0) != 0;

    private bool AtSharedEdge() => sharedEdge(screen, pointer.X < screen.Left + (screen.Right - screen.Left) / 2, pointer.Y);

    public static ShelfScreen GetScreen(int x, int y)
    {
        nint monitor = MonitorFromPoint(new(x, y), 2);
        var info = new RadialWheelWin32.Monitor { Bytes = Marshal.SizeOf<RadialWheelWin32.Monitor>() };
        if (!GetMonitorInfoW(monitor, ref info))
        {
            int width = Math.Max(1, GetSystemMetrics(0));
            int height = Math.Max(1, GetSystemMetrics(1));
            return new(0, 0, width, height, 0, 0, width, height, 1);
        }
        return new(info.Bounds.Left, info.Bounds.Top, info.Bounds.Right, info.Bounds.Bottom,
            info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom, NativeWindowChrome.GetScaleForMonitor(monitor));
    }

    // Called from the shared low-level hook. Hit-test cached bounds only. The existing
    // drag timer runs just for the dwell period and stops even if the pointer stays put.
    internal void ObserveHover(Point at, long now)
    {
        if (paused || WantsMovement || HoverTarget?.Invoke(at.X, at.Y) != true)
        {
            ResetHover();
            return;
        }
        pointer = at;
        if (hoverShown) return;
        // Traversing the strip is not a dwell. Allow natural hand jitter within the
        // system drag tolerance, but restart the dwell on larger movements.
        if (!hoverStarted.HasValue || Math.Abs(at.X - hoverAnchor.X) >= dragWidth || Math.Abs(at.Y - hoverAnchor.Y) >= dragHeight)
        {
            hoverAnchor = at;
            hoverStarted = now;
        }
    }

    private void ResetHover()
    {
        hoverStarted = null;
        hoverShown = false;
    }

    internal void Press(Point at)
    {
        Release();
        WantsMovement = !paused && TracksDrag && !isInsideShelf(at.X, at.Y);
        nearShown = false;
        dragThread = null;
        origin = pointer = at;
    }

    internal void Sample(Point at, long now)
    {
        if (!WantsMovement || pointer == at) return;
        pointer = at;
        lastMovement = now;
        if (!IsDragging)
        {
            if (Math.Abs(at.X - origin.X) < dragWidth && Math.Abs(at.Y - origin.Y) < dragHeight) return;
            IsDragging = true;
            // A modifier held to extend a selection before the drag is not a request.
            keyHeld = keyDown(trigger);
            dragStart = now;
            lastButtonDownPoll = null;
            horizontal = new(origin.X, now);
            vertical = new(origin.Y, now);
            screen = default;
            edgeSide = 0;
            edgeShown = handShown = handReinforced = handRetired = handAway = shakeFound = false;
        }
        if (shake && !shakeFound && !handRetired)
        {
            bool xShook = horizontal.Sample(at.X, now);
            bool yShook = vertical.Sample(at.Y, now);
            shakeFound = xShook || yShook;
        }
        // Monitor and DPI queries run from the drag timer outside the low-level hook.
        if (edge) TrackEdge(at, now);
        if (handShown)
        {
            long dx = at.X - handAnchor.X, dy = at.Y - handAnchor.Y;
            handAway |= dx * dx + dy * dy > HandDistance * HandDistance;
        }
    }

    internal void Release()
    {
        ResetHover();
        WantsMovement = false;
        if (IsDragging) pendingEnd = AtPointer(FloatingShelfGestureKind.End);
        IsDragging = false;
        IsSystemDragActive = triggerPressed = false;
    }

    internal void Detach()
    {
        Release();
        pendingEnd = null;
    }

    internal void Poll()
    {
        long now = Now;
        bool buttonDown = IsDragging && NativeWindowChrome.IsPrimaryMouseButtonDown();
        if (buttonDown && NativeWindowChrome.TryGetCursorPoint(out int x, out int y)) Sample(new(x, y), now);
        Poll(now, buttonDown);
    }

    internal void Poll(long now, bool buttonDown)
    {
        if (IsDragging)
        {
            // Until the async key state has been readable, trust movement from the hook.
            // After a confirmed press, movement alone cannot extend the release grace.
            if (buttonDown) lastButtonDownPoll = now;
            else if (lastButtonDownPoll is { } pressed)
            {
                if (now - pressed >= ReleasePollGrace) Release();
            }
            else if (now - lastMovement >= UnavailableButtonPollIdle) Release();
        }
        Advance(now);
    }

    internal void Advance(long now)
    {
        if (pendingEnd is { } end)
        {
            pendingEnd = null;
            Gesture?.Invoke(end);
        }
        if (hoverStarted is { } start && now - start >= 160)
        {
            hoverStarted = null;
            if (!paused && HoverTarget?.Invoke(pointer.X, pointer.Y) == true)
            {
                hoverShown = true;
                screen = screenAt(pointer.X, pointer.Y);
                if (!AtSharedEdge()) Gesture?.Invoke(AtPointer(FloatingShelfGestureKind.Hover));
            }
        }
        if (!IsDragging) return;
        bool down = keyDown(trigger);
        bool instant = triggerPressed || down && !keyHeld;
        keyHeld = down;
        triggerPressed = false;
        // Drag-distance alone includes text selection, desktop marquees and scrollbar
        // drags. Verify the capture outside the low-level hook before any popup.
        IsSystemDragActive = isSystemDrag();
        if (!IsSystemDragActive)
        {
            nearShown = false;
            return;
        }
        if (!screen.Contains(pointer.X, pointer.Y))
        {
            screen = screenAt(pointer.X, pointer.Y);
            if (edge) TrackEdge(pointer, lastMovement);
        }

        bool near = NearTarget?.Invoke(pointer.X, pointer.Y) == true && !AtSharedEdge();
        if (near && !nearShown && !instant)
        {
            Gesture?.Invoke(AtPointer(FloatingShelfGestureKind.Near));
        }
        nearShown = near;
        if (instant)
        {
            handAnchor = pointer;
            handShown = handReinforced = true;
            handRetired = handAway = false;
            if (edgeSide != 0) edgeShown = true;
            Gesture?.Invoke(AtPointer(FloatingShelfGestureKind.Instant));
        }
        else if (handShown && handAway)
        {
            handShown = false;
            handRetired = true;
            Gesture?.Invoke(AtPointer(FloatingShelfGestureKind.HandAway));
        }
        else if (!handRetired && !handReinforced && shakeFound)
        {
            if (!handShown) handAnchor = pointer;
            handShown = handReinforced = true;
            Gesture?.Invoke(AtPointer(FloatingShelfGestureKind.Shake));
        }
        else if (!handRetired && !handShown && showOnDrag && now - dragStart >= HandDelay)
        {
            handAnchor = pointer;
            handShown = true;
            Gesture?.Invoke(AtPointer(FloatingShelfGestureKind.Hand));
        }

        if (!IsDragging || !edge) return;
        TrackEdge(pointer, now);
        if (edgeSide != 0 && !edgeShown && now - edgeStart >= EdgeDelay && !AtSharedEdge())
        {
            edgeShown = true;
            Gesture?.Invoke(AtPointer(FloatingShelfGestureKind.Edge, edgeSide < 0));
        }
    }

    private FloatingShelfGesture AtPointer(FloatingShelfGestureKind kind, bool leftEdge = false) =>
        new(kind, pointer.X, pointer.Y, screen, leftEdge);

    private void TrackEdge(Point at, long now)
    {
        int side = !screen.Contains(at.X, at.Y) ? 0
            : at.X - screen.Left < EdgeWidth ? -1
            : screen.Right - at.X <= EdgeWidth ? 1 : 0;
        if (side == edgeSide) return;
        edgeSide = side;
        edgeStart = now;
        edgeShown = false;
    }

    private struct AxisShake(int position, long time)
    {
        private int extreme = position;
        private long extremeTime = time;
        private int direction;
        private long first, second, third;
        private int reversalCount;

        internal bool Sample(int position, long now)
        {
            int delta = position - extreme;
            int next = Math.Sign(delta);
            if (next == 0) return false;
            if (next == direction || direction == 0)
            {
                direction = next;
                extreme = position;
                extremeTime = now;
                return false;
            }
            // Wait for movement away from the turning point so jitter cannot
            // count as a reversal. Time the motion from the actual extremum.
            if (Math.Abs(delta) < ShakeStep) return false;
            long elapsed = Math.Max(1, now - extremeTime);
            direction = next;
            extreme = position;
            extremeTime = now;
            if (1000L * Math.Abs(delta) < ShakeSpeed * elapsed) return false;

            first = second;
            second = third;
            third = now;
            reversalCount = Math.Min(3, reversalCount + 1);
            return reversalCount == 3 && now - first <= ShakeWindow;
        }
    }

    [DllImport("user32")]
    private static extern int GetSystemMetrics(int index);
}

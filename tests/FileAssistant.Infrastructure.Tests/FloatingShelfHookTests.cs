using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using static FileAssistant.Infrastructure.Windows.FloatingShelfGestureKind;

namespace FileAssistant.Infrastructure.Tests;

public sealed class FloatingShelfHookTests
{
    private static readonly ShelfScreen Screen = new(-1000, 0, 0, 800, -1000, 0, 0, 760, 1);

    [Theory]
    [InlineData(ShelfDragTrigger.Alt, ShelfDragTrigger.Shift)]
    [InlineData(ShelfDragTrigger.Shift, ShelfDragTrigger.Alt)]
    public void OnlyAFreshPressOfTheSelectedModifierDuringADragShowsTheIsland(
        ShelfDragTrigger trigger, ShelfDragTrigger other)
    {
        ShelfDragTrigger held = trigger;
        var (hook, signals) = Track(trigger: trigger, keyDown: key => key == held);
        hook.Press(new(-900, 10));
        hook.Sample(new(-870, 15), 10);
        hook.Advance(30);
        held = other;
        hook.Advance(50);
        Assert.False(hook.TryPressRight());
        Assert.Empty(signals);

        held = trigger;
        hook.Advance(70);
        hook.Advance(500);
        Assert.Equal(new(Instant, -870, 15, Screen), Assert.Single(signals));
        held = ShelfDragTrigger.Off;
        hook.Advance(530);
        hook.Sample(new(-530, 25), 540);
        hook.Advance(550);
        held = trigger;
        hook.Advance(570);
        Assert.Equal(new[] { Instant, HandAway, Instant }, signals.Select(s => s.Kind));
        Assert.Equal(-530, signals.Last().X);
        hook.Release();
        hook.Advance(590);
        Assert.False(hook.IsSystemDragActive);
        Assert.False(hook.NeedsPolling);
        Assert.Equal(End, signals.Last().Kind);
    }

    [Theory]
    [InlineData(ShelfDragTrigger.Alt, 0xA4, 0xA1)]
    [InlineData(ShelfDragTrigger.Shift, 0xA1, 0xA5)]
    public void BriefModifierTapBetweenPollsIsRememberedOnce(ShelfDragTrigger trigger, int key, int other)
    {
        var (hook, signals) = Track(trigger: trigger);
        hook.ObserveModifier(key, true);
        hook.Press(new(-800, 10));
        hook.Sample(new(-750, 10), 10);
        hook.Advance(16);
        Assert.True(hook.WatchesModifier);
        hook.ObserveModifier(other, true);
        hook.ObserveModifier(other, false);
        hook.Advance(32);
        Assert.Empty(signals);
        hook.ObserveModifier(key, true);
        hook.ObserveModifier(key, false);
        hook.Advance(48);
        hook.Advance(64);
        Assert.Equal(Instant, Assert.Single(signals).Kind);
        hook.Release();
        Assert.False(hook.WatchesModifier);
    }

    [Fact]
    public void RightButtonIsOnlyConsumedDuringAConfirmedExternalDrag()
    {
        bool ole = false;
        var (hook, signals) = Track(trigger: ShelfDragTrigger.RightButton, isSystemDrag: () => ole,
            isInside: (x, _) => x == -500);
        Assert.False(hook.TryPressRight());
        hook.Press(new(-500, 300));
        hook.Sample(new(-460, 300), 10);
        Assert.False(hook.WantsMovement);
        hook.Press(new(-900, 10));
        hook.Sample(new(-870, 15), 30);
        hook.Advance(40);
        Assert.False(hook.TryPressRight());
        ole = true;
        hook.Advance(60);
        Assert.True(hook.TryPressRight());
        hook.Advance(80);
        hook.Advance(100);
        Assert.Equal(Instant, Assert.Single(signals).Kind);
        hook.Configure(false, false, false, true, ShelfDragTrigger.RightButton);
        Assert.False(hook.TryPressRight());
        hook.Advance(120);
        Assert.False(hook.NeedsPolling);
    }

    [Fact]
    public void OrdinarySelectionAndScrollbarMotionCannotTriggerAnyDragPopup()
    {
        bool alt = false;
        var (hook, signals) = Track(hand: true, shake: true, edge: true, trigger: ShelfDragTrigger.Alt,
            isSystemDrag: () => false, keyDown: _ => alt);
        hook.NearTarget = (_, _) => true;
        hook.Press(new(-200, 100));
        hook.Sample(new(-2, 400), 10);
        alt = true;
        hook.Advance(40);
        hook.Advance(500);
        Assert.False(hook.IsSystemDragActive);
        Assert.Empty(signals);
        hook.Release();
        hook.Advance(520);
        Assert.False(hook.NeedsPolling);
    }

    [Theory]
    [InlineData(true, -999)]
    [InlineData(false, -1)]
    public void SharedBoundaryRejectsAllAutomaticEdgeTriggersButExposedPartStillWorks(bool left, int x)
    {
        var (hook, signals) = Track(edge: true, sharedEdge: (s, l, y) => s == Screen && l == left && y < 300);
        hook.HoverTarget = hook.NearTarget = (_, _) => true;
        hook.ObserveHover(new(x, 240), 0);
        hook.Advance(170);
        Assert.False(hook.NeedsPolling);
        hook.Press(new(-500, 300));
        hook.Sample(new(x, 240), 190);
        hook.Advance(200);
        hook.Advance(350);
        Assert.Empty(signals);
        hook.Sample(new(x, 380), 370);
        hook.Advance(370);
        hook.Advance(500);
        Assert.Equal(new[] { Near, Edge }, signals.Select(s => s.Kind));
        Assert.Equal(left, signals.Last().LeftEdge);
    }

    [Fact]
    public void HoverDwellCancelsOnExitAndFiresOnceWithoutIdlePolling()
    {
        var (hook, signals) = Track();
        hook.HoverTarget = (x, _) => x >= -14;
        hook.ObserveHover(new(-10, 220), 0);
        Assert.True(hook.NeedsPolling);
        hook.Advance(159);
        Assert.Empty(signals);
        hook.ObserveHover(new(-30, 220), 159);
        Assert.False(hook.NeedsPolling);
        hook.ObserveHover(new(-11, 221), 200);
        hook.ObserveHover(new(-12, 221), 260);
        hook.Advance(360);
        hook.ObserveHover(new(-9, 222), 400);
        hook.Advance(600);
        Assert.Equal(Hover, Assert.Single(signals).Kind);
        Assert.False(hook.NeedsPolling);
        hook.Configure(false, false, false, true);
        hook.ObserveHover(new(-11, 220), 610);
        Assert.False(hook.NeedsPolling);
    }

    [Fact]
    public void TravelingAlongEdgeOnlyOpensAfterPointerSettles()
    {
        var (hook, signals) = Track();
        hook.HoverTarget = (_, _) => true;
        for (int i = 0; i < 10; i++)
        {
            hook.ObserveHover(new(-5, 120 + i * 6), i * 60);
            hook.Advance(i * 60 + 59);
        }
        Assert.Empty(signals);
        hook.ObserveHover(new(-4, 175), 660);
        hook.Advance(700);
        Assert.Equal(Hover, Assert.Single(signals).Kind);
        Assert.False(hook.NeedsPolling);
    }

    [Fact]
    public void FixedStripProximityFiresOncePerApproachWithoutOtherTriggers()
    {
        var (hook, signals) = Track();
        hook.NearTarget = (x, _) => x > -40;
        hook.Press(new(-500, 300));
        hook.Sample(new(-24, 300), 24);
        hook.Advance(30);
        hook.Advance(55);
        Assert.Equal(Near, Assert.Single(signals).Kind);
        hook.Sample(new(-80, 300), 56);
        hook.Advance(57);
        hook.Sample(new(-24, 300), 58);
        hook.Advance(59);
        Assert.Equal(new[] { Near, Near }, signals.Select(s => s.Kind));
        hook.Release();
        hook.Advance(60);
        Assert.False(hook.NeedsPolling);
    }

    [Fact]
    public void HandWaitsForMovementThenAnchorsOnce()
    {
        var (hook, signals) = Track(hand: true);
        hook.Press(new(-600, 400));
        hook.Sample(new(-597, 400), 10);
        hook.Advance(1000);
        Assert.False(hook.IsDragging);
        Assert.Empty(signals);

        hook.Sample(new(-596, 400), 1050);
        Assert.True(hook.IsDragging);
        hook.Advance(1299);
        Assert.Empty(signals);
        hook.Sample(new(-500, 400), 1300);
        hook.Advance(1300);
        Assert.Equal(new(Hand, -500, 400, Screen), Assert.Single(signals));

        hook.Sample(new(-200, 400), 1380);
        hook.Advance(1380);
        Assert.Single(signals);
        hook.Sample(new(-199, 400), 1400);
        hook.Advance(1400);
        hook.Sample(new(-500, 400), 1500);
        hook.Advance(2000);
        hook.Release();
        hook.Advance(2030);
        Assert.False(hook.IsDragging);
        Assert.False(hook.NeedsPolling);
        Assert.Equal(new[] { Hand, HandAway, End }, signals.Select(s => s.Kind));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShakeAcceptsThreeReversalsAtTheSpeedThresholdOnEitherAxis(bool useVerticalAxis)
    {
        var (hook, signals) = Track(shake: true);
        hook.Press(new(-600, 400));
        for (int i = 0; i < 4; i++)
        {
            int delta = i % 2 == 0 ? 45 : 0;
            var at = useVerticalAxis ? new RadialWheelWin32.Point(-600, 400 + delta) : new(-600 + delta, 400);
            hook.Sample(at, 10 + i * 50);
            hook.Advance(10 + i * 50);
            if (i < 3) Assert.Empty(signals);
        }
        Assert.Equal(Shake, Assert.Single(signals).Kind);
    }

    [Theory]
    [InlineData(350, true)]
    [InlineData(351, false)]
    public void ShakeWindowIncludesOnlyTheMostRecent350Milliseconds(int window, bool qualifies)
    {
        var (hook, signals) = Track(shake: true);
        hook.Press(new(-600, 400));
        hook.Sample(new(-400, 400), 10);
        hook.Sample(new(-600, 400), 100);
        hook.Sample(new(-400, 400), 275);
        hook.Sample(new(-600, 400), 100 + window);
        hook.Advance(100 + window);
        Assert.Equal(qualifies, signals.Any(s => s.Kind == Shake));
    }

    [Fact]
    public void ShakeRejectsSlowReversalsAndHighSpeedJitter()
    {
        var (hook, signals) = Track(shake: true);
        hook.Press(new(-600, 400));
        hook.Sample(new(-550, 400), 10);
        hook.Sample(new(-600, 400), 70);
        hook.Sample(new(-550, 400), 130);
        hook.Sample(new(-600, 400), 190);
        hook.Sample(new(-598, 401), 191);
        hook.Sample(new(-600, 400), 192);
        hook.Sample(new(-598, 401), 193);
        hook.Sample(new(-600, 400), 194);
        hook.Advance(200);
        Assert.Empty(signals);
    }

    [Theory]
    [InlineData(-997, -996, true)]
    [InlineData(-4, -5, false)]
    public void EdgeRequiresContinuousDwellWithinFourPixels(int edgeX, int outsideX, bool left)
    {
        var (hook, signals) = Track(edge: true);
        hook.Sample(new(edgeX, 400), 10);
        hook.Advance(200);
        Assert.Empty(signals);

        hook.Press(new(-400, 400));
        hook.Sample(new(edgeX, 400), 210);
        hook.Sample(new(outsideX, 400), 250);
        hook.Sample(new(edgeX, 400), 260);
        hook.Advance(379);
        Assert.Empty(signals);
        hook.Advance(380);
        hook.Sample(new(edgeX, 450), 500);
        hook.Advance(1000);
        Assert.Equal(new(Edge, edgeX, 400, Screen, left), Assert.Single(signals));
    }

    [Fact]
    public void MovingToAnotherMonitorRestartsEdgeDwell()
    {
        var secondScreen = Screen with { Top = -800, Bottom = 0, WorkTop = -800, WorkBottom = -40, Scale = 1.5 };
        var (hook, signals) = Track(edge: true, screenAt: (_, y) => y < 0 ? secondScreen : Screen);
        hook.Press(new(-500, 100));
        hook.Sample(new(-998, 100), 10);
        hook.Sample(new(-998, -100), 100);
        hook.Advance(219);
        Assert.Empty(signals);
        hook.Advance(220);
        Assert.Equal(secondScreen, Assert.Single(signals).Screen);
    }

    [Fact]
    public void ResolvesMonitorAfterTheLowLevelPointerSampleReturns()
    {
        int queries = 0;
        var (hook, signals) = Track(hand: true, edge: true, screenAt: (_, _) =>
        {
            queries++;
            return Screen;
        });
        hook.Press(new(-500, 400));
        hook.Sample(new(-997, 400), 20);
        Assert.Equal(0, queries);
        hook.Advance(140);
        Assert.Equal(1, queries);
        Assert.Equal(Edge, Assert.Single(signals).Kind);
    }

    [Fact]
    public void UnavailableAsyncButtonStateDoesNotSuppressAConfirmedHookDrag()
    {
        var (hook, signals) = Track(hand: true, edge: true);
        hook.Press(new(-500, 400));
        hook.Sample(new(-997, 400), 10);
        hook.Poll(130, buttonDown: false);
        hook.Poll(260, buttonDown: false);
        Assert.Equal(new[] { Edge, Hand }, signals.Select(s => s.Kind));

        hook.Release();
        hook.Poll(261, buttonDown: false);
        Assert.Equal(End, signals.Last().Kind);
        Assert.False(hook.NeedsPolling);
    }

    [Fact]
    public void PollingStillRecoversWhenTheObservedButtonReleaseIsLost()
    {
        var (hook, signals) = Track(hand: true);
        hook.Press(new(-500, 400));
        hook.Sample(new(-450, 400), 10);
        hook.Poll(270, buttonDown: true);
        hook.Poll(350, buttonDown: false);
        Assert.True(hook.IsDragging);
        hook.Poll(366, buttonDown: false);
        Assert.Equal(new[] { Hand, End }, signals.Select(s => s.Kind));
        Assert.False(hook.NeedsPolling);
    }

    [Fact]
    public void MovementAfterAMissedButtonReleaseDoesNotKeepDragging()
    {
        var (hook, signals) = Track(hand: true, edge: true);
        hook.Press(new(-850, 400));
        hook.Sample(new(-800, 400), 10);
        hook.Poll(270, buttonDown: true);

        for (int step = 1; step <= 10; step++)
        {
            long now = 270 + 16 * step;
            hook.Sample(new(-997, 400 + step), now);
            hook.Poll(now, buttonDown: false);
        }

        Assert.Equal(new[] { Hand, End }, signals.Select(signal => signal.Kind));
        Assert.False(hook.NeedsPolling);
    }

    [Fact]
    public void InternalPressAndPausingSuppressAllActivationUntilAValidNewPress()
    {
        var (hook, signals) = Track(hand: true, shake: true, edge: true, isInside: (x, _) => x == -500);
        hook.Press(new(-500, 400));
        hook.Sample(new(-3, 400), 20);
        hook.Advance(1000);
        Assert.Empty(signals);
        Assert.False(hook.IsDragging);

        hook.Press(new(-550, 400));
        hook.Sample(new(-1, 400), 1020);
        Assert.True(hook.IsDragging);
        hook.Configure(showOnDrag: true, shake: true, edge: true, paused: true);
        hook.Advance(2000);
        Assert.Equal(End, Assert.Single(signals).Kind);

        hook.Press(new(-550, 400));
        hook.Configure(showOnDrag: true, shake: true, edge: true, paused: false);
        hook.Sample(new(-3, 400), 2100);
        hook.Advance(3000);
        Assert.Single(signals);

        hook.Press(new(-550, 400));
        hook.Sample(new(-3, 400), 3040);
        hook.Advance(3160);
        Assert.Equal(new[] { End, Edge }, signals.Select(s => s.Kind));
    }

    private static (FloatingShelfHook Hook, List<FloatingShelfGesture> Signals) Track(
        bool hand = false, bool shake = false, bool edge = false,
        Func<int, int, bool>? isInside = null, Func<int, int, ShelfScreen>? screenAt = null,
        ShelfDragTrigger trigger = ShelfDragTrigger.Off, Func<bool>? isSystemDrag = null,
        Func<ShelfDragTrigger, bool>? keyDown = null, Func<ShelfScreen, bool, int, bool>? sharedEdge = null)
    {
        var hook = new FloatingShelfHook(isInside ?? ((_, _) => false), screenAt ?? ((_, _) => Screen), 4, 4,
            isSystemDrag ?? (() => true), keyDown ?? (_ => false), sharedEdge ?? ((_, _, _) => false));
        hook.Configure(hand, shake, edge, paused: false, trigger);
        List<FloatingShelfGesture> signals = [];
        hook.Gesture += signals.Add;
        return (hook, signals);
    }
}

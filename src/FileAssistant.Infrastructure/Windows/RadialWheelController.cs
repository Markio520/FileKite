using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FileAssistant.Core.Settings;
using static FileAssistant.Infrastructure.Windows.RadialWheelWin32;

namespace FileAssistant.Infrastructure.Windows;

/// <summary>UI-thread owner of the wheel trigger and its short-lived, nonactivating popup.</summary>
public sealed class RadialWheelController : IDisposable
{
    private const uint WorkMessage = 0x8000 + 184;
    private const int HotkeyId = 0x464B;
    private const nuint SubclassId = 0x464B;
    private const nuint AnimTimerId = 0x464C;
    private const nuint ShelfTimerId = 0x464D;
    private const double FlipDurationMs = 230;
    private const double HoverDurationMs = 110;
    private enum Work { Open, Move, Release, Next, Previous, Click, Cancel }
    private readonly record struct Input(Work Kind, Point At, nint Foreground, bool Held);
    private readonly Queue<Input> pending = new();
    private readonly nint owner;
    private readonly Action<WheelAction> execute;
    private readonly Func<WheelAction, string> label;
    private readonly string iconDirectory;
    private readonly Hook mouseProc, keyProc;
    private readonly Subclass windowProc;
    private readonly WinEvent foregroundProc;
    private RadialWheelSettings settings = new();
    private RadialWheelSurface? surface;
    private FloatingShelfHook? floatingShelfHook;
    private bool pairedShelfRight;
    private InterfaceLanguage language;
    private uint? accentArgb;
    private string? brandIconPath;
    private nint mouseHook, keyHook, foregroundHook, foreground;
    private Point pointer, cursor, origin;
    private bool enabled, dark, animations = true, altRegistered, captured, moveQueued, pairedClick, tabDown, disposed;
    private ShortcutChord registeredChord;
    private bool animTimerRunning, shelfTimerRunning, flipActive, hoverAnimActive;
    private int page, epoch, pendingPresses, hover = -1, prevHover = -1, hoverHubPage = -1, flipFromPage, flipDir = 1;
    private long flipStartTicks, hoverStartTicks;
    public bool IsOpen => surface != null;
    public int LastRegistrationError { get; private set; }
    public event Action<Exception>? Failed;
    public event Action? SystemAppearanceChanged;
    public event Action? PrimaryPressed;
    public bool ObservesPrimaryPress => mouseHook != 0 && (floatingShelfHook != null || enabled && !settings.IsKeyboardTrigger);

    public RadialWheelController(nint owner, Action<WheelAction> execute, Func<WheelAction, string> label, string iconDirectory)
    {
        this.owner = owner;
        this.execute = execute;
        this.label = label;
        this.iconDirectory = iconDirectory;
        mouseProc = MouseEvent;
        keyProc = KeyEvent;
        windowProc = WindowEvent;
        foregroundProc = (_, _, hwnd, _, _, _, _) => { if (surface != null && hwnd != foreground) Queue(Work.Cancel); };
        if (!SetWindowSubclass(owner, windowProc, SubclassId, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Configure(RadialWheelSettings settings, bool suspended, bool dark, InterfaceLanguage language,
        uint? accentArgb = null, string? brandIconPath = null, bool animations = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool next = settings.Enabled && !suspended;
        bool rebind = next != enabled || settings.Trigger != this.settings.Trigger ||
            !string.Equals(settings.EffectiveKeyboardTrigger, this.settings.EffectiveKeyboardTrigger, StringComparison.OrdinalIgnoreCase) ||
            next && LastRegistrationError != 0;
        bool redraw = dark != this.dark || language != this.language || accentArgb != this.accentArgb ||
            !string.Equals(brandIconPath, this.brandIconPath, StringComparison.OrdinalIgnoreCase) || !ReferenceEquals(settings, this.settings);
        this.dark = dark;
        this.language = language;
        this.accentArgb = accentArgb;
        this.brandIconPath = brandIconPath;
        this.animations = animations;
        if (rebind)
        {
            enabled = false;
            Close();
            LastRegistrationError = 0;
            if (floatingShelfHook == null) DropMouseHook();
            if (altRegistered) { UnregisterHotKey(owner, HotkeyId); altRegistered = false; registeredChord = default; }
        }
        this.settings = settings;
        enabled = next;
        if (rebind && enabled)
        {
            LastRegistrationError = 0;
            if (settings.TryGetKeyboardChord(out var chord))
            {
                altRegistered = RegisterHotKey(owner, HotkeyId, 0x4000u | chord.Modifiers, chord.Key);
                if (altRegistered) registeredChord = chord;
                else LastRegistrationError = Marshal.GetLastWin32Error();
            }
            else if (!EnsureMouseHook()) LastRegistrationError = Marshal.GetLastWin32Error();
        }
        else if (redraw && surface != null)
        {
            page = Math.Clamp(page, 0, settings.Pages.Length - 1);
            hover = -1;
            prevHover = -1;
            hoverHubPage = -1;
            flipActive = false;
            hoverAnimActive = false;
            StopAnimTimer();
            Render();
        }
    }

    public bool SetFloatingShelfHook(FloatingShelfHook? hook)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!ReferenceEquals(floatingShelfHook, hook))
        {
            floatingShelfHook?.Detach();
            StopShelfTimer();
            floatingShelfHook = hook;
        }
        if (hook != null) return EnsureMouseHook();
        MaintainMouseHook();
        return true;
    }

    private bool EnsureMouseHook()
    {
        if (mouseHook == 0) mouseHook = SetWindowsHookExW(14, mouseProc, GetModuleHandleW(null), 0);
        return mouseHook != 0;
    }

    private void DropMouseHook()
    {
        if (mouseHook != 0) { UnhookWindowsHookEx(mouseHook); mouseHook = 0; }
    }

    private nint MouseEvent(int code, nint message, nint data)
    {
        int msg = (int)message;
        if (code < 0) return CallNextHookEx(0, code, message, data);
        if (msg == 0x204 && surface == null && pendingPresses == 0 && floatingShelfHook?.TryPressRight() == true)
        {
            pairedShelfRight = true;
            return 1;
        }
        if (msg == 0x205 && pairedShelfRight)
        {
            pairedShelfRight = false;
            MaintainMouseHook();
            return 1;
        }
        if (msg == 0x201) PrimaryPressed?.Invoke();
        ObserveShelfMouse(msg, data);
        if (!enabled) return CallNextHookEx(0, code, message, data);
        bool button = settings.Trigger == WheelTrigger.Middle && msg is 0x207 or 0x208 ||
            settings.Trigger == WheelTrigger.X1 && msg is 0x20B or 0x20C && (Marshal.ReadInt32(data, 8) >> 16) == 1 ||
            settings.Trigger == WheelTrigger.X2 && msg is 0x20B or 0x20C && (Marshal.ReadInt32(data, 8) >> 16) == 2;
        if (!button && pendingPresses == 0 && surface == null && !pairedClick) return CallNextHookEx(0, code, message, data);
        if (button)
        {
            pointer = Marshal.PtrToStructure<Point>(data);
            if (msg is 0x207 or 0x20B) { Begin(pointer); return 1; }
            if (captured) { captured = false; Queue(Work.Release); return 1; }
        }
        if (surface != null || pendingPresses != 0)
        {
            pointer = Marshal.PtrToStructure<Point>(data);
            switch (msg)
            {
                case 0x200:
                    if (!moveQueued) { moveQueued = true; Queue(Work.Move); }
                    break;
                case 0x20A:
                    Queue(Marshal.ReadInt32(data, 8) < 0 ? Work.Next : Work.Previous);
                    return 1;
                case 0x201:
                    pairedClick = true;
                    Queue(Work.Click);
                    return 1;
            }
        }
        if (msg == 0x202 && pairedClick) { pairedClick = false; MaintainMouseHook(); return 1; }
        return CallNextHookEx(0, code, message, data);
    }

    private void ObserveShelfMouse(int msg, nint data)
    {
        if (floatingShelfHook is not { } shelf) return;
        switch (msg)
        {
            case 0x201 when surface == null && pendingPresses == 0:
                shelf.Press(Marshal.PtrToStructure<Point>(data));
                break;
            case 0x200 when shelf.WantsMovement:
                shelf.Sample(Marshal.PtrToStructure<Point>(data), FloatingShelfHook.Now);
                break;
            case 0x200 when surface == null && pendingPresses == 0 && shelf.HoverTarget != null:
                shelf.ObserveHover(Marshal.PtrToStructure<Point>(data), FloatingShelfHook.Now);
                break;
            case 0x202 when shelf.WantsMovement:
                shelf.Release();
                break;
            default:
                return;
        }
        if (shelf.NeedsPolling && !shelfTimerRunning)
            shelfTimerRunning = SetTimer(owner, ShelfTimerId, 16, 0) != 0;
    }

    private void StopShelfTimer()
    {
        if (!shelfTimerRunning) return;
        KillTimer(owner, ShelfTimerId);
        shelfTimerRunning = false;
        MaintainShelfModifierHook(false);
    }

    private void MaintainShelfModifierHook(bool watch)
    {
        // A pending or visible wheel owns the same hook until it closes.
        if (surface != null || pendingPresses != 0 || captured) return;
        if (watch && keyHook == 0) keyHook = SetWindowsHookExW(13, keyProc, GetModuleHandleW(null), 0);
        if (!watch && keyHook != 0) { UnhookWindowsHookEx(keyHook); keyHook = 0; }
    }

    private nint KeyEvent(int code, nint message, nint data)
    {
        if (code < 0) return CallNextHookEx(0, code, message, data);
        int vk = Marshal.ReadInt32(data), msg = (int)message;
        bool down = msg is 0x100 or 0x104;
        if (surface == null && pendingPresses == 0 && !captured)
        {
            floatingShelfHook?.ObserveModifier(vk, down);
            return CallNextHookEx(0, code, message, data);
        }
        if (vk == 9)
        {
            if (down && !tabDown) Queue((GetAsyncKeyState(0x10) & 0x8000) != 0 ? Work.Previous : Work.Next);
            tabDown = down;
            return 1;
        }
        if (vk == 0x1B && down) { Queue(Work.Cancel); return 1; }
        if (captured && settings.IsKeyboardTrigger && !down && IsTriggerKeyOrModifier(vk))
        {
            captured = false;
            if (GetCursorPos(out var at)) pointer = at;
            Queue(Work.Release);
            if (vk == (int)registeredChord.Key) return 1;
        }
        return CallNextHookEx(0, code, message, data);
    }

    private bool IsTriggerKeyOrModifier(int vk)
    {
        if (!altRegistered) return false;
        if (vk == (int)registeredChord.Key) return true;
        uint mods = registeredChord.Modifiers;
        if ((mods & 1u) != 0 && vk is 0x12 or 0xA4 or 0xA5) return true;
        if ((mods & 2u) != 0 && vk is 0x11 or 0xA2 or 0xA3) return true;
        if ((mods & 4u) != 0 && vk is 0x10 or 0xA0 or 0xA1) return true;
        if ((mods & 8u) != 0 && vk is 0x5B or 0x5C) return true;
        return false;
    }

    private void Begin(Point at)
    {
        if (captured) return;
        captured = true;
        pointer = at;
        pendingPresses++;
        Queue(Work.Open);
    }

    private void Queue(Work what)
    {
        // Snapshot both ends of a gesture, even when two entire presses arrive before the UI thread renders.
        var input = new Input(what, pointer, what == Work.Open ? GetForegroundWindow() : foreground, captured);
        if (PostMessageW(owner, WorkMessage, 0, epoch)) pending.Enqueue(input);
    }

    private nint WindowEvent(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint reference)
    {
        try
        {
            if (msg == 0x312 && (int)wp == HotkeyId)
            {
                int vk = (int)registeredChord.Key;
                if (enabled && altRegistered && vk != 0 && GetCursorPos(out var at) && GetAsyncKeyState(vk) < 0)
                {
                    Begin(at);
                    // Install the release observer before returning to the message loop.
                    if (keyHook == 0) keyHook = SetWindowsHookExW(13, keyProc, GetModuleHandleW(null), 0);
                    if (keyHook == 0 || GetAsyncKeyState(vk) >= 0) Close();
                }
                return 0;
            }
            if (msg == WorkMessage)
            {
                if (enabled && !disposed && (int)lp == epoch && pending.TryDequeue(out var input)) Dispatch(input);
                return 0;
            }
            if (msg == 0x0113 && (nuint)wp == AnimTimerId)
            {
                if (surface != null && !disposed) Render();
                else StopAnimTimer();
                return 0;
            }
            if (msg == 0x0113 && (nuint)wp == ShelfTimerId)
            {
                if (floatingShelfHook is { } shelf)
                {
                    try
                    {
                        shelf.Poll();
                        MaintainShelfModifierHook(shelf.WatchesModifier);
                    }
                    catch (Exception ex)
                    {
                        shelf.Release();
                        StopShelfTimer();
                        Failed?.Invoke(ex);
                        return 0;
                    }
                }
                if (floatingShelfHook?.NeedsPolling != true) StopShelfTimer();
                return 0;
            }
            if (msg is 0x0015 or 0x001A or 0x031A) SystemAppearanceChanged?.Invoke();
            if (msg == 0x82) Dispose(); // WM_NCDESTROY
        }
        catch (Exception ex) { Close(); Failed?.Invoke(ex); }
        return DefSubclassProc(hwnd, msg, wp, lp);
    }

    private void Dispatch(Input input)
    {
        cursor = input.At;
        if (input.Kind == Work.Open)
        {
            pendingPresses--;
            if (input.Foreground != GetForegroundWindow()) { Close(); return; }
            if (surface != null) return;
            origin = cursor;
            foreground = input.Foreground;
            if (keyHook == 0) keyHook = SetWindowsHookExW(13, keyProc, GetModuleHandleW(null), 0);
            if (keyHook == 0 || !EnsureMouseHook()) throw new Win32Exception(Marshal.GetLastWin32Error());
            page = settings.ActivePage;
            hover = -1;
            hoverHubPage = -1;
            surface = RadialWheelSurface.AtCursor(origin, iconDirectory);
            foregroundHook = SetWinEventHook(3, 3, 0, foregroundProc, 0, 0, 0);
            Render();
            return;
        }
        if (input.Kind == Work.Move) moveQueued = false;
        if (surface == null) return;
        if (foreground != GetForegroundWindow()) { Close(); return; }
        switch (input.Kind)
        {
            case Work.Move:
                cursor = pointer;
                int hit = Hit();
                int nextHubPage = hit < 0 ? surface.HitHubPage(cursor, settings.Style, settings.Pages.Length) : -1;
                bool hubChanged = nextHubPage != hoverHubPage;
                hoverHubPage = nextHubPage;
                if (hit != hover)
                {
                    if (animations)
                    {
                        prevHover = hover;
                        hover = hit;
                        hoverAnimActive = true;
                        hoverStartTicks = Stopwatch.GetTimestamp();
                        EnsureAnimTimer();
                    }
                    else
                    {
                        prevHover = -1;
                        hover = hit;
                        hoverAnimActive = false;
                    }
                    Render();
                }
                else if (hubChanged)
                {
                    Render();
                }
                break;
            case Work.Next: Turn(1); break;
            case Work.Previous: Turn(-1); break;
            case Work.Click:
                if (surface.InCenter(input.At, settings.Style))
                {
                    int targetPage = surface.HitHubPage(input.At, settings.Style, settings.Pages.Length);
                    if (targetPage >= 0 && targetPage != page) JumpTo(targetPage);
                    else Turn(1);
                }
                else if (!input.Held) Complete();
                break;
            case Work.Release: Complete(); break;
            case Work.Cancel: Close(); break;
        }
    }

    private int Hit()
    {
        return Math.Abs(cursor.X - origin.X) + Math.Abs(cursor.Y - origin.Y) > 3
            ? surface!.Hit(cursor, settings.Style, settings.Count) : -1;
    }

    private void Complete()
    {
        int target = Hit();
        var action = target >= 0 ? settings.Pages[page].Slots[target] : null;
        if (action?.Id == "wheel-next" && settings.Pages.Length > 1)
        {
            Turn(1);
            return;
        }
        Close(cancelPending: false);
        if (action != null && action.Id != "wheel-next") execute(action);
    }

    private void Turn(int delta)
    {
        if (settings.Pages.Length < 2) return;
        int next = (page + delta + settings.Pages.Length) % settings.Pages.Length;
        SwitchPage(next, delta >= 0 ? 1 : -1);
    }

    private void JumpTo(int targetPage)
    {
        if (settings.Pages.Length < 2) return;
        int target = Math.Clamp(targetPage, 0, settings.Pages.Length - 1);
        if (target == page) { Turn(1); return; }
        int dir = RadialWheelSettings.ShortestFlipDirection(page, target, settings.Pages.Length);
        SwitchPage(target, dir);
    }

    private void SwitchPage(int nextPage, int direction)
    {
        int previous = page;
        page = nextPage;
        hover = -1;
        prevHover = -1;
        hoverHubPage = -1;
        hoverAnimActive = false;
        origin = cursor;
        if (animations)
        {
            flipActive = true;
            flipFromPage = previous;
            flipDir = direction;
            flipStartTicks = Stopwatch.GetTimestamp();
            EnsureAnimTimer();
        }
        else
        {
            flipActive = false;
        }
        Render();
    }

    private void EnsureAnimTimer()
    {
        if (!animTimerRunning && owner != 0)
            animTimerRunning = SetTimer(owner, AnimTimerId, 16, 0) != 0;
    }

    private void StopAnimTimer()
    {
        if (animTimerRunning && owner != 0)
        {
            KillTimer(owner, AnimTimerId);
            animTimerRunning = false;
        }
    }

    private RadialWheelSurface.WheelMotion SampleMotion()
    {
        double ringAngleRad = 0, ringScale = 1, ringOpacity = 1, hubPulse = 0;
        int displayPage = -1;
        if (flipActive)
        {
            double raw = Stopwatch.GetElapsedTime(flipStartTicks).TotalMilliseconds / FlipDurationMs;
            if (raw >= 1.0)
            {
                flipActive = false;
            }
            else if (raw < 0.36)
            {
                double u = raw / 0.36;
                double e = u * u;
                displayPage = flipFromPage;
                ringAngleRad = flipDir * (16.0 * Math.PI / 180.0) * e;
                ringScale = 1.0 - 0.08 * e;
                ringOpacity = 1.0 - 0.85 * e;
                hubPulse = Math.Sin(raw * Math.PI);
            }
            else
            {
                double u = (raw - 0.36) / 0.64;
                double e = 1.0 - Math.Pow(1.0 - u, 3);
                displayPage = page;
                ringAngleRad = -flipDir * (19.0 * Math.PI / 180.0) * (1.0 - e);
                ringScale = 0.91 + 0.09 * e;
                ringOpacity = 0.15 + 0.85 * e;
                hubPulse = Math.Sin(raw * Math.PI);
            }
        }

        double hoverProgress = 1.0, prevHoverProgress = 0.0;
        int fadingHover = -1;
        if (hoverAnimActive)
        {
            double raw = Stopwatch.GetElapsedTime(hoverStartTicks).TotalMilliseconds / HoverDurationMs;
            if (raw >= 1.0)
            {
                hoverAnimActive = false;
                prevHover = -1;
            }
            else
            {
                double e = 1.0 - Math.Pow(1.0 - raw, 3);
                hoverProgress = 0.32 + 0.68 * e;
                fadingHover = prevHover;
                prevHoverProgress = 0.68 * (1.0 - e);
            }
        }

        if (!flipActive && !hoverAnimActive)
            StopAnimTimer();

        return new(ringAngleRad, ringScale, ringOpacity, displayPage, fadingHover, hoverProgress, prevHoverProgress, hubPulse);
    }

    private void Render()
    {
        surface!.ConfigureTheme(accentArgb, brandIconPath);
        surface.SetMotion(SampleMotion());
        surface.Paint(settings, page, hover, dark, language, label, hoverHubPage);
    }

    private void MaintainMouseHook()
    {
        if (floatingShelfHook == null && (!enabled || settings.IsKeyboardTrigger) &&
            surface == null && pendingPresses == 0 && !pairedClick && !pairedShelfRight) DropMouseHook();
    }

    private void Close(bool cancelPending = true)
    {
        StopAnimTimer();
        flipActive = false;
        hoverAnimActive = false;
        prevHover = -1;
        if (cancelPending)
        {
            epoch++;
            pending.Clear();
            pendingPresses = 0;
            captured = moveQueued = false;
        }
        tabDown = false;
        hover = -1;
        hoverHubPage = -1;
        if (keyHook != 0) { UnhookWindowsHookEx(keyHook); keyHook = 0; }
        if (foregroundHook != 0) { UnhookWinEvent(foregroundHook); foregroundHook = 0; }
        surface?.Dispose();
        surface = null;
        if (!enabled) pairedClick = false;
        MaintainMouseHook();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        enabled = false;
        StopShelfTimer();
        floatingShelfHook?.Detach();
        floatingShelfHook = null;
        Close();
        if (altRegistered) UnregisterHotKey(owner, HotkeyId);
        DropMouseHook();
        RemoveWindowSubclass(owner, windowProc, SubclassId);
    }
}

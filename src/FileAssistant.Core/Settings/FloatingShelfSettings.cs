using System.Text.Json.Serialization;

namespace FileAssistant.Core.Settings;

public enum FloatingShelfDockSide { LastUsed, Left, Right }

public enum ShelfDragTrigger { Alt, Shift, RightButton, Off }

public sealed record FloatingShelfSettings
{
    public bool Enabled { get; init; } = true;
    public bool FixedEdge { get; init; }
    public bool AutoExpand { get; init; }
    public bool AutoCollapse { get; init; } = true;
    public int CollapseDelayMs { get; init; } = 800;
    public bool ShowCount { get; init; } = true;
    public bool RememberReferences { get; init; }
    public string? DockMonitor { get; init; }
    public double DockHeightRatio { get; init; } = .5;
    public bool AutoClose { get; init; } = true;
    public int EmptyCloseSeconds { get; init; } = 8;
    public int IdleCollapseSeconds { get; init; } = 60;
    public ShelfDragTrigger DragTrigger { get; init; } = ShelfDragTrigger.Alt;
    public bool ShowOnDrag { get; init; }
    public bool ShowOnShake { get; init; }
    public bool ShowAtEdge { get; init; } = true;
    public FloatingShelfDockSide DockSide { get; init; }
    public FloatingShelfDockSide LastDockSide { get; init; } = FloatingShelfDockSide.Right;
    public bool KeepAfterDrag { get; init; } = true;
    public bool PauseWhenGlobalInputPaused { get; init; } = true;
    public bool SyncWithStaging { get; init; }

    [JsonIgnore]
    public FloatingShelfDockSide EffectiveDockSide => DockSide == FloatingShelfDockSide.LastUsed ? LastDockSide : DockSide;

    internal FloatingShelfSettings Normalize() => this with
    {
        DragTrigger = Enum.IsDefined(DragTrigger) ? DragTrigger : ShelfDragTrigger.Alt,
        CollapseDelayMs = CollapseDelayMs is 300 or 800 or 1500 or 3000 ? CollapseDelayMs : 800,
        DockHeightRatio = DockHeightRatio is >= 0 and <= 1 ? DockHeightRatio : .5,
        EmptyCloseSeconds = EmptyCloseSeconds is 3 or 8 or 20 ? EmptyCloseSeconds : 8,
        IdleCollapseSeconds = IdleCollapseSeconds is 30 or 60 or 180 ? IdleCollapseSeconds : 60,
        DockSide = Enum.IsDefined(DockSide) ? DockSide : FloatingShelfDockSide.LastUsed,
        LastDockSide = LastDockSide == FloatingShelfDockSide.Left ? FloatingShelfDockSide.Left : FloatingShelfDockSide.Right
    };
}

namespace FileAssistant.Core.Settings;

public enum WheelStyle { Petals, Disc, Cards, Minimal }
public enum WheelTrigger { X1, Middle, AltQ, X2, Custom }

public sealed record WheelAction(string Id, string Label = "", string Value = "", string Icon = "key", string? IconPath = null);

public sealed record WheelPage
{
    // Reducing the visible sector count preserves actions in the hidden positions.
    public WheelAction?[] Slots { get; init; } = new WheelAction?[8];
}

public sealed record RadialWheelSettings
{
    public const string DefaultKeyboardTrigger = "Alt+Q";
    public bool Enabled { get; init; } = true;
    public WheelStyle Style { get; init; }
    public WheelTrigger Trigger { get; init; }
    public string CustomTrigger { get; init; } = DefaultKeyboardTrigger;
    public int Count { get; init; } = 8;
    public int ActivePage { get; init; }
    public WheelPage[] Pages { get; init; } = [new(), new()];
    public WheelAction[] CustomActions { get; init; } = [];

    public bool IsKeyboardTrigger => Trigger is WheelTrigger.AltQ or WheelTrigger.Custom;
    public string EffectiveKeyboardTrigger => Trigger == WheelTrigger.Custom && IsValidCustomTrigger(CustomTrigger)
        ? CustomTrigger : DefaultKeyboardTrigger;

    public bool UsesChord(ShortcutChord chord) => TryGetKeyboardChord(out var trigger) && trigger == chord;

    public bool TryGetKeyboardChord(out ShortcutChord chord)
    {
        if (!IsKeyboardTrigger) { chord = default; return false; }
        return ShortcutChord.TryParse(EffectiveKeyboardTrigger, out chord);
    }

    public static bool IsValidCustomTrigger(string? text)
    {
        if (!ShortcutChord.TryParse(text, out var chord)) return false;
        bool isFunctionKey = chord.Key is >= 0x70 and <= 0x87;
        bool hasGlobalModifier = (chord.Modifiers & (1u | 2u | 8u)) != 0;
        return isFunctionKey || hasGlobalModifier;
    }

    public static string CanonicalChord(ShortcutChord chord)
    {
        var parts = new List<string>(5);
        if ((chord.Modifiers & 2u) != 0) parts.Add("Ctrl");
        if ((chord.Modifiers & 1u) != 0) parts.Add("Alt");
        if ((chord.Modifiers & 4u) != 0) parts.Add("Shift");
        if ((chord.Modifiers & 8u) != 0) parts.Add("Win");
        if (ShortcutChord.KeyName(chord.Key) is { } key) parts.Add(key);
        return string.Join('+', parts);
    }

    public static int HitHubPageArc(double x, double y, double hubRadius, int pageCount)
    {
        if (pageCount <= 1 || hubRadius <= 0) return -1;
        double r = Math.Sqrt(x * x + y * y);
        if (r < 0.52 * hubRadius || r > hubRadius) return -1;
        double deg = (Math.Atan2(x, -y) * 180.0 / Math.PI + 360.0) % 360.0;
        int idx = (int)(deg / (360.0 / pageCount));
        return Math.Clamp(idx, 0, pageCount - 1);
    }

    public static int ShortestFlipDirection(int currentPage, int targetPage, int pageCount)
    {
        if (pageCount <= 1 || currentPage == targetPage) return 1;
        int cw = (targetPage - currentPage + pageCount) % pageCount;
        int ccw = (currentPage - targetPage + pageCount) % pageCount;
        return cw <= ccw ? 1 : -1;
    }

    public static (double Inner, double Outer, double Gap) GetStyleDimensions(WheelStyle style) => style switch
    {
        WheelStyle.Disc => (48, 152, 1),
        WheelStyle.Minimal => (52, 154, 0.8),
        WheelStyle.Cards => (50, 156, 0),
        _ => (54, 160, 4.4)
    };

    public static double GetCardCenterRadius(int slotCount) => slotCount switch
    {
        4 => 112,
        6 => 118,
        _ => 124
    };

    public static (int Slot, bool Hub, int HubPage) HitTest(double dx, double dy, WheelStyle style, int slotCount, int pageCount)
    {
        var (inner, outer, _) = GetStyleDimensions(style);
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double hubR = inner - 5;
        if (distance <= hubR)
            return (-1, true, HitHubPageArc(dx, dy, hubR, pageCount));

        double maxOuter = style == WheelStyle.Cards ? 175 : outer + 5;
        if (distance < inner || distance > maxOuter || slotCount <= 0)
            return (-1, false, -1);

        return (SlotFromAngle(Math.Atan2(dx, -dy), slotCount), false, -1);
    }

    public static int SlotFromAngle(double angle, int slotCount) =>
        ((int)Math.Floor(angle * slotCount / Math.Tau + 0.5) + slotCount) % slotCount;

    public static uint BlendArgb(uint bg, uint fg, double ratio, uint alpha)
    {
        int br = (int)((bg >> 16) & 255), bgc = (int)((bg >> 8) & 255), bb = (int)(bg & 255);
        int fr = (int)((fg >> 16) & 255), fgc = (int)((fg >> 8) & 255), fb = (int)(fg & 255);
        uint r = (uint)Math.Clamp((int)Math.Round(br + (fr - br) * ratio), 0, 255);
        uint g = (uint)Math.Clamp((int)Math.Round(bgc + (fgc - bgc) * ratio), 0, 255);
        uint b = (uint)Math.Clamp((int)Math.Round(bb + (fb - bb) * ratio), 0, 255);
        return ((alpha & 255) << 24) | (r << 16) | (g << 8) | b;
    }

    public static uint WithAlpha(uint color, uint alpha) => ((alpha & 255) << 24) | (color & 0x00FF_FFFFu);

    public RadialWheelSettings Normalize()
    {
        WheelPage[] pages = Pages is { Length: > 0 and <= 5 } ? Pages : Pages is { Length: > 5 } ? Pages[..5] : [new()];
        for (int i = 0; i < pages.Length; i++)
        {
            var page = pages[i];
            var slots = page?.Slots;
            if (slots is { Length: 8 } && slots.All(a => a == null || WheelCatalog.IsValid(a))) continue;
            if (ReferenceEquals(pages, Pages)) pages = (WheelPage[])pages.Clone();
            var valid = new WheelAction?[8];
            for (int j = 0; j < Math.Min(8, slots?.Length ?? 0); j++)
                if (slots![j] is { } a && WheelCatalog.IsValid(a)) valid[j] = a;
            pages[i] = new() { Slots = valid };
        }
        var custom = CustomActions ?? [];
        if (custom.Any(a => !WheelCatalog.IsCustom(a) || !WheelCatalog.IsValid(a)))
            custom = custom.Where(a => WheelCatalog.IsCustom(a) && WheelCatalog.IsValid(a)).ToArray();
        string normalizedTrigger = IsValidCustomTrigger(CustomTrigger) && ShortcutChord.TryParse(CustomTrigger, out var parsedTrigger)
            ? CanonicalChord(parsedTrigger) : DefaultKeyboardTrigger;
        return this with
        {
            Count = Count is 4 or 6 or 8 ? Count : 8, ActivePage = Math.Clamp(ActivePage, 0, pages.Length - 1),
            Pages = pages, CustomActions = custom,
            Style = Enum.IsDefined(Style) ? Style : WheelStyle.Petals,
            Trigger = Enum.IsDefined(Trigger) ? Trigger : WheelTrigger.X1,
            CustomTrigger = normalizedTrigger
        };
    }

    private RadialWheelSettings ReplaceSlots(int page, WheelAction?[] slots)
    {
        var pages = (WheelPage[])Pages.Clone();
        pages[page] = pages[page] with { Slots = slots };
        return this with { Pages = pages };
    }

    public RadialWheelSettings Bind(int page, int slot, WheelAction? action)
    {
        if ((uint)page >= Pages.Length || (uint)slot >= Count || action != null && !WheelCatalog.IsValid(action)) return this;
        var slots = (WheelAction?[])Pages[page].Slots.Clone();
        slots[slot] = action;
        return ReplaceSlots(page, slots);
    }

    public RadialWheelSettings Swap(int page, int from, int to)
    {
        if ((uint)page >= Pages.Length || (uint)from >= Count || (uint)to >= Count || from == to) return this;
        var slots = (WheelAction?[])Pages[page].Slots.Clone();
        (slots[from], slots[to]) = (slots[to], slots[from]);
        return ReplaceSlots(page, slots);
    }

    public RadialWheelSettings Fill(int page, IEnumerable<WheelAction> actions)
    {
        if ((uint)page >= Pages.Length) return this;
        var slots = (WheelAction?[])Pages[page].Slots.Clone();
        using var items = actions.Where(WheelCatalog.IsValid).GetEnumerator();
        for (int i = 0; i < Count; i++)
            if (slots[i] == null)
            {
                if (!items.MoveNext()) break;
                slots[i] = items.Current;
            }
        return ReplaceSlots(page, slots);
    }

    public RadialWheelSettings AddPage() => Pages.Length >= 5 ? this :
        this with { Pages = [.. Pages, new WheelPage()], ActivePage = Pages.Length };

    public RadialWheelSettings DeletePage(int page)
    {
        if (Pages.Length <= 1 || (uint)page >= Pages.Length) return this;
        return this with { Pages = Pages.Where((_, i) => i != page).ToArray(),
            ActivePage = page < ActivePage ? ActivePage - 1 : Math.Min(ActivePage, Pages.Length - 2) };
    }
}

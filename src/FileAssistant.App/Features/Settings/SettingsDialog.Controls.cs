using FileAssistant.App.Controls;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    private Style LocalStyle(string key) => (Style)Resources[key];
    private static SolidColorBrush ColorBrush(int rgb, byte alpha = 255) =>
        new(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private TextBlock Label(string value, string style = "SettingLabel") => new() { Text = value, Style = LocalStyle(style) };
    private static FontIcon Icon(string glyph, double size = 16) => new() { Glyph = glyph, FontSize = size };
    private static StackPanel Horizontal(double gap, params UIElement[] elements)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap, VerticalAlignment = VerticalAlignment.Center };
        foreach (var el in elements) panel.Children.Add(el);
        return panel;
    }
    private static SettingsFlowPanel Flow(double gap, params UIElement[] elements)
    {
        var panel = new SettingsFlowPanel { Gap = gap };
        foreach (var el in elements) panel.Children.Add(el);
        return panel;
    }

    private static void NameControl(DependencyObject control, string name, string? id = null)
    {
        AutomationProperties.SetName(control, name);
        if (id is not null) AutomationProperties.SetAutomationId(control, id);
        ToolTipService.SetToolTip(control, name);
    }

    private Border IconBadge(string glyph, double boxSize = 32, double iconSize = 15, Color? tintColor = null)
    {
        var icon = Icon(glyph, iconSize);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        if (tintColor is { } c)
        {
            bool light = ActualTheme == ElementTheme.Light;
            icon.Foreground = new SolidColorBrush(c);
            return new Border
            {
                Width = boxSize,
                Height = boxSize,
                CornerRadius = new(boxSize >= 36 ? 9 : 8),
                BorderThickness = new(1),
                Background = new SolidColorBrush(Color.FromArgb((byte)(light ? 24 : 36), c.R, c.G, c.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(light ? 52 : 70), c.R, c.G, c.B)),
                VerticalAlignment = VerticalAlignment.Center,
                UseLayoutRounding = true,
                Child = icon
            };
        }
        icon.Style = LocalStyle("SettingEngineIconGlyph");
        return new Border
        {
            Width = boxSize,
            Height = boxSize,
            CornerRadius = new(boxSize >= 36 ? 9 : 8),
            BorderThickness = new(1),
            Style = LocalStyle("SettingIconBadge"),
            VerticalAlignment = VerticalAlignment.Center,
            UseLayoutRounding = true,
            Child = icon
        };
    }

    private Color ThemeBrushColor(string resourceKey, Color fallback)
    {
        string themeKey = ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        if (TryFindThemeBrush(Application.Current.Resources, themeKey, resourceKey, out var themedColor))
            return themedColor;
        if (Application.Current.Resources.TryGetValue(resourceKey, out var value) && value is SolidColorBrush brush)
            return brush.Color;
        return fallback;
    }

    private static bool TryFindThemeBrush(ResourceDictionary dict, string themeKey, string resourceKey, out Color color)
    {
        if (dict.ThemeDictionaries.TryGetValue(themeKey, out var themeObj) && themeObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(resourceKey, out var val) && val is SolidColorBrush b)
        {
            color = b.Color;
            return true;
        }
        for (int i = dict.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (TryFindThemeBrush(dict.MergedDictionaries[i], themeKey, resourceKey, out color))
                return true;
        }
        color = default;
        return false;
    }

    private Border TintedIconBadge(string glyph, string brushKey, double boxSize = 32, double iconSize = 15) =>
        IconBadge(glyph, boxSize, iconSize, ThemeBrushColor(brushKey, Color.FromArgb(255, 0x28, 0x70, 0x46)));

    private FrameworkElement Texts(string title, string? description = null, string? glyph = null, Color? badgeTint = null)
    {
        var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(Label(title));
        if (!string.IsNullOrEmpty(description)) stack.Children.Add(Label(description, "SettingCaption"));
        if (glyph is null) return stack;
        return Leading(IconBadge(glyph, 32, 14.5, badgeTint), stack);
    }

    private static Grid Leading(FrameworkElement leading, FrameworkElement inner)
    {
        var grid = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.Children.Add(leading);
        Grid.SetColumn(inner, 1);
        grid.Children.Add(inner);
        return grid;
    }

    private static FrameworkElement Pair(FrameworkElement left, FrameworkElement? right, double minInline, int stackAt = int.MaxValue)
    {
        if (right is null) return left;
        var panel = new SettingsPairPanel { MinimumInlineWidth = minInline, StackAt = stackAt };
        panel.Children.Add(left);
        panel.Children.Add(right);
        return panel;
    }

    private Border Card(FrameworkElement content, double minHeight = 52) =>
        new() { Style = LocalStyle("SettingCard"), Child = content, MinHeight = minHeight };

    private Border Hairline(Thickness margin, double opacity = 0.65) =>
        new() { Height = 1, Margin = margin, Opacity = opacity, Style = LocalStyle("SettingRule") };

    private void ShowRowWhen((Border Row, Border? Divider) row, Func<AppSettings, bool> condition)
    {
        Bind(s =>
        {
            var visibility = Visible(condition(s));
            row.Row.Visibility = visibility;
            if (row.Divider is not null) row.Divider.Visibility = visibility;
        });
    }

    private sealed class BentoGroupBuilder
    {
        private readonly SettingsDialog owner;
        private readonly StackPanel stack = new();
        private bool hasRows;

        internal BentoGroupBuilder(SettingsDialog owner) => this.owner = owner;

        internal (Border Row, Border? Divider) AddCustom(FrameworkElement content, double minHeight = 52, Thickness? padding = null, double dividerLeft = 60, Style? rowStyle = null)
        {
            Border? divider = null;
            if (hasRows)
            {
                divider = owner.Hairline(new(dividerLeft, 0, dividerLeft == 0 ? 0 : 16, 0));
                stack.Children.Add(divider);
            }
            hasRows = true;
            var row = new Border
            {
                Padding = padding ?? new(16, 11, 16, 11),
                MinHeight = minHeight,
                Child = content
            };
            if (rowStyle is not null) row.Style = rowStyle;
            stack.Children.Add(row);
            return (row, divider);
        }

        internal Border AddSubheader(string title, string? rightBadge = null)
        {
            if (hasRows)
                stack.Children.Add(owner.Hairline(new(0)));
            var left = owner.Label(title, "SettingCaption");
            left.FontSize = 11.5;
            left.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            FrameworkElement child = left;
            if (!string.IsNullOrEmpty(rightBadge))
            {
                var right = owner.Label(rightBadge, "SettingCaption");
                right.FontSize = 11;
                right.HorizontalAlignment = HorizontalAlignment.Right;
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                Place(grid, left, 0);
                Place(grid, right, 1);
                child = grid;
            }
            var bar = new Border
            {
                Style = owner.LocalStyle("SettingSubheaderBar"),
                BorderThickness = new(0, 0, 0, 1),
                Child = child
            };
            stack.Children.Add(bar);
            hasRows = false; // Subheader already renders its own bottom hairline
            return bar;
        }

        internal Border? AddInlineElement(FrameworkElement element, double dividerLeft = 0)
        {
            Border? divider = null;
            if (hasRows)
            {
                divider = owner.Hairline(new(dividerLeft, 0, dividerLeft == 0 ? 0 : 16, 0));
                stack.Children.Add(divider);
            }
            hasRows = true;
            stack.Children.Add(element);
            return divider;
        }

        internal (Border Row, Border? Divider) Row(string title, FrameworkElement? control = null, string? desc = null, string? glyph = null, double minInline = 383, Color? badgeTint = null, string? badgeBrushKey = null) =>
            AddCustom(Pair(owner.Texts(title, desc, glyph, badgeTint ?? (badgeBrushKey is not null ? owner.ThemeBrushColor(badgeBrushKey, Color.FromArgb(255, 0x2E, 0x7D, 0x63)) : null)), control, minInline), desc is null ? 50 : 58, dividerLeft: glyph is null ? 16 : 60);

        internal (Border Row, Border? Divider) SwitchRow(string title, Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set,
            string? desc = null, string? glyph = null, Color? badgeTint = null, string? badgeBrushKey = null) =>
            Row(title, owner.Switch(title, get, set), desc, glyph, 210, badgeTint, badgeBrushKey);

        internal (Border Row, Border? Divider) ChoiceRow<TValue>(string title, Func<AppSettings, TValue> get, Func<AppSettings, TValue, AppSettings> set,
            (TValue Value, string Label)[] options, string? desc = null, string? glyph = null, Color? badgeTint = null, string? badgeBrushKey = null) =>
            Row(title, owner.Select(title, get, v => owner.Save(s => set(s, v)), options), desc, glyph, badgeTint: badgeTint, badgeBrushKey: badgeBrushKey);

        internal Border Build() => new() { Style = owner.LocalStyle("SettingGroupCard"), Child = stack };
    }

    private Border BentoGroup(Action<BentoGroupBuilder> build)
    {
        var builder = new BentoGroupBuilder(this);
        build(builder);
        return builder.Build();
    }

    private void Row(StackPanel group, string title, FrameworkElement? control = null, string? desc = null, string? glyph = null, double minInline = 383)
    {
        group.Children.Add(Card(Pair(Texts(title, desc, glyph), control, minInline), desc is null ? 50 : 58));
    }

    private Button ActionButton(string label, Func<Task> action, bool danger = false, Func<bool>? canExecute = null)
    {
        var button = new Button { Content = label, Style = LocalStyle(danger ? "SettingDangerButton" : "SettingButton") };
        if (canExecute is not null) button.IsEnabled = canExecute();
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { Notify(T("操作未完成", "Could not complete the action"), FormatActionError(error), InfoBarSeverity.Error); }
            finally { button.IsEnabled = canExecute?.Invoke() ?? true; }
        };
        return button;
    }

    private ToggleSwitch Switch(string title, Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set)
    {
        var item = new ToggleSwitch
        {
            OnContent = null, OffContent = null, MinWidth = 0, MinHeight = 24, Padding = new(0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        NameControl(item, title);
        Bind(s => item.IsOn = get(s));
        item.Toggled += async (_, _) =>
        {
            if (applying) return;
            var value = item.IsOn;
            await Save(s => set(s, value));
        };
        return item;
    }

    private void SwitchRow(StackPanel cards, string title, Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set,
        string? desc = null, string? glyph = null) =>
        Row(cards, title, Switch(title, get, set), desc, glyph, 210);

    private SelectionDropDown Select<TValue>(string title, Func<AppSettings, TValue> get, Func<TValue, Task> choose,
        (TValue Value, string Label)[] options, double width = 212)
    {
        var control = new SelectionDropDown
        {
            Style = LocalStyle("SettingDropDownStyle"),
            MinWidth = 0, Width = width, FontSize = 12.5,
            ItemsSource = options.Select((o, i) => new SelectionOption(i, o.Label)).ToArray()
        };
        NameControl(control, title);
        Bind(s =>
        {
            int index = Array.FindIndex(options, o => EqualityComparer<TValue>.Default.Equals(get(s), o.Value));
            control.SelectedValue = index;
            ToolTipService.SetToolTip(control, index < 0 ? title : title + " · " + options[index].Label);
        });
        control.SelectionCommitted += async (_, _) =>
        {
            if (applying || control.SelectedValue < 0) return;
            try { await choose(options[control.SelectedValue].Value); }
            catch (Exception error) { Notify(T("未能更改此选项", "Could not change this setting"), FormatActionError(error), InfoBarSeverity.Error); }
            finally { if (opened) Rebind(); }
        };
        return control;
    }

    private void ChoiceRow<TValue>(StackPanel cards, string title, Func<AppSettings, TValue> get, Func<AppSettings, TValue, AppSettings> set,
        (TValue Value, string Label)[] options, string? desc = null, string? glyph = null) =>
        Row(cards, title, Select(title, get, v => Save(s => set(s, v)), options), desc, glyph);

    private Border Segments<TValue>(string title, Func<AppSettings, TValue> get, Func<TValue, Task> select, (TValue Value, string Name)[] options)
    {
        var group = Flow(2);
        foreach (var option in options)
        {
            var button = new ToggleButton
            {
                Style = LocalStyle("SettingSegment"), Content = option.Name
            };
            NameControl(button, title + " · " + option.Name);
            Bind(s =>
            {
                var selected = EqualityComparer<TValue>.Default.Equals(get(s), option.Value);
                button.IsChecked = selected;
                button.FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            });
            button.Click += async (_, _) =>
            {
                button.IsChecked = true;
                await select(option.Value);
                if (opened) Rebind();
            };
            group.Children.Add(button);
        }
        return new Border
        {
            Style = LocalStyle("SettingInset"), CornerRadius = new(9), Padding = new(3), BorderThickness = new(1), Child = group
        };
    }

    private Expander Disclosure(string title, FrameworkElement header, FrameworkElement contents, bool expanded, bool inline = false, bool flushContent = false)
    {
        var headerHost = new Border { Padding = new(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Stretch, Child = header };
        FrameworkElement body = contents;
        if (flushContent)
        {
            var flushStack = new StackPanel();
            flushStack.Children.Add(Hairline(new(0)));
            flushStack.Children.Add(contents);
            body = flushStack;
        }
        var contentHost = new Border { Padding = flushContent ? new(0) : new(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Stretch, Child = body };
        var panel = new Expander
        {
            Style = LocalStyle(inline ? "SettingInlineExpander" : "SettingExpander"),
            Header = headerHost,
            Content = contentHost,
            IsExpanded = expanded
        };
        if (inline)
        {
            panel.Resources["ExpanderHeaderBorderThickness"] = new Thickness(0);
            panel.Resources["ExpanderContentBorderThickness"] = new Thickness(0);
            panel.Resources["ExpanderHeaderBackground"] = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            panel.Resources["ExpanderContentBackground"] = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        }
        if (flushContent)
        {
            panel.Padding = new Thickness(0);
            panel.Resources["ExpanderContentPadding"] = new Thickness(0);
        }
        AutomationProperties.SetName(panel, title);
        return panel;
    }

    private static void Place(Grid grid, FrameworkElement element, int col = 0, int row = 0)
    {
        Grid.SetColumn(element, col);
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

}

/// <summary>Keep each setting's value beside its label when both fit, then reflow it below at narrow widths.</summary>
internal sealed partial class SettingsPairPanel : Panel
{
    internal double MinimumInlineWidth { get; init; }
    internal int StackAt { get; init; } = int.MaxValue;
    private const double Gap = 12;
    private const double MinimumLabelWidth = 88;
    private bool stacked;

    protected override Size MeasureOverride(Size available)
    {
        var left = Children[0]; var right = Children[1];
        var width = available.Width;
        var valueBudget = Math.Max(0, width - MinimumLabelWidth - Gap);
        stacked = width < MinimumInlineWidth || right is SettingsFlowPanel flow && flow.Children.Count >= StackAt;
        if (!stacked)
        {
            right.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            stacked = right.DesiredSize.Width > valueBudget;
        }
        right.Measure(new(stacked ? width : valueBudget, double.PositiveInfinity));
        left.Measure(new(stacked ? width : Math.Max(0, width - right.DesiredSize.Width - Gap), double.PositiveInfinity));
        return stacked
            ? new(Math.Max(left.DesiredSize.Width, right.DesiredSize.Width), Math.Ceiling(left.DesiredSize.Height + 6 + right.DesiredSize.Height))
            : new(left.DesiredSize.Width + Gap + right.DesiredSize.Width, Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var left = Children[0]; var right = Children[1];
        var rw = Math.Min(final.Width, right.DesiredSize.Width);
        if (stacked)
        {
            left.Arrange(new(0, 0, final.Width, left.DesiredSize.Height));
            right.Arrange(new(0, left.DesiredSize.Height + 6, right is SettingsFlowPanel ? final.Width : rw, right.DesiredSize.Height));
        }
        else
        {
            left.Arrange(new(0, (final.Height - left.DesiredSize.Height) / 2, Math.Max(0, final.Width - rw - Gap), left.DesiredSize.Height));
            right.Arrange(new(final.Width - rw, (final.Height - right.DesiredSize.Height) / 2, rw, right.DesiredSize.Height));
        }
        return final;
    }
}

/// <summary>Wrap buttons, volume chips, and removable exclusion tags without a horizontal scrollbar.</summary>
internal sealed partial class SettingsFlowPanel : Panel
{
    internal double Gap { get; init; } = 6;
    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(new(available.Width, double.PositiveInfinity));
        return Layout(available.Width, arrange: false);
    }
    protected override Size ArrangeOverride(Size final)
    {
        Layout(final.Width, arrange: true);
        return final;
    }
    private Size Layout(double width, bool arrange)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var gap = UseLayoutRounding ? Math.Round(Gap * scale, MidpointRounding.AwayFromZero) / scale : Gap;
        if (UseLayoutRounding && double.IsFinite(width)) width = Math.Floor(width * scale + .0001) / scale;
        var tolerance = UseLayoutRounding ? .49 / scale : .5;
        double x = 0, y = 0, rowHeight = 0, used = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var w = Math.Min(width, child.DesiredSize.Width);
            if (x > 0 && x + w > width + tolerance) { x = 0; y += rowHeight + gap; rowHeight = 0; }
            if (arrange) child.Arrange(new(x, y, w, child.DesiredSize.Height));
            used = Math.Max(used, x + w);
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            x += w + gap;
        }
        return new(Math.Ceiling(used), Math.Ceiling(y + rowHeight));
    }
}

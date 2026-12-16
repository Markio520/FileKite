using FileAssistant.Core.Features.FloatingShelf;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.FloatingShelf;

internal sealed partial class FloatingShelfWindow
{
    private readonly List<string> orderedPaths = [];
    private TextBlock? scopeLabel;
    private Action? refreshViewport;

    private ScrollViewer CreateVirtualList()
    {
        var viewer = new ScrollViewer { HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (entries.Count == 0)
        {
            var empty = new StackPanel { Spacing = 6, Margin = new Thickness(6, 28, 6, 0) };
            empty.Children.Add(Icon("\uE896", 28, Secondary));
            empty.Children.Add(Label(T("把文件或文件夹拖到这里", "Drop files or folders here"), 13));
            var note = Label(T("只记录引用，不改动原件", "Only references are stored. Originals stay in place."), 11, Secondary);
            note.TextWrapping = TextWrapping.Wrap;
            empty.Children.Add(note);
            viewer.Content = empty;
            return viewer;
        }

        const int line = 41;
        var slots = new List<(int Top, string Heading, FloatingShelfEntry? File)>();
        int top = 0;
        foreach (var group in entries.GroupBy(DirectoryLabel, StringComparer.OrdinalIgnoreCase))
        {
            slots.Add((top, group.Key, null));
            top += 24;
            foreach (var entry in group)
            {
                orderedPaths.Add(entry.Path);
                slots.Add((top, "", entry));
                top += line;
            }
        }
        var canvas = new Canvas { Height = top, VerticalAlignment = VerticalAlignment.Top };
        viewer.Content = canvas;
        var visible = new Dictionary<int, FrameworkElement>();
        void RenderRows()
        {
            if (disposed || viewer != scroll || dragging || viewer.ActualHeight <= 0) return;
            double first = viewer.VerticalOffset - line, last = viewer.VerticalOffset + viewer.ActualHeight + line;
            for (int index = 0; index < slots.Count; index++)
            {
                var slot = slots[index];
                if (slot.Top + line < first || slot.Top > last)
                {
                    if (visible.Remove(index, out var old))
                    {
                        canvas.Children.Remove(old);
                        rows.RemoveAll(row => row.Row == old);
                    }
                    continue;
                }
                if (!visible.TryGetValue(index, out var element))
                {
                    if (slot.File is { } entry) element = CreateRow(entry);
                    else
                    {
                        var heading = Label(slot.Heading, 11, Secondary);
                        heading.FontWeight = FontWeights.SemiBold;
                        heading.Height = 24;
                        ToolTipService.SetToolTip(heading, slot.Heading);
                        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
                        element = heading;
                    }
                    Canvas.SetTop(element, slot.Top);
                    visible.Add(index, element);
                    canvas.Children.Add(element);
                }
                element.Width = Math.Max(0, viewer.ActualWidth - 10);
            }
        }
        refreshViewport = RenderRows;
        viewer.Loaded += (_, _) => RenderRows();
        viewer.SizeChanged += (_, _) => RenderRows();
        viewer.ViewChanged += (_, _) => RenderRows();
        return viewer;
    }
}

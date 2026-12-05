using FileAssistant.App.Controls;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Resources;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckDropDownAndVolumes(FrameworkElement root)
    {
        using var island = new DesktopWindowXamlSource();
        island.Initialize(Window.AppWindow.Id);
        var owner = new Grid { RequestedTheme = root.ActualTheme, UseLayoutRounding = true };
        island.Content = owner;
        var bridge = island.SiteBridge;
        bridge.MoveAndResize(new RectInt32(0, 0, 1800, 1300));
        bridge.Show();
        await Until(() => owner.IsLoaded, "Volume test host did not load.");
        var dialog = new SettingsDialog(owner, initialPage: "search");
        var opened = dialog.ShowAsync();
        try
        {
            await Until(() => SettingsDialog.IsOpen, "Search settings did not open.");
            var field = typeof(SettingsDialog).GetField("volumeHost", InstancePrivate)!;
            await Until(() => field.GetValue(dialog) is Panel panel && panel.Children.OfType<ToggleButton>().Any(),
                "Search settings did not load the volume chip style.");
            var flow = (Panel)field.GetValue(dialog)!;
            var style = ((ToggleButton)flow.Children[0]).Style;
            var pair = (Panel)flow.Parent;
            foreach (var scale in new[] { 1f, 1.25f, 1.5f, 1.75f })
            {
                bridge.OverrideScale = scale;
                await Until(() => Math.Abs(owner.XamlRoot.RasterizationScale - scale) < .001, "DPI switch failed.");
                foreach (var count in new[] { 2, 3, 4, 6 })
                foreach (var width in new[] { 263.6, 397.2, 516.4 })
                {
                    flow.Children.Clear();
                    for (int i = 0; i < count; i++)
                        flow.Children.Add(new ToggleButton { Style = style, Width = 126.4 + i % 3 * 3.2, Content = $"✓ {(char)('C' + i)}:  Local disk" });
                    pair.Width = width;
                    dialog.UpdateLayout();
                    var label = Bounds((FrameworkElement)pair.Children[0], pair);
                    var chips = flow.Children.Cast<FrameworkElement>().Select(chip => Bounds(chip, pair)).ToArray();
                    foreach (var chip in chips)
                    {
                        Require(chip.Height > 10 && chip.Y >= 0 && chip.Y + chip.Height <= pair.ActualHeight + .55 &&
                            chip.X >= 0 && chip.X + chip.Width <= pair.ActualWidth + .55,
                            $"Clipped volume at {scale} / {count} / {width}: {chip}, pair {pair.ActualWidth} × {pair.ActualHeight}, flow {Bounds(flow, pair)}, desired {flow.DesiredSize}.");
                        Require(count < 3 || chip.Y >= label.Y + label.Height - .55, "Volume overlaps its label.");
                    }
                    for (int i = 1; i < chips.Length; i++)
                        Require(chips[i].X >= chips[i - 1].X + chips[i - 1].Width - .55 ||
                            chips[i].Y >= chips[i - 1].Y + chips[i - 1].Height - .55, "Two volume chips overlap.");
                    evidence.Add(new { scale, count, width, rows = chips.Select(r => r.Y).Distinct().Count(), pair.ActualHeight });
                }
            }
        }
        finally { dialog.Hide(); await opened; }

        var selector = new SelectionDropDown { ItemsSource = new SelectionOption[] { new(0, "All types"), new(1, "Images") } };
        var combo = new ComboBox { ItemsSource = new[] { "Mouse X1", "Middle mouse" }, SelectedIndex = 0 };
        var host = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        host.Children.Add(selector);
        host.Children.Add(combo);
        owner.Children.Add(host);
        foreach (var id in new[] { "sand", "charcoal", "frost", "ocean", "linen", "forest", "studio", "espresso" })
        {
            var palette = (WorkspacePalette)Application.Current.Resources["Palette_" + id];
            await Preferences.UpdateAsync(s => s with { Mode = palette.Light ? AppearanceMode.Light : AppearanceMode.Dark, Palette = id });
            owner.RequestedTheme = palette.Light ? ElementTheme.Light : ElementTheme.Dark;
            await Settle(owner);
            var flyout = (Flyout)selector.Flyout;
            flyout.ShowAt(selector);
            await Until(() => flyout.IsOpen, "Selection dropdown did not open.");
            var list = (ListView)flyout.Content;
            await Settle(list);
            foreach (var text in new[] { "All types", "Images" })
            {
                var label = Elements(list).OfType<TextBlock>().Single(b => b.Text == text);
                Require(ColorOf(label.Foreground) == palette.Text, $"Dropdown {id} / {text} has {ColorOf(label.Foreground)}, expected {palette.Text}.");
            }
            flyout.Hide();
            await Until(() => !flyout.IsOpen, "Selection dropdown did not close.");
            combo.IsDropDownOpen = true;
            await Until(() => combo.ContainerFromIndex(1) is ComboBoxItem, "ComboBox did not create both containers.");
            foreach (var i in new[] { 0, 1 })
            {
                var item = (ComboBoxItem)combo.ContainerFromIndex(i);
                Require(ColorOf(item.Foreground) == palette.Text, $"ComboBox {id} / {i} has incorrect foreground.");
            }
            combo.IsDropDownOpen = false;
            evidence.Add(new { palette = id, textColor = palette.Text.ToString(), nativeComboAndSelection = true });
        }
    }
}

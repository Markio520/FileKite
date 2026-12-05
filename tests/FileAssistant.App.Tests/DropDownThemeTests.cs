using System.Xml.Linq;

namespace FileAssistant.App.Tests;

public sealed class DropDownThemeTests
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("HighContrast")]
    public void ItemForegroundsFollowTheirTheme(string theme)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "StartupXaml", "Resources");
        var themeFile = XElement.Load(Path.Combine(path, "WorkspaceTheme.xaml"));
        XName key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        var items = themeFile.Descendants().Single(e => (string?)e.Attribute(key) == theme).Elements()
            .ToDictionary(e => e.Attribute(key)!.Value);
        var normal = items["WorkspaceTextBrush"].Attribute("Color")!.Value;
        foreach (var name in new[] { "ListViewItemForeground", "ComboBoxItemForeground", "ComboBoxItemForegroundPressed",
            "ComboBoxItemForegroundPointerOver", "ComboBoxItemForegroundSelected", "ComboBoxItemForegroundSelectedPressed",
            "ComboBoxItemForegroundSelectedPointerOver", "ComboBoxItemForegroundSelectedUnfocused" })
        {
            var expected = theme == "HighContrast"
                ? name.EndsWith("Foreground") ? "{ThemeResource SystemColorWindowTextColor}" : "{ThemeResource SystemColorHighlightTextColor}"
                : normal;
            Assert.Equal(expected, items[name].Attribute("Color")!.Value);
        }
        var styles = XElement.Load(Path.Combine(path, "SelectionControls.xaml"));
        var style = styles.Elements().Single(e => (string?)e.Attribute(key) == "SelectionDropDownItemStyle");
        Assert.Contains(style.Elements(), e => (string?)e.Attribute("Property") == "Foreground" &&
            (string?)e.Attribute("Value") == "{ThemeResource WorkspaceTextBrush}");
        var presenter = style.Descendants().Single(e => e.Name.LocalName == "ListViewItemPresenter");
        Assert.Equal("{TemplateBinding Foreground}", (string?)presenter.Attribute("Foreground"));
        Assert.Equal("{ThemeResource ComboBoxItemForegroundSelected}", (string?)presenter.Attribute("SelectedForeground"));
        Assert.Equal("{ThemeResource ComboBoxItemForegroundPointerOver}", (string?)presenter.Attribute("PointerOverForeground"));
        Assert.Contains(presenter.Descendants(), e => (string?)e.Attribute("Target") == "ItemPresenter.Foreground" &&
            (string?)e.Attribute("Value") == "{ThemeResource ComboBoxItemForegroundPressed}");
    }
}

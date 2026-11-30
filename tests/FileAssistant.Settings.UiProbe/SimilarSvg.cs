using FileAssistant.App.Controls;
using FileAssistant.App.Features.Duplicates;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Duplicates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckSimilarSvg(WorkspacePage workspace)
    {
        var fixture = Directory.CreateDirectory(Path.Join(profile, "similar-svg")).FullName;
        string Svg(int scale) => $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="{160 * scale}" height="{120 * scale}" viewBox="0 0 160 120">
              <rect width="160" height="120" fill="#efefd9"/>
              <rect x="12" y="10" width="72" height="52" fill="#264863"/>
              <circle cx="116" cy="80" r="23" fill="#aa4036"/>
            </svg>
            """;
        foreach (var (name, markup) in new[] { ("large.svg", Svg(2)), ("small.svg", Svg(1)),
            ("declared.svg", "<!DOCTYPE svg>\n" + Svg(1)), ("malformed.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect>") })
            File.WriteAllText(Path.Join(fixture, name), markup);

        typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, ["duplicates"]);
        var page = (DuplicateView)((ContentPresenter)workspace.FindName("DuplicateHost")).Content;
        await Until(() => page.IsLoaded, "Duplicate workbench did not load.");
        ((SelectionDropDown)page.FindName("Mode")).SelectedValue = (int)DuplicateMode.SimilarImages;
        ((CheckBox)page.FindName("IncludeSmall")).IsChecked = true;
        await (Task)typeof(DuplicateView).GetMethod("OpenScopeAsync", InstancePrivate)!.Invoke(page, [fixture, null, true])!;
        await (Task)typeof(DuplicateView).GetField("running", InstancePrivate)!.GetValue(page)!;
        await Settle(page);

        var gallery = (GridView)page.FindName("GalleryStage");
        var status = ((TextBlock)page.FindName("StatusText")).Text;
        var heading = ((TextBlock)page.FindName("EmptyTitle")).Text;
        evidence.Add(new { scope = "mixed-svg", status, heading, groups = gallery.Items.Count });
        Require(gallery.Items.Count == 1 && status.Contains("已跳过 2 张", StringComparison.Ordinal),
            $"The SVG batch did not return one group and skip only the two rejected files. {heading} / {status}");
        var row = (DuplicateGroupRow)gallery.Items[0];
        Require(row.Group.Files.Select(file => Path.GetFileName(file.Path)).SequenceEqual(new[] { "large.svg", "small.svg" }) &&
            row.Group.Similarity >= 88 && row.Group.ImageSizes is { } sizes && sizes.Values.ToHashSet().SetEquals([(320u, 240u), (160u, 120u)]),
            "The valid SVG sizes or group members were lost.");
        await Until(() => ((Image)page.FindName("HeroImage")).Source is not null, "The SVG preview was not decoded.");
        typeof(DuplicateView).GetMethod("ToggleCompare", InstancePrivate)!.Invoke(page, null);
        await Until(() => Elements((Grid)page.FindName("LargePair")).OfType<Image>().Count(image => image.Source is not null) == 2,
            "Both valid SVG previews should decode in the comparison.");
        await SaveWorkspacePhoto("similar-svg-comparison");
        InvokeButton((Button)page.FindName("CloseExpanded"));
    }
}

using System.Collections.Frozen;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Core.Models;

public readonly record struct FileCategoryEntry(
    SpaceKind SpaceKind,
    string CopyFolder,
    int IconTone,
    string IconGlyph,
    bool IsCleanupPhoto = false,
    bool IsCleanupVideo = false,
    bool IsCleanupPackage = false,
    bool IsCleanupDocument = false,
    bool IsCopyDocumentOrSheet = false,
    bool IsCopyImage = false);

/// <summary>
/// Single source of truth mapping file extensions (without leading dot) to Search, Space Analysis,
/// Duplicate Review, Copy &amp; Organize folders, and UI tone/glyph visuals.
/// </summary>
public static class FileCategoryCatalog
{
    public const string ImageExtensionList = "jpg;jpeg;png;webp;gif;bmp;tif;tiff;heic;heif;avif;svg;ico;jxl";
    public const string DocumentExtensionList = "pdf;doc;docx;docm;odt;xls;xlsx;xlsm;ods;ppt;pptx;pptm;ppsx;odp;txt;md;markdown;csv;tsv;rtf;log;wps;epub";
    public const string ArchiveExtensionList = "zip;7z;rar;tar;gz;bz2;xz;tgz;iso";
    public const string VideoExtensionList = "mp4;mov;mkv;avi;wmv;webm;m4v;flv";
    public const string AudioExtensionList = "mp3;wav;flac;aac;m4a;ogg;opus;wma;aiff;aif";
    public const string ExecutableExtensionList = "exe;msi;com;bat;cmd";
    public const string ApplicationExtensionList = "exe;lnk;bat;cmd;msi";
    public const string MediaExtensionList = VideoExtensionList + ";" + AudioExtensionList;

    private static readonly FrozenSet<string> SheetSet =
        new[] { "xls", "xlsx", "ods", "csv", "tsv", "xlsm" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> PresentationSet =
        new[] { "ppt", "pptx", "pptm", "odp", "ppsx" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> CopyInstallerSet =
        new[] { "exe", "msi", "msix", "msixbundle", "appx", "appxbundle", "bat", "cmd" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> CleanupPackageExtras =
        new[] { "cab", "msi", "msix", "msixbundle", "appx", "appxbundle", "exe", "apk", "dmg" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> SpaceProgramExtras =
        new[] { "dll", "sys", "appx", "msix", "lib", "ps1" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static FrozenDictionary<string, FileCategoryEntry> ByExtension { get; } = BuildTable();

    private static FrozenDictionary<string, FileCategoryEntry> BuildTable()
    {
        var map = new Dictionary<string, FileCategoryEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var ext in ImageExtensionList.Split(';'))
        {
            map[ext] = new(
                SpaceKind.Image,
                CopyFolder: "图片",
                IconTone: 2,
                IconGlyph: "\uEB9F",
                IsCleanupPhoto: true,
                IsCopyImage: true);
        }

        foreach (var ext in DocumentExtensionList.Split(';'))
        {
            string copyFolder = SheetSet.Contains(ext)
                ? "表格"
                : PresentationSet.Contains(ext)
                    ? "演示"
                    : ext.Equals("log", StringComparison.OrdinalIgnoreCase)
                        ? "其他文件"
                        : "文档";
            bool copyDocOrSheet = !ext.Equals("log", StringComparison.OrdinalIgnoreCase);
            map[ext] = new(
                SpaceKind.Document,
                CopyFolder: copyFolder,
                IconTone: 3,
                IconGlyph: "\uE8A5",
                IsCleanupDocument: true,
                IsCopyDocumentOrSheet: copyDocOrSheet);
        }

        foreach (var ext in ArchiveExtensionList.Split(';'))
        {
            map[ext] = new(
                SpaceKind.Archive,
                CopyFolder: "压缩包",
                IconTone: 5,
                IconGlyph: "\uF012",
                IsCleanupPackage: true);
        }

        foreach (var ext in VideoExtensionList.Split(';'))
        {
            map[ext] = new(
                SpaceKind.Video,
                CopyFolder: "音视频",
                IconTone: 4,
                IconGlyph: "\uE714",
                IsCleanupVideo: true);
        }

        foreach (var ext in AudioExtensionList.Split(';'))
        {
            map[ext] = new(
                SpaceKind.Audio,
                CopyFolder: "音视频",
                IconTone: 4,
                IconGlyph: "\uE8D6");
        }

        foreach (var ext in ExecutableExtensionList.Split(';').Concat(SpaceProgramExtras).Concat(CleanupPackageExtras).Concat(CopyInstallerSet))
        {
            if (map.ContainsKey(ext)) continue;
            bool isSpaceProgram = ExecutableExtensionList.Split(';').Contains(ext, StringComparer.OrdinalIgnoreCase) || SpaceProgramExtras.Contains(ext);
            map[ext] = new(
                isSpaceProgram ? SpaceKind.Program : SpaceKind.Other,
                CopyFolder: CopyInstallerSet.Contains(ext) ? "安装程序" : "其他文件",
                IconTone: 0,
                IconGlyph: "\uE8A5",
                IsCleanupPackage: CleanupPackageExtras.Contains(ext));
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public static ReadOnlySpan<char> BareExtension(ReadOnlySpan<char> pathOrName)
    {
        var ext = Path.GetExtension(pathOrName);
        return ext.Length > 0 && ext[0] == '.' ? ext[1..] : ext;
    }

    public static bool TryLookup(ReadOnlySpan<char> pathOrName, out FileCategoryEntry entry)
    {
        var bare = BareExtension(pathOrName);
        if (bare.IsEmpty)
        {
            entry = default;
            return false;
        }
        return ByExtension.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(bare, out entry);
    }

    public static SpaceKind SpaceKindOf(ReadOnlySpan<char> name, bool isDirectory) =>
        isDirectory
            ? SpaceKind.Folder
            : TryLookup(name, out var entry)
                ? entry.SpaceKind
                : SpaceKind.Other;

    public static string CopyCategoryFolder(ReadOnlySpan<char> path) =>
        TryLookup(path, out var entry) ? entry.CopyFolder : "其他文件";

    public static bool MatchesGatherFilter(ReadOnlySpan<char> path, GatherFilter filter)
    {
        if (filter == GatherFilter.All) return true;
        if (!TryLookup(path, out var entry)) return false;
        return filter switch
        {
            GatherFilter.DocumentsAndSheets => entry.IsCopyDocumentOrSheet,
            GatherFilter.Images => entry.IsCopyImage,
            _ => true
        };
    }

    public static bool IsPhoto(ReadOnlySpan<char> path) =>
        TryLookup(path, out var entry) && entry.IsCleanupPhoto;

    public static CleanupKind CleanupKindOf(DuplicateGroup group, long largeFileLimit)
    {
        var first = group.Files[0];
        if (group.ImageSizes is not null) return CleanupKind.Photos;
        if (TryLookup(first.Path, out var entry))
        {
            if (entry.IsCleanupPhoto) return CleanupKind.Photos;
            if (entry.IsCleanupVideo) return CleanupKind.Videos;
            if (entry.IsCleanupPackage) return CleanupKind.Archives;
            if (entry.IsCleanupDocument) return CleanupKind.Documents;
        }
        return first.Size >= largeFileLimit ? CleanupKind.LargeFiles : CleanupKind.Other;
    }

    public static (int Tone, string Glyph) VisualFor(ReadOnlySpan<char> pathOrExtension, bool isDirectory)
    {
        if (isDirectory) return (1, "\uE8B7");
        ReadOnlySpan<char> bare = pathOrExtension.Contains('.') || pathOrExtension.Contains('\\') || pathOrExtension.Contains('/')
            ? BareExtension(pathOrExtension)
            : pathOrExtension;
        if (!bare.IsEmpty && ByExtension.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(bare, out var entry))
            return (entry.IconTone, entry.IconGlyph);
        return (0, "\uE8A5");
    }
}

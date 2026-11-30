using CommunityToolkit.Mvvm.ComponentModel;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;

namespace FileAssistant.App.Features.Duplicates;

/// <summary>
/// A single copy inside a duplicate group, displayed in the right-pane copy decision list.
/// </summary>
public sealed class DuplicateCopyRow(DuplicateGroupRow owner, DuplicateFile file) : ObservableObject
{
    public DuplicateGroupRow Owner => owner;
    public DuplicateFile File => file;
    public string Path => file.Path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string ShortDirectory
    {
        get
        {
            var parts = Directory.Split(System.IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 3) return Directory;
            return $"{parts[0]}\\…\\{parts[^2]}\\{parts[^1]}";
        }
    }
    public string Modified => DateTime.FromFileTimeUtc(file.Stamp.Modified).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string SizeText => FileDisplay.Size(file.Size);
    public string MetaLine => $"{SizeText}  ·  {Modified}";
    public string Dimensions => owner.Group.ImageSizes?.TryGetValue(Path, out var sz) == true ? $"{sz.Width} × {sz.Height}" : "";
    public Visibility DimensionsVisibility => Dimensions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public bool IsKeeper => owner.Review.KeepsOriginal && ReferenceEquals(owner.Review.Original, file);
    public Visibility KeepBadge => IsKeeper ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RemoveBadge => IsKeeper ? Visibility.Collapsed : Visibility.Visible;
    public void RefreshState()
    {
        OnPropertyChanged(nameof(IsKeeper));
        OnPropertyChanged(nameof(KeepBadge));
        OnPropertyChanged(nameof(RemoveBadge));
    }
}

/// <summary>
/// Flat row representing a single duplicate file cluster (no ugly "第1组/第2组" box wrapper).
/// Used by both Mode 1 (flat list) and Mode 3 (visual gallery).
/// </summary>
public sealed class DuplicateGroupRow : ObservableObject
{
    internal DuplicateGroupRow(CleanupGroup review, Func<string, Task<DuplicateArtwork>> loadPhoto)
    {
        Review = review;
        LoadPhoto = loadPhoto;
        Primary = review.Original;
    }

    internal Func<string, Task<DuplicateArtwork>> LoadPhoto { get; }
    public CleanupGroup Review { get; }
    public DuplicateGroup Group => Review.Group;
    public DuplicateFile Primary { get; private set; }

    public string Name => System.IO.Path.GetFileName(Primary.Path);
    public string Path => Primary.Path;
    public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string KindLabel => Review.Kind switch
    {
        CleanupKind.Videos => "视频",
        CleanupKind.Photos => "图片",
        CleanupKind.Archives => "压缩与安装包",
        CleanupKind.LargeFiles => "大文件",
        CleanupKind.Documents => "文档",
        _ => "其他"
    };
    public string MatchLabel => Group.Similarity is int s ? $"相似 {s}%" : "完全一致";
    public string SubLine => $"{(Extension.Length > 0 ? Extension : KindLabel)} · {MatchLabel} · 可清理 {RemoveCount} 份";
    public int CopyCount => Group.Files.Count;
    public int RemoveCount => Review.RemoveCount;
    public string CopyCountText => $"{CopyCount} 份";
    public string SingleSizeText => FileDisplay.Size(Primary.Size);
    public string ReclaimText => FileDisplay.Size(Review.Bytes);
    public string GalleryBadge => $"{CopyCount} 份 · 省 {ReclaimText}";
    public string Glyph => Review.Kind switch
    {
        CleanupKind.Archives => "\uE7B8",
        CleanupKind.Videos => "\uE8B2",
        CleanupKind.LargeFiles => "\uEDA2",
        CleanupKind.Photos => "\uEB9F",
        _ => "\uE8A5"
    };
    public bool IsPhoto => CleanupReview.IsPhoto(Path);
    public Visibility PictureVisibility => IsPhoto ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IconVisibility => IsPhoto ? Visibility.Collapsed : Visibility.Visible;

    private WeakReference<Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap>? thumbnail;
    private string? loadingPath;
    public Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap? Thumbnail
    {
        get
        {
            if (thumbnail?.TryGetTarget(out var existing) == true) return existing;
            if (IsPhoto && loadingPath != Path)
            {
                loadingPath = Path;
                _ = FetchThumbnailAsync(Path);
            }
            return null;
        }
    }

    private async Task FetchThumbnailAsync(string path)
    {
        try
        {
            var art = await LoadPhoto(path);
            if (art.Bitmap is null || Path != path) return;
            thumbnail = new(art.Bitmap);
            OnPropertyChanged(nameof(Thumbnail));
        }
        catch (OperationCanceledException) { }
        finally { if (loadingPath == path) loadingPath = null; }
    }

    public DuplicateCopyRow[] CreateCopies() => Group.Files.Select(f => new DuplicateCopyRow(this, f)).ToArray();

    public void ChooseKeeper(DuplicateFile? file)
    {
        if (file is null) Review.ClearKeeper();
        else Review.Choose(file);
        Primary = Review.Original;
        thumbnail = null;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(SingleSizeText));
        OnPropertyChanged(nameof(ReclaimText));
        OnPropertyChanged(nameof(SubLine));
        OnPropertyChanged(nameof(GalleryBadge));
        OnPropertyChanged(nameof(PictureVisibility));
        OnPropertyChanged(nameof(IconVisibility));
        OnPropertyChanged(nameof(Thumbnail));
    }
}

public sealed record DuplicateNavItem(string Key, string Title, string Glyph, string Meta, bool IsActive);

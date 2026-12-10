namespace FileAssistant.Core.Paths;

/// <summary>
/// Allocation-light Windows local/UNC path validation, normalization, and subtree containment checks.
/// </summary>
public static class WindowsPathSyntax
{
    public static string NormalizeLocal(string path, string invalidPathMessage = "请选择本地磁盘上的完整文件或文件夹路径。")
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length is < 3 or > 32767 || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] is not ('\\' or '/') || path.AsSpan(2).Contains(':'))
            throw new IOException(invalidPathMessage);

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        ValidateRelativeSegments(full.AsSpan(Path.GetPathRoot(full)!.Length), checkMaxSegmentLength: true);
        return full;
    }

    public static string NormalizeLocalOrUnc(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("路径不能为空。", nameof(path));
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ArgumentException("请使用完整本地或网络共享路径：" + path, nameof(path));

        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("无法识别路径根目录：" + path, nameof(path));

        var normalized = Path.TrimEndingDirectorySeparator(full);
        if (normalized.Length > root.Length)
        {
            var rel = normalized.AsSpan(root.Length).TrimStart(Path.DirectorySeparatorChar);
            foreach (var range in rel.Split(Path.DirectorySeparatorChar))
            {
                var segment = rel[range];
                if (segment.Length > 255 || segment.EndsWith('.') || segment.EndsWith(' ') || segment.Contains(':'))
                    throw new ArgumentException("目标路径段超长或包含 Windows 不允许的字符：" + path, nameof(path));
            }
        }
        return normalized;
    }

    /// <summary>
    /// Checks whether already-normalized <paramref name="path"/> equals or is located inside already-normalized <paramref name="parent"/>.
    /// Correctly handles drive roots such as <c>C:\</c> without producing a double separator.
    /// </summary>
    public static bool IsSameOrUnder(ReadOnlySpan<char> path, ReadOnlySpan<char> parent)
    {
        if (parent.IsEmpty || path.Length < parent.Length) return false;
        if (!path[..parent.Length].Equals(parent, StringComparison.OrdinalIgnoreCase)) return false;
        if (path.Length == parent.Length) return true;
        char lastParent = parent[^1];
        if (lastParent == Path.DirectorySeparatorChar || lastParent == Path.AltDirectorySeparatorChar)
            return true;
        char next = path[parent.Length];
        return next == Path.DirectorySeparatorChar || next == Path.AltDirectorySeparatorChar;
    }

    public static bool EqualsNormalized(ReadOnlySpan<char> left, ReadOnlySpan<char> right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private static void ValidateRelativeSegments(ReadOnlySpan<char> relative, bool checkMaxSegmentLength)
    {
        relative = relative.TrimStart(Path.DirectorySeparatorChar);
        if (relative.IsEmpty) return;
        foreach (var range in relative.Split(Path.DirectorySeparatorChar))
        {
            var segment = relative[range];
            if (segment.IsEmpty) continue;
            if (segment.EndsWith(' ') || segment.EndsWith('.'))
                throw new IOException("路径带有不明确的尾部空格或句点，无法安全处理。");
            if (checkMaxSegmentLength && segment.Length > 255)
                throw new IOException("路径段长度超过 Windows 限制，无法安全处理。");
        }
    }
}

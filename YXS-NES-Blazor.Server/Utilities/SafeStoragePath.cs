using System.Text.RegularExpressions;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>集中校验持久化路径片段，并保证最终路径不能逃逸指定根目录。</summary>
public static partial class SafeStoragePath
{
    [GeneratedRegex("^[\\p{L}\\p{N}_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentPattern();

    public static string CombineUnderRoot(string root, params string[] segments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (segments.Length == 0) throw new ArgumentException("至少需要一个路径片段", nameof(segments));

        foreach (var segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment)
                || Path.IsPathRooted(segment)
                || segment is "." or ".."
                || segment.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0
                || !SegmentPattern().IsMatch(segment))
            {
                throw new ArgumentException($"非法存储标识：{segment}");
            }
        }

        var canonicalRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(new[] { canonicalRoot }.Concat(segments).ToArray()));
        var prefix = canonicalRoot + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("目标路径超出允许的存储根目录");
        return fullPath;
    }
}

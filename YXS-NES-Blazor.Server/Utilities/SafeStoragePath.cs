using System.Text;
using System.Text.RegularExpressions;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>集中校验持久化路径片段，并保证最终路径不能逃逸指定根目录。</summary>
/// <remarks>
/// 存储标识统一采用 Unicode Form C 单一规范：非 Form C 输入直接拒绝（不做静默规范化），
/// 避免同一逻辑名因组合字符差异落到不同目录。Windows 保留设备名（CON/PRN/AUX/NUL/COMn/LPTn）
/// 按存储格式在所有平台一律拒绝，防止 Linux 上创建后迁移到 Windows 产生不可恢复目录。
/// </remarks>
public static partial class SafeStoragePath
{
    [GeneratedRegex("^[\\p{L}\\p{N}_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentPattern();

    // Windows 保留设备名（含上标数字变体 U+00B9/U+00B2/U+00B3，其属于 \p{N} 会通过 SegmentPattern）
    [GeneratedRegex("^(CON|PRN|AUX|NUL|(COM|LPT)[1-9\\u00B9\\u00B2\\u00B3])$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsReservedNamePattern();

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
                || !SegmentPattern().IsMatch(segment)
                || !segment.IsNormalized(NormalizationForm.FormC)
                || WindowsReservedNamePattern().IsMatch(segment))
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

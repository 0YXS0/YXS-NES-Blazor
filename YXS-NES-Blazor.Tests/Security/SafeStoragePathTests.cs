using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Security;

/// <summary>
/// 对应《测试与验收策略》v3.0 §3 / §11.1：存储路径安全基线。
/// 存储标识统一采用 Unicode Form C 单一规范（非 Form C 输入拒绝）；
/// Windows 保留设备名按存储格式在所有平台一律拒绝。
/// </summary>
public sealed class SafeStoragePathTests
{
    private static string TestRoot => Path.Combine(Path.GetTempPath(), "yxs-nes-path-tests");

    // === 合法输入：现有中英文、数字、下划线、连字符必须保留 ===

    [Theory]
    [InlineData("User_01")]
    [InlineData("abcdef123456")]
    [InlineData("中文用户")]
    [InlineData("ROM-2026")]
    [InlineData("CONSOLE")]        // 非保留名（保留名必须整段精确匹配）
    [InlineData("NUL1")]           // NUL 后跟数字不是保留设备名
    public void CombineUnderRoot_ValidSegment_StaysStrictlyInsideCanonicalRoot(string segment)
    {
        var result = SafeStoragePath.CombineUnderRoot(TestRoot, segment);

        var canonicalRoot = Path.GetFullPath(TestRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Assert.StartsWith(canonicalRoot + Path.DirectorySeparatorChar, result);
        Assert.Equal(segment, Path.GetFileName(result));
    }

    [Fact]
    public void CombineUnderRoot_MaxLength64Segment_IsAccepted()
    {
        var segment = new string('a', 64);
        var result = SafeStoragePath.CombineUnderRoot(TestRoot, segment);
        Assert.Equal(segment, Path.GetFileName(result));
    }

    [Fact]
    public void CombineUnderRoot_MultipleSegments_ComposeInOrder()
    {
        var result = SafeStoragePath.CombineUnderRoot(TestRoot, "User_01", "abcdef123456");
        Assert.Equal(Path.Combine(Path.GetFullPath(TestRoot), "User_01", "abcdef123456"), result);
    }

    // === 非法输入表驱动：遍历、绝对路径、分隔符、空白、点段 ===

    [Theory]
    // 点段与遍历
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("...")]
    [InlineData("../escape")]
    [InlineData("..\\escape")]
    // 两类分隔符
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("/abs")]
    [InlineData("\\abs")]
    // 绝对路径（Windows 与 POSIX 形式在所有平台都必须拒绝）
    [InlineData("C:\\evil")]
    [InlineData("C:/evil")]
    [InlineData("C:")]
    [InlineData("/etc/passwd")]
    [InlineData("\\\\server\\share")]
    // 空白
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("a b")]              // 内嵌空格
    // 尾随点 / 尾随空格（Windows 文件系统会静默截断，必须拒绝）
    [InlineData("segment.")]
    [InlineData("segment ")]
    [InlineData(" segment")]
    // 其他非法字符
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a|b")]
    [InlineData("a<b>c")]
    [InlineData("a\"b")]
    [InlineData("a\0b")]
    public void CombineUnderRoot_IllegalSegment_IsRejectedOnAllPlatforms(string segment)
    {
        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(TestRoot, segment));
    }

    [Fact]
    public void CombineUnderRoot_IdeographicSpaceSegment_IsRejected()
    {
        // U+3000 全角空格（源码用码点构造，避免编码歧义）
        var segment = ((char)0x3000).ToString();
        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(TestRoot, segment));
    }

    [Fact]
    public void CombineUnderRoot_OverlongSegment_IsRejected()
    {
        var segment = new string('a', 65);
        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(TestRoot, segment));
    }

    // === Unicode 规范化：统一 Form C，规范化别名不得落到不同目录 ===

    [Fact]
    public void CombineUnderRoot_DecomposedFormD_IsRejected_ComposedFormC_IsAccepted()
    {
        // 用码点显式构造：U+00E9 = e-acute（预组合 Form C），U+0301 = 组合重音（Form D 别名）
        var composed = "caf" + (char)0x00E9;
        var decomposed = "cafe" + (char)0x0301;

        Assert.True(composed.IsNormalized(System.Text.NormalizationForm.FormC));
        Assert.False(decomposed.IsNormalized(System.Text.NormalizationForm.FormC));

        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(TestRoot, decomposed));

        var result = SafeStoragePath.CombineUnderRoot(TestRoot, composed);
        Assert.Equal(composed, Path.GetFileName(result));
    }

    // === Windows 保留设备名：按存储格式跨平台拒绝 ===

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("Con")]
    [InlineData("PRN")]
    [InlineData("AUX")]
    [InlineData("NUL")]
    [InlineData("nul")]
    [InlineData("COM1")]
    [InlineData("com9")]
    [InlineData("LPT1")]
    [InlineData("lpt9")]
    public void CombineUnderRoot_WindowsReservedDeviceName_IsRejectedOnAllPlatforms(string segment)
    {
        // 不做平台跳过：Linux 上创建保留名目录再迁移到 Windows 会不可恢复，因此统一拒绝
        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(TestRoot, segment));
    }

    [Fact]
    public void CombineUnderRoot_SuperscriptComLptVariants_AreRejected()
    {
        // COM/LPT + 上标数字（U+00B9 ¹ / U+00B2 ² / U+00B3 ³）同为 Windows 保留设备名，
        // 且上标数字属于 \p{N} 能通过字符白名单，必须单独拦截
        foreach (var superscript in new[] { (char)0x00B9, (char)0x00B2, (char)0x00B3 })
        {
            Assert.Throws<ArgumentException>(
                () => SafeStoragePath.CombineUnderRoot(TestRoot, "COM" + superscript));
            Assert.Throws<ArgumentException>(
                () => SafeStoragePath.CombineUnderRoot(TestRoot, "lpt" + superscript));
        }
    }

    // === 跨平台差异的显式条件断言（不以跳过代替校验） ===

    [Fact]
    public void CombineUnderRoot_PlatformRootednessDiverges_ButRejectionIsUniform()
    {
        // "C:" 仅在 Windows 上被视为有根路径；两个平台都必须拒绝（Linux 依赖字符白名单兜底）
        Assert.Equal(OperatingSystem.IsWindows(), Path.IsPathRooted("C:"));
        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(TestRoot, "C:"));

        // 反斜杠仅在 Windows 上是目录分隔符；两个平台都必须拒绝含反斜杠的片段
        Assert.Equal(OperatingSystem.IsWindows(), Path.DirectorySeparatorChar == '\\');
        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(TestRoot, "a\\b"));
    }

    // === 根前缀碰撞与大小写边界 ===

    [Fact]
    public void CombineUnderRoot_TrailingSeparatorOnRoot_YieldsSameCanonicalPath()
    {
        var withSeparator = TestRoot + Path.DirectorySeparatorChar;
        Assert.Equal(
            SafeStoragePath.CombineUnderRoot(TestRoot, "User_01"),
            SafeStoragePath.CombineUnderRoot(withSeparator, "User_01"));
    }

    [Fact]
    public void CombineUnderRoot_SiblingRootWithSamePrefix_CannotBeReachedFromSegments()
    {
        // 根 "store" 与兄弟目录 "store2" 前缀相同：结果必须严格位于 root + 分隔符之下
        var root = Path.Combine(Path.GetTempPath(), "yxs-nes-store");
        var result = SafeStoragePath.CombineUnderRoot(root, "User_01");

        var canonicalRoot = Path.GetFullPath(root);
        Assert.StartsWith(canonicalRoot + Path.DirectorySeparatorChar, result);
        Assert.False(result.StartsWith(canonicalRoot + "2", StringComparison.Ordinal));
    }

    [Fact]
    public void CombineUnderRoot_CaseVariantSegments_BothStayUnderRoot()
    {
        // 大小写归属由文件系统决定，路径安全层只保证两者都不逃逸根目录
        var upper = SafeStoragePath.CombineUnderRoot(TestRoot, "USER");
        var lower = SafeStoragePath.CombineUnderRoot(TestRoot, "user");

        var prefix = Path.GetFullPath(TestRoot) + Path.DirectorySeparatorChar;
        Assert.StartsWith(prefix, upper);
        Assert.StartsWith(prefix, lower);
    }
}

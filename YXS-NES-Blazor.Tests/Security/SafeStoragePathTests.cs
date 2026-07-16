using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Security;

public sealed class SafeStoragePathTests
{
    [Fact]
    public void CombineUnderRoot_ValidSegments_StaysInsideRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "yxs-nes-path-tests");

        var result = SafeStoragePath.CombineUnderRoot(root, "User_01", "abcdef123456");

        Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, result);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("..\\escape")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void CombineUnderRoot_TraversalSegment_IsRejected(string segment)
    {
        var root = Path.Combine(Path.GetTempPath(), "yxs-nes-path-tests");
        Assert.Throws<ArgumentException>(() => SafeStoragePath.CombineUnderRoot(root, segment));
    }
}

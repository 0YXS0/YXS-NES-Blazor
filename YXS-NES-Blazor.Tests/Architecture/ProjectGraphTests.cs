using System.Xml.Linq;

namespace YXS_NES_Blazor.Tests.Architecture;

/// <summary>
/// 对应《测试与验收策略》v3.0 §6.1：项目图与分层架构约束。
/// 从实际 slnx / csproj 文件解析引用方向与目标框架；
/// 仓库根通过 AppContext.BaseDirectory 向上探测，不依赖硬编码绝对路径。
/// </summary>
public sealed class ProjectGraphTests
{
    private const string CoreProject = "VirtualNes.Core";
    private const string ServerProject = "YXS-NES-Blazor.Server";
    private const string WebProject = "YXS-NES-Blazor.Web";
    private const string TestsProject = "YXS-NES-Blazor.Tests";

    /// <summary>从测试输出目录向上定位包含解决方案文件的仓库根。</summary>
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "YXS-NES-Blazor.slnx")))
                return dir.FullName;
            dir = dir.Parent!;
        }
        throw new InvalidOperationException("未找到包含 YXS-NES-Blazor.slnx 的仓库根目录");
    }

    private static XDocument LoadProject(string projectName)
    {
        var path = Path.Combine(FindRepoRoot(), projectName, projectName + ".csproj");
        Assert.True(File.Exists(path), $"缺少项目文件：{projectName}.csproj");
        return XDocument.Load(path);
    }

    private static string GetTargetFramework(XDocument project)
        => project.Descendants("TargetFramework").Single().Value;

    /// <summary>返回 csproj 中所有 ProjectReference 指向的项目名（不含路径与扩展名）。</summary>
    private static string[] GetProjectReferences(XDocument project)
        => project.Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(
                e.Attribute("Include")!.Value.Replace('\\', '/')))
            .ToArray();

    [Fact]
    public void Solution_ContainsExactlyTheFourKnownProjects()
    {
        var slnx = XDocument.Load(Path.Combine(FindRepoRoot(), "YXS-NES-Blazor.slnx"));
        var projects = slnx.Descendants("Project")
            .Select(e => Path.GetFileNameWithoutExtension(
                e.Attribute("Path")!.Value.Replace('\\', '/')))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { CoreProject, ServerProject, TestsProject, WebProject }
                .OrderBy(n => n, StringComparer.Ordinal),
            projects);
    }

    [Fact]
    public void Core_TargetsNetStandard20_AndReferencesNoLayerAbove()
    {
        var core = LoadProject(CoreProject);

        Assert.Equal("netstandard2.0", GetTargetFramework(core));

        var references = GetProjectReferences(core);
        Assert.DoesNotContain(ServerProject, references);
        Assert.DoesNotContain(WebProject, references);
        Assert.Empty(references); // Core 是最底层，不允许任何项目引用
    }

    [Fact]
    public void Server_TargetsNet10_AndOnlyReferencesCore()
    {
        var server = LoadProject(ServerProject);

        Assert.Equal("net10.0", GetTargetFramework(server));

        var references = GetProjectReferences(server);
        Assert.Equal(new[] { CoreProject }, references);
        Assert.DoesNotContain(WebProject, references); // Server 不得反向依赖 UI 层
    }

    [Fact]
    public void Web_TargetsNet10_AndReferencesServerOnly()
    {
        var web = LoadProject(WebProject);

        Assert.Equal("net10.0", GetTargetFramework(web));
        Assert.Equal(new[] { ServerProject }, GetProjectReferences(web));
    }

    [Fact]
    public void Tests_TargetNet10()
    {
        Assert.Equal("net10.0", GetTargetFramework(LoadProject(TestsProject)));
    }
}

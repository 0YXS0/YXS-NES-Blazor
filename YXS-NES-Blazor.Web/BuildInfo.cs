using System.Reflection;

namespace YXS_NES_Blazor.Web;

/// <summary>
/// 程序集版本与构建信息，「关于」页与全局页脚共用。
/// <para>版本号来自仓库根目录 <c>Directory.Build.props</c> 的 <c>Version</c>；</para>
/// <para>构建时间由 Web 项目在编译期写入的程序集元数据提供，精确到秒。</para>
/// </summary>
public static class BuildInfo
{
    private static readonly Assembly s_assembly = typeof(BuildInfo).Assembly;

    /// <summary>语义化版本号（去掉 SourceLink 追加的 <c>+commit</c> 后缀）。</summary>
    public static string Version { get; } = ResolveVersion();

    /// <summary>构建时间，格式 <c>yyyy-MM-dd HH:mm:ss</c>（构建机本地时间）。</summary>
    public static string BuildTime { get; } = ResolveMetadata("BuildTime") ?? "未知";

    private static string ResolveVersion()
    {
        var informational = s_assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            return plusIndex > 0 ? informational[..plusIndex] : informational;
        }

        return s_assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private static string? ResolveMetadata(string key)
        => s_assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value;
}

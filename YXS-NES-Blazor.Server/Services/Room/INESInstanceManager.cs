using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// NES 实例管理器接口。Singleton 服务，管理联机房间的 NESRunner 实例字典。
/// </summary>
public interface INESInstanceManager
{
    /// <summary>为指定房间创建 NESRunner 实例</summary>
    Task<NESRunner?> CreateAsync(string roomId, string romId, bool fourPlayer = true);

    /// <summary>获取指定房间的 NESRunner 实例</summary>
    NESRunner? Get(string roomId);

    /// <summary>销毁指定房间的 NESRunner 实例并释放资源</summary>
    void Destroy(string roomId);

    /// <summary>当前活跃的 NES 实例数</summary>
    int ActiveCount { get; }
}

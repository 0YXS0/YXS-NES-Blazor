using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 输入轮询服务接口。
/// 维护各 SignalR 连接的输入状态，支持多玩家输入聚合。
/// </summary>
public interface IInputPollingService
{
    /// <summary>设置指定连接的输入状态</summary>
    void SetInput(string connectionId, int playerIndex, uint buttonFlags);

    /// <summary>获取聚合后的控制器状态（合并所有连接的输入）</summary>
    ControllerState GetAggregatedState();

    /// <summary>移除断开连接的输入状态</summary>
    void RemoveConnection(string connectionId);
}

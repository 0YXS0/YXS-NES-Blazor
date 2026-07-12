namespace YXS_NES_Blazor.Server.Services;

/// <summary>
/// 每个 Blazor Circuit 一个实例（Scoped），提供跨组件实例稳定的联机连接 ID。
/// 解决导航切出切回时组件重建导致 _myConnectionId 变化的问题。
/// </summary>
public class CircuitConnectionState
{
    public string ConnectionId { get; } = $"emu_{Guid.NewGuid():N}"[..16];
}

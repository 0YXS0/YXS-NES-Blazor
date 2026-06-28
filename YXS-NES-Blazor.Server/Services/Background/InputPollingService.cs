using System.Collections.Concurrent;
using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 输入轮询服务。
/// 维护各 SignalR 连接的输入状态，支持多玩家（最多 4 人）输入聚合。
/// 输入由 EmulatorHub/MultiplayerHub 主动推送，帧循环通过 <see cref="GetAggregatedState"/>
/// 获取合并后的 <see cref="ControllerState"/> 注入 NES 核心。
/// </summary>
public class InputPollingService : IInputPollingService
{
    private readonly ILogger<InputPollingService> _logger;

    /// <summary>
    /// 连接 ID → 该连接对应的控制器状态。
    /// 每个连接的 raw0-raw3 分别对应 Player 1-4 的按钮标志。
    /// </summary>
    private readonly ConcurrentDictionary<string, ControllerState> _inputs = new();

    public InputPollingService(ILogger<InputPollingService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// 设置指定连接的输入状态。
    /// 将按钮标志写入对应 playerIndex 的 raw 字段（OR 合并，支持同连接多键同时按下）。
    /// </summary>
    /// <param name="connectionId">SignalR 连接 ID</param>
    /// <param name="playerIndex">玩家索引（0-3）</param>
    /// <param name="buttonFlags"><see cref="EnumButtonType"/> 标志位组合</param>
    public void SetInput(string connectionId, int playerIndex, uint buttonFlags)
    {
        if (playerIndex < 0 || playerIndex > 3)
            return;

        var isNew = !_inputs.ContainsKey(connectionId);
        _inputs.AddOrUpdate(
            connectionId,
            // add: 创建新状态，仅设置对应玩家的 raw 字段
            _ =>
            {
                _logger.LogDebug("新输入连接：{ConnId}，Player#{Player}", connectionId, playerIndex + 1);
                return CreateState(playerIndex, buttonFlags);
            },
            // update: 更新对应玩家的 raw 字段（替换而非 OR，因 Hub 每次发送完整状态）
            (_, existing) => UpdateState(existing, playerIndex, buttonFlags));
    }

    /// <summary>
    /// 获取聚合后的控制器状态。
    /// 遍历所有连接的输入，将各连接的 buttonFlags 按 playerIndex 合并（OR）到 raw0-raw3。
    /// </summary>
    /// <returns>合并所有连接后的 <see cref="ControllerState"/></returns>
    public ControllerState GetAggregatedState()
    {
        var aggregated = new ControllerState();

        foreach (var kvp in _inputs)
        {
            var state = kvp.Value;
            // OR 合并：同一玩家的多个输入源（如键盘+手柄）同时有效
            aggregated.raw0 |= state.raw0;
            aggregated.raw1 |= state.raw1;
            aggregated.raw2 |= state.raw2;
            aggregated.raw3 |= state.raw3;
        }

        // 至少有一个有效输入源
        aggregated.valid = !_inputs.IsEmpty;

        return aggregated;
    }

    /// <summary>
    /// 移除断开连接的输入状态。
    /// </summary>
    /// <param name="connectionId">SignalR 连接 ID</param>
    public void RemoveConnection(string connectionId)
    {
        if (_inputs.TryRemove(connectionId, out _))
            _logger.LogDebug("输入连接已移除：{ConnId}（剩余 {Count} 个连接）", connectionId, _inputs.Count);
    }

    /// <summary>
    /// 获取当前连接的输入快照（用于调试/UI 显示）。
    /// </summary>
    public bool TryGetConnectionInput(string connectionId, out ControllerState state)
    {
        return _inputs.TryGetValue(connectionId, out state);
    }

    /// <summary>
    /// 获取当前活跃连接数。
    /// </summary>
    public int ConnectionCount => _inputs.Count;

    /// <summary>
    /// 创建仅设置指定 playerIndex 的 ControllerState。
    /// </summary>
    private static ControllerState CreateState(int playerIndex, uint buttonFlags)
    {
        var state = new ControllerState();
        SetRawField(ref state, playerIndex, buttonFlags);
        return state;
    }

    /// <summary>
    /// 更新 ControllerState 中指定 playerIndex 的 raw 字段。
    /// 由于 ControllerState 是 struct，需要复制后修改。
    /// </summary>
    private static ControllerState UpdateState(ControllerState existing, int playerIndex, uint buttonFlags)
    {
        SetRawField(ref existing, playerIndex, buttonFlags);
        return existing;
    }

    /// <summary>
    /// 按 playerIndex 设置对应的 raw 字段。
    /// </summary>
    private static void SetRawField(ref ControllerState state, int playerIndex, uint buttonFlags)
    {
        switch (playerIndex)
        {
            case 0: state.raw0 = buttonFlags; break;
            case 1: state.raw1 = buttonFlags; break;
            case 2: state.raw2 = buttonFlags; break;
            case 3: state.raw3 = buttonFlags; break;
        }
    }
}

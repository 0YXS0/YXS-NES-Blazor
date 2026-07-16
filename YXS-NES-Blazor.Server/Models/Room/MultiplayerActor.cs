namespace YXS_NES_Blazor.Server.Models.Room;

/// <summary>由认证处理器生成的可信调用者上下文，不接受客户端自行构造。</summary>
public sealed record MultiplayerActor(string UserId, string UserName, string ConnectionId);

namespace YXS_NES_Blazor.Server.Services.User;

/// <summary>
/// 用户操作结果枚举。
/// </summary>
public enum UserResult
{
    Success,
    InvalidPin,
    PinLocked,
    NameTaken,
    InvalidName,
    NotFound,
    IsDefault,

    /// <summary>不能对自己的角色进行操作（如降级自己）</summary>
    CannotModifySelf,
    /// <summary>不能删除自己</summary>
    CannotDeleteSelf,
    /// <summary>不能删除或降级最后一个管理员</summary>
    LastAdmin,
    /// <summary>非管理员用户尝试执行管理操作</summary>
    NotAdmin,
}

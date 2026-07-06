namespace YXS_NES_Blazor.Server.Services.Profile;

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
    AlreadyExists,
    CookieTampered
}

namespace YXS_NES_Blazor.Web.Models;

/// <summary>
/// 聊天消息
/// </summary>
public class ChatMessage
{
    public string Time { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Text { get; set; } = "";
}

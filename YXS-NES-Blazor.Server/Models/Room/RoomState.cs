using System.Text.Json.Serialization;

namespace YXS_NES_Blazor.Server.Models.Room;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RoomState
{
    Waiting,
    Starting,
    Playing,
    Paused,
    Closing,
    Closed
}

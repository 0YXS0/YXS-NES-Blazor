namespace YXS_NES_Blazor.Server.Models.Game;

public class FrameDataPayload
{
    public long FrameCount { get; set; }
    public byte[]? PixelData { get; set; }
    public int Width { get; set; } = 272;
    public int Height { get; set; } = 240;
    public string Encoding { get; set; } = "jpeg_q80";
    public byte[]? AudioData { get; set; }
    public int AudioSampleRate { get; set; } = 48000;
    public int AudioChannels { get; set; } = 1;
}

namespace YXS_NES_Blazor.Server.Models.Storage;

public class RomHeaderInfo
{
    public bool IsValid { get; set; }
    public string? GameName { get; set; }
    public int MapperNo { get; set; }
    public int PrgRomSize { get; set; }
    public int ChrRomSize { get; set; }
    public bool HasSRAM { get; set; }
    public bool HasTrainer { get; set; }
    public string Mirroring { get; set; } = "Horizontal";
    public uint CRC32 { get; set; }
    public string Region { get; set; } = "NTSC";
    public bool IsVsUnisystem { get; set; }
    public bool IsFDS { get; set; }
    public bool IsNSF { get; set; }
}

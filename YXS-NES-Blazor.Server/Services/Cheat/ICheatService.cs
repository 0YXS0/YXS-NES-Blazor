namespace YXS_NES_Blazor.Server.Services.Cheat;

public class CheatCodeEntry
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public ushort Address { get; set; }
    public byte Value { get; set; }
    public int Length { get; set; }
    public string? Comment { get; set; }
}

public interface ICheatService
{
    void AddCheatCode(CheatCodeEntry entry);
    void RemoveCheatCode(int index);
    void ToggleCheatCode(int index, bool enabled);
    void ClearAll();
    List<CheatCodeEntry> GetAll();
    void AddGenieCode(string code);
    void RemoveGenieCode(int index);
}

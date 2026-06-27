using VirtualNes.Core;
using VirtualNes.Core.Debug;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Server.Services.Cheat;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Web;

/// <summary>
/// Server 层服务的临时 Stub 实现。
/// 当 Server 层服务实现后，删除此文件并取消 ServiceCollectionExtensions 中的 TODO 注释。
/// </summary>
internal static class StubServices
{
    public static IServiceCollection AddStubNesServices(this IServiceCollection services)
    {
        // === 配置服务 ===
        var configService = new StubConfigurationService();
        services.AddSingleton<IConfigurationService>(configService);

        // === ROM 存储服务 ===
        var romStorage = new StubRomStorageService();
        services.AddSingleton<IRomStorageService>(romStorage);

        // === 存档服务 ===
        services.AddSingleton<ISaveStateService, StubSaveStateService>();

        // === 房间服务 ===
        services.AddSingleton<IRoomService, StubRoomService>();

        // === NES 主机服务 ===
        services.AddSingleton<INESHostService, StubNESHostService>();

        // === 音频服务 ===
        services.AddSingleton<IAudioService, StubAudioService>();

        // === 金手指服务 ===
        services.AddSingleton<ICheatService, StubCheatService>();

        return services;
    }
}

// ===== Stub 实现 =====

internal class StubConfigurationService : IConfigurationService
{
    private readonly EmulatorConfig _config = new();
    public EmulatorConfig GetConfig() => _config;
    public void SaveConfig() { }
    public void LoadConfig() { }
    public void ResetToDefaults() { }
    public void UpdateConfig(Action<EmulatorConfig> apply) => apply(_config);
}

internal class StubRomStorageService : IRomStorageService
{
    private readonly List<RomFileInfo> _roms = new();

    public Task<RomUploadResult> UploadRomAsync(string fileName, Stream fileStream)
    {
        // 将 ROM 流读取并存储到内存
        using var ms = new MemoryStream();
        fileStream.CopyTo(ms);
        var romBytes = ms.ToArray();
        var romId = Guid.NewGuid().ToString("N")[..8];

        var headerInfo = ParseHeader(fileName, romBytes);
        var romInfo = new RomFileInfo
        {
            RomId = romId,
            FileName = fileName,
            FileSize = romBytes.Length,
            GameName = headerInfo?.GameName ?? Path.GetFileNameWithoutExtension(fileName),
            UploadedAt = DateTime.Now,
            HeaderInfo = headerInfo
        };
        _roms.Add(romInfo);

        return Task.FromResult(new RomUploadResult
        {
            Success = true,
            RomId = romId,
            HeaderInfo = headerInfo
        });
    }

    public Task<Stream?> OpenRomStreamAsync(string romId)
    {
        return Task.FromResult<Stream?>(null);
    }

    public List<RomFileInfo> GetRomList() => _roms;

    public RomFileInfo? GetRomInfo(string romId) => _roms.FirstOrDefault(r => r.RomId == romId);

    public Task DeleteRomAsync(string romId)
    {
        _roms.RemoveAll(r => r.RomId == romId);
        return Task.CompletedTask;
    }

    public RomHeaderInfo? ParseRomHeader(string romId)
    {
        var rom = _roms.FirstOrDefault(r => r.RomId == romId);
        return rom?.HeaderInfo;
    }

    public byte[]? GetRomBytes(string romId) => null;

    private static RomHeaderInfo? ParseHeader(string fileName, byte[] romBytes)
    {
        if (romBytes.Length < 16 || romBytes[0] != 'N' || romBytes[1] != 'E' || romBytes[2] != 'S' || romBytes[3] != 0x1A)
            return null;

        var prgSize = romBytes[4];
        var chrSize = romBytes[5];
        var ctrl1 = romBytes[6];
        var ctrl2 = romBytes[7];

        return new RomHeaderInfo
        {
            IsValid = true,
            GameName = Path.GetFileNameWithoutExtension(fileName),
            MapperNo = (ctrl1 >> 4) | (ctrl2 & 0xF0),
            PrgRomSize = prgSize * 16,
            ChrRomSize = chrSize * 8,
            HasSRAM = (ctrl1 & 0x02) != 0,
            HasTrainer = (ctrl1 & 0x04) != 0,
            Mirroring = (ctrl1 & 0x01) != 0 ? "Vertical" : "Horizontal",
            IsVsUnisystem = (ctrl2 & 0x01) != 0,
            Region = "NTSC"
        };
    }
}

internal class StubSaveStateService : ISaveStateService
{
    public void SaveToSlot(string romId, int slotIndex, byte[] stateData) { }
    public byte[]? LoadFromSlot(string romId, int slotIndex) => null;
    public void DeleteSlot(string romId, int slotIndex) { }
    public List<SaveSlotInfo> GetSlotsForRom(string romId) => new();
    public byte[]? ExportSlot(string romId, int slotIndex) => null;
    public void ImportSlot(string romId, int slotIndex, byte[] data) { }
    public void SaveSRAM(string romName, byte[] sramData) { }
    public byte[]? LoadSRAM(string romName) => null;
}

internal class StubRoomService : IRoomService
{
    public Task<RoomInfo> CreateRoomAsync(string connectionId, CreateRoomRequest request) =>
        Task.FromResult(new RoomInfo());

    public Task<RoomInfo> JoinRoomAsync(string connectionId, JoinRoomRequest request) =>
        Task.FromResult(new RoomInfo());

    public Task LeaveRoomAsync(string connectionId) => Task.CompletedTask;

    public List<RoomListItem> GetRoomList() => new();

    public RoomInfo? GetRoomInfo(string roomId) => null;

    public Task ProcessPlayerInput(string roomId, string connectionId, GameInputPayload input) =>
        Task.CompletedTask;

    public Task KickPlayerAsync(string roomId, string targetConnectionId, string requestorConnectionId) =>
        Task.CompletedTask;

    public Task StartGameAsync(string roomId, string connectionId) => Task.CompletedTask;
}

internal class StubNESHostService : INESHostService
{
    public bool IsRunning => false;
    public bool IsRomLoaded => false;
    public bool IsPaused => false;
    public uint FrameCount => 0;
    public RomHeaderInfo? CurrentRomInfo => null;
    public double SpeedMultiplier => 1.0;

    public event Action<byte[]>? OnFrameReady;

    public Task<bool> LoadRomAsync(string romId) => Task.FromResult(false);
    public void UnloadRom() { }
    public void Pause() { }
    public void Resume() { }
    public void Reset() { }
    public void SoftReset() { }
    public byte[]? GetCurrentFramePixels() => null;
    public void SetControllerState(ControllerState state) { }
    public void SetSpeedMultiplier(double multiplier) { }
    public void SetRenderMethod(EnumRenderMethod method) { }
    public void SetVideoMode(bool pal) { }
    public byte[]? GetSaveState() => null;
    public void LoadSaveState(byte[] stateData) { }
}

internal class StubAudioService : IAudioService
{
    public void SetMute(int channel, bool muted) { }
    public void SetVolume(int channel, int volume) { }
    public byte[]? CollectSamples(int count) => null;
    public void ResetBuffer() { }
}

internal class StubCheatService : ICheatService
{
    public void AddCheatCode(CheatCodeEntry entry) { }
    public void RemoveCheatCode(int index) { }
    public void ToggleCheatCode(int index, bool enabled) { }
    public void ClearAll() { }
    public List<CheatCodeEntry> GetAll() => new();
    public void AddGenieCode(string code) { }
    public void RemoveGenieCode(int index) { }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.JSInterop;
using YXS_NES_Blazor.Web.Components.Controls;
using YXS_NES_Blazor.Web.Models;
using YXS_NES_Blazor.Server.Services;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Server.Models.User;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Web.Services.Multiplayer;
using VirtualNes.Core;

namespace YXS_NES_Blazor.Web.Components.Pages;

/// <summary>
/// 模拟器页面共享基类——包含所有服务注入、状态字段、生命周期和业务逻辑。
/// 桌面端和移动端页面组件继承此类，各自实现不同的布局模板。
/// </summary>
public abstract class EmulatorPageBase : ComponentBase, IAsyncDisposable
{
    // ============================================================
    //  服务注入
    // ============================================================

    [Inject] internal INESHostService NesHost { get; set; } = default!;
    [Inject] internal IConfigurationService ConfigService { get; set; } = default!;
    [Inject] internal ISaveStateService SaveStateService { get; set; } = default!;
    [Inject] internal IRomStorageService RomStorage { get; set; } = default!;
    [Inject] internal AudioLoopService AudioLoop { get; set; } = default!;
    [Inject] internal FrameTimerService FrameTimer { get; set; } = default!;
    [Inject] internal AutoSaveService AutoSave { get; set; } = default!;
    [Inject] internal UserService UserService { get; set; } = default!;
    [Inject] internal IJSRuntime JS { get; set; } = default!;
    [Inject] internal IMultiplayerClientService Multiplayer { get; set; } = default!;
    [Inject] internal NavigationManager NavigationManager { get; set; } = default!;
    [Inject] internal IHttpContextAccessor HttpContextAccessor { get; set; } = default!;

    // ============================================================
    //  查询参数（由路由页面 Emulator.razor 通过 [SupplyParameterFromQuery] 传递）
    // ============================================================

    [SupplyParameterFromQuery] protected string? rom { get; set; }
    [SupplyParameterFromQuery] protected string? room { get; set; }

    // ============================================================
    //  模式与通用状态
    // ============================================================

    internal EmulatorMode _mode = EmulatorMode.None;

    // ============================================================
    //  单机状态
    // ============================================================

    internal bool _isRomLoaded;
    internal bool _isPaused;
    internal bool _showFps = true;
    internal bool _isMobile;
    internal bool _showLeftPanel;
    internal bool _showRightPanel;
    internal string _romId = "";
    internal int _canvasScale;
    internal string _aspectRatio = "8:7";
    internal string _speedMultiplier = "1";
    internal int _currentSlot;
    internal int _currentFps;
    internal byte[]? _currentFrame;
    internal RomHeaderInfo? _romInfo;
    internal List<SaveSlotInfo> _saveSlots = new();
    internal Dictionary<string, List<SaveSlotInfo>> _allSaveRomSlots = new();

    // ============================================================
    //  联机状态
    // ============================================================

    internal string _myParticipantId = "";
    internal RoomInfo? _roomInfo;
    internal bool _isHost;
    internal List<PlayerSlot> _players = new();
    internal bool _multiplayerInitLoading;
    internal string _roomId = "";

    // ============================================================
    //  内部状态
    // ============================================================

    internal DotNetObjectReference<Emulator>? _dotNetRef;
    internal ErrorToast _errorToast = default!;

    // FPS 计数器
    internal int _frameCount;
    internal long _lastFpsTimestamp = Stopwatch.GetTimestamp();
    internal long _lastRemoteFrameNumber;

    // Canvas / 音频 / 事件标志
    internal bool _canvasReady;
    internal bool _eventsSubscribed;
    internal bool _multiplayerEventsSubscribed;
    internal bool _audioResumed;
    internal int _framePending;
    internal readonly ConcurrentQueue<byte[]> _pendingAudioChunks = new();

    // ROM 跟踪
    internal string? _lastLoadedRom;
    internal string? _pendingRom;
    internal bool _userChangedSubscribed;

    // 按键方案弹窗状态（桌面端 ControlBar 触发，移动端不加 C4）
    internal bool _showKeyProfileModal;

    // ============================================================
    //  面板控制（虚方法，移动端子类覆写）
    // ============================================================

    internal virtual void TogglePanel(bool left)
    {
        if (left)
        {
            _showLeftPanel = !_showLeftPanel;
            _showRightPanel = false;
        }
        else
        {
            _showRightPanel = !_showRightPanel;
            _showLeftPanel = false;
        }
    }

    internal virtual void CloseAllPanels()
    {
        _showLeftPanel = false;
        _showRightPanel = false;
    }

    /// <summary>供布局组件调用的 UI 刷新包装（ComponentBase.StateHasChanged 为 protected）</summary>
    internal void RefreshUI() => StateHasChanged();

    protected virtual string GetPageTitle()
    {
        if (_mode == EmulatorMode.Multiplayer)
            return _roomInfo?.RoomName ?? "联机房间";
        return _romInfo?.GameName ?? "模拟器";
    }

    // ============================================================
    //  生命周期 — OnInitialized
    // ============================================================

    protected override void OnInitialized()
    {
        // _currentInstance 由子类（Emulator.razor）管理

        // ★ SSR 预渲染时通过 User-Agent 预判移动端，避免桌面布局闪现
        DetectMobileFromServer();

        if (!_userChangedSubscribed)
        {
            UserService.OnUserChanged += OnUserChanged;
            _userChangedSubscribed = true;
        }

        // 联机模式只由 URL 或当前 Hub 会话决定，不再使用 Blazor Circuit ID。
        if (!string.IsNullOrEmpty(room))
        {
            _mode = EmulatorMode.Multiplayer;
        }
        else if (Multiplayer.CurrentRoom is not null)
        {
            _mode = EmulatorMode.Multiplayer;
            _roomId = Multiplayer.CurrentRoom.RoomId;
            room = _roomId;
        }

        // SSR 预渲染已加载 ROM → 同步状态
        if (NesHost.IsRomLoaded)
        {
            _isRomLoaded = true;
            _lastLoadedRom = NesHost.CurrentRomId;
            _romId = NesHost.CurrentRomId ?? ""; // ★ 恢复 ROM ID
            _romInfo = NesHost.CurrentRomInfo;
            _isPaused = NesHost.IsPaused;        // ★ 同步暂停状态
            if (_mode == EmulatorMode.None)
                _mode = EmulatorMode.Single;
        }
    }

    // ============================================================
    //  生命周期 — OnInitializedAsync（交互式渲染时 JS 精确检测，覆盖服务端预估）
    // ============================================================

    protected override async Task OnInitializedAsync()
    {
        // OnInitialized 已通过 User-Agent 预估 → UA 检测为移动端则跳过 JS 检测
        // （避免真实手机横屏时被 isMobileDevice 错误判定为非移动端）
        // JS 检测作为补充：UA 未命中时，通过触屏+UA 客户端双重验证
        try
        {
            if (!_isMobile)
            {
                _isMobile = await JS.InvokeAsync<bool>("isMobileDevice");
            }
        }
        catch
        {
            // SSR 阶段 JS 不可用 → 保持 OnInitialized 中 User-Agent 的检测结果
        }
    }

    /// <summary>SSR 预渲染时通过 User-Agent 预估设备类型（首次渲染前执行，无 JS 依赖）</summary>
    private void DetectMobileFromServer()
    {
        var ua = HttpContextAccessor.HttpContext?.Request.Headers.UserAgent.ToString();
        if (string.IsNullOrEmpty(ua)) return;

        // 常见移动端 User-Agent 关键词
        _isMobile = ua.Contains("Mobi", StringComparison.OrdinalIgnoreCase)
                 || ua.Contains("Android", StringComparison.OrdinalIgnoreCase)
                 || ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
                 || ua.Contains("iPad", StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================
    //  生命周期 — OnParametersSet
    // ============================================================

    protected override void OnParametersSet()
    {
        if (!string.IsNullOrEmpty(rom) && rom != _lastLoadedRom && _lastLoadedRom != null)
            _pendingRom = rom;

        // URL 参数 room 变化时切换模式
        if (!string.IsNullOrEmpty(room) && _mode != EmulatorMode.Multiplayer)
        {
            _mode = EmulatorMode.Multiplayer;
        }
    }

    // ============================================================
    //  用户变更回调
    // ============================================================

    internal void OnUserChanged(string userName)
    {
        ConfigService.LoadUserConfig(userName);
        if (_isRomLoaded)
            NesHost.UpdateUserContext();
        if (_isRomLoaded && !string.IsNullOrEmpty(_lastLoadedRom))
            LoadAllSaveSlots();
    }

    // ============================================================
    //  生命周期 — OnAfterRenderAsync（子类可覆写扩展）
    // ============================================================

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _dotNetRef = DotNetObjectReference.Create((Emulator)this);

            if (_mode == EmulatorMode.Multiplayer)
            {
                // 联机模式：订阅独立 MultiplayerHub 客户端事件并加入房间
                _multiplayerInitLoading = true;
                try { await InitMultiplayer(); }
                finally { _multiplayerInitLoading = false; }
            }
            else
            {
                // 单机模式：初始化帧/音频/存档循环
                if (!_eventsSubscribed)
                {
                    NesHost.OnFrameReady += OnFrameFromService;
                    AudioLoop.OnAudioData += OnAudioFromService;
                    _eventsSubscribed = true;
                }
                FrameTimer.Start();
                AudioLoop.Start();
                AutoSave.Start();
            }

            LoadAllSaveSlots();

            // 重新加载当前 ROM 的存档槽位（跨页面导航恢复）
            if (_isRomLoaded && !string.IsNullOrEmpty(_lastLoadedRom))
            {
                _saveSlots = SaveStateService.GetSlotsForRom(UserService.CurrentUserName, _lastLoadedRom);
            }

            // URL ROM 参数加载
            if (!string.IsNullOrEmpty(rom))
            {
                try
                {
                    if (_mode == EmulatorMode.Multiplayer)
                        await Multiplayer.ChangeGameAsync(rom);
                    else
                        await LoadRom(rom);
                }
                catch (Exception ex)
                {
                    _errorToast.Show("ROM 加载失败", ex.Message);
                }
            }

            try
            {
                await JS.InvokeVoidAsync("initNesInput", _dotNetRef);
                await PushKeyProfilesToJs();
                await JS.InvokeVoidAsync("startInputPush");
                await JS.InvokeVoidAsync("startGamepadPolling");
                // ★ 虚拟手柄先于音频初始化——即使音频加载失败也不影响按键
                await JS.InvokeVoidAsync("initVirtualGamepad");
            }
            catch (JSException ex)
            {
                System.Diagnostics.Debug.WriteLine($"JS init failed: {ex.Message}");
            }

            // 音频初始化独立 try-catch，失败不影响输入和渲染
            try
            {
                await JS.InvokeVoidAsync("initAudio", 48000);
            }
            catch (JSException ex)
            {
                System.Diagnostics.Debug.WriteLine($"Audio init failed: {ex.Message}");
            }
        }

        if (_isRomLoaded && !_canvasReady)
        {
            _canvasReady = true;

            // ★ 联机模式：Canvas 就绪后渲染缓存的帧（避免 Canvas 创建前的帧被丢弃）
            if (_isPaused && _mode != EmulatorMode.Multiplayer)
            {
                var lastFrame = NesHost.GetCurrentFramePixels();
                if (lastFrame != null)
                {
                    _ = JS.InvokeVoidAsync("renderNesFrame", "nes-canvas", lastFrame, 256, 224);
                }
            }
            else if (_mode == EmulatorMode.Multiplayer)
            {
                _ = JS.InvokeVoidAsync("multiplayerClient.renderPendingFrame");
            }
        }

        if (!string.IsNullOrEmpty(_pendingRom))
        {
            var r = _pendingRom;
            _pendingRom = null;
            await LoadRom(r);
        }
    }

    // ============================================================
    //  联机初始化与清理
    // ============================================================

    internal async Task InitMultiplayer()
    {
        if (_multiplayerEventsSubscribed) return;
        _multiplayerEventsSubscribed = true;

        // ★ 进入联机模式前，销毁暂停中的单机 NES 实例释放资源
        if (NesHost.IsRomLoaded)
        {
            NesHost.UnloadRom();
            _isRomLoaded = false;
            _romId = "";
            _currentFrame = null;
        }

        Multiplayer.FrameStatsUpdated += OnMultiplayerFrameStats;
        Multiplayer.PlayerJoined += OnMultiplayerPlayerJoined;
        Multiplayer.PlayerLeft += OnMultiplayerPlayerLeft;
        Multiplayer.RoomUpdated += OnMultiplayerRoomUpdated;
        Multiplayer.HostChanged += OnMultiplayerHostChanged;
        Multiplayer.RoomClosed += OnMultiplayerRoomClosed;
        Multiplayer.Kicked += OnMultiplayerKicked;
        Multiplayer.GameStarted += OnMultiplayerGameStarted;
        Multiplayer.GamePaused += OnMultiplayerGamePaused;
        Multiplayer.GameResumed += OnMultiplayerGameResumed;
        Multiplayer.GameReset += OnMultiplayerGameReset;
        Multiplayer.Error += OnMultiplayerError;

        try
        {
            JoinRoomResult result;
            if (Multiplayer.CurrentRoom?.RoomId == room && !string.IsNullOrWhiteSpace(Multiplayer.ParticipantId))
            {
                result = new JoinRoomResult
                {
                    Room = Multiplayer.CurrentRoom!,
                    ParticipantId = Multiplayer.ParticipantId!
                };
            }
            else
            {
                result = await Multiplayer.JoinRoomAsync(room!);
            }

            if (result?.Room is null)
                throw new InvalidOperationException("Hub 未返回有效的房间快照");
            _roomInfo = result.Room;
            _roomId = result.Room.RoomId;
            _myParticipantId = result.ParticipantId;
            _players = result.Room.Slots.ToList();
            _isHost = result.Room.HostParticipantId == _myParticipantId;
            _romId = result.Room.RomId ?? "";
            if (!string.IsNullOrEmpty(result.Room.RomId))
                _romInfo = RomStorage.ParseRomHeader(result.Room.RomId);
            _isRomLoaded = result.Room.State is RoomState.Starting or RoomState.Playing or RoomState.Paused;
            _isPaused = result.Room.State == RoomState.Paused;
            StateHasChanged();
        }
        catch (Exception ex)
        {
            _errorToast.Show("加入房间失败", ex.Message);
            _mode = EmulatorMode.Single;
        }
    }

    internal async Task CleanupMultiplayer()
    {
        _multiplayerEventsSubscribed = false;
        UnsubscribeMultiplayerEvents();
        await Multiplayer.LeaveRoomAsync();
    }

    /// <summary>取消 Hub 客户端事件订阅（不主动离开房间）。</summary>
    private void UnsubscribeMultiplayerEvents()
    {
        Multiplayer.FrameStatsUpdated -= OnMultiplayerFrameStats;
        Multiplayer.PlayerJoined -= OnMultiplayerPlayerJoined;
        Multiplayer.PlayerLeft -= OnMultiplayerPlayerLeft;
        Multiplayer.RoomUpdated -= OnMultiplayerRoomUpdated;
        Multiplayer.HostChanged -= OnMultiplayerHostChanged;
        Multiplayer.RoomClosed -= OnMultiplayerRoomClosed;
        Multiplayer.Kicked -= OnMultiplayerKicked;
        Multiplayer.GameStarted -= OnMultiplayerGameStarted;
        Multiplayer.GamePaused -= OnMultiplayerGamePaused;
        Multiplayer.GameResumed -= OnMultiplayerGameResumed;
        Multiplayer.GameReset -= OnMultiplayerGameReset;
        Multiplayer.Error -= OnMultiplayerError;
    }

    internal async Task LeaveRoom()
    {
        await CleanupMultiplayer();
        _players.Clear();
        _roomInfo = null;
        _roomId = "";
        _isHost = false;
        _isRomLoaded = false;
        _canvasReady = false;
        _pendingAudioChunks.Clear(); // ★ 清空联机会话残留的音频数据
        _mode = EmulatorMode.Single;
        EnsureSinglePlayerPipeline();
        await InvokeAsync(StateHasChanged);
    }

    /// <summary>
    /// 确保单机帧/音频/存档后台服务已启动且事件已订阅（幂等，可安全重复调用）。
    /// 场景：联机离开房间后切换到 <see cref="EmulatorMode.Single"/> 时，
    /// 若页面以联机模式初始化则这些服务从未启动，需在此补齐。
    /// </summary>
    private void EnsureSinglePlayerPipeline()
    {
        if (!_eventsSubscribed)
        {
            NesHost.OnFrameReady += OnFrameFromService;
            AudioLoop.OnAudioData += OnAudioFromService;
            _eventsSubscribed = true;
        }
        FrameTimer.Start();
        AudioLoop.Start();
        AutoSave.Start();
    }

    // ============================================================
    //  联机事件回调
    // ============================================================

    internal Task OnMultiplayerFrameStats(long frameNumber)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = (now - _lastFpsTimestamp) / (double)Stopwatch.Frequency;
        if (_lastRemoteFrameNumber > 0 && elapsed > 0)
            _currentFps = (int)Math.Round((frameNumber - _lastRemoteFrameNumber) / elapsed);
        _lastRemoteFrameNumber = frameNumber;
        _lastFpsTimestamp = now;
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerPlayerJoined(PlayerSlot player)
    {
        if (_mode != EmulatorMode.Multiplayer) return Task.CompletedTask;
        _players = _roomInfo?.Slots.ToList() ?? _players;
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerPlayerLeft(string participantId, int slotIndex)
    {
        _players.RemoveAll(p => p.ParticipantId == participantId);
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerRoomUpdated(RoomInfo info)
    {
        if (info.RoomId != _roomId) return Task.CompletedTask;
        var romIdChanged = info.RomId != null && info.RomId != _romId;
        _roomInfo = info;
        _players = info.Slots.ToList();
        _isHost = info.HostParticipantId == _myParticipantId;
        _romId = info.RomId ?? _romId;
        // RomId 变化时同步解析 ROM 信息，确保游戏名称在标题栏/ControlBar 中正确显示
        if (romIdChanged)
            _romInfo = RomStorage.ParseRomHeader(info.RomId!);
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerHostChanged(string newHostParticipantId)
    {
        _isHost = newHostParticipantId == _myParticipantId;
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerRoomClosed(string reason)
    {
        return LeaveRoom();
    }

    internal Task OnMultiplayerKicked(string reason)
    {
        _errorToast.Show("已离开房间", reason);
        return LeaveRoom();
    }

    internal Task OnMultiplayerGameStarted()
    {
        _isRomLoaded = true;
        _isPaused = false;
        // _romInfo 由紧随其后的 RoomUpdated 处理；仅在 _roomInfo 已是最新时提前设置
        if (_roomInfo?.RomId != null && _romId != _roomInfo.RomId)
            _romInfo = RomStorage.ParseRomHeader(_roomInfo.RomId);
        else if (_romInfo == null && !string.IsNullOrEmpty(_romId))
            _romInfo = RomStorage.ParseRomHeader(_romId);
        _canvasReady = false;
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerGamePaused()
    {
        _isPaused = true;
        Interlocked.Exchange(ref _framePending, 0);
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerGameResumed()
    {
        _isPaused = false;
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerGameReset()
    {
        _isPaused = false;
        _frameCount = 0;
        return InvokeAsync(StateHasChanged);
    }

    internal Task OnMultiplayerChatMessage(ChatMessagePayload message)
    {
        return Task.CompletedTask;
    }

    internal Task OnMultiplayerError(string message)
    {
        _errorToast.Show("联机错误", message);
        return InvokeAsync(StateHasChanged);
    }

    // ============================================================
    //  ROM 列表点击（统一切换入口）
    // ============================================================

    internal async Task HandleRomSelected(string romId)
    {
        if (_mode == EmulatorMode.Multiplayer)
        {
            // 联机模式：只有房主可切换 ROM，初始化完成前阻止点击
            if (_multiplayerInitLoading) return;
            if (!_isHost)
            {
                _errorToast.Show("非房主", "只有房主才能切换游戏");
                return;
            }
            try
            {
                await Multiplayer.ChangeGameAsync(romId);
            }
            catch (Exception ex)
            {
                _errorToast.Show("切换游戏失败", ex.Message);
            }
        }
        else
        {
            await LoadRom(romId);
        }
    }

    // ============================================================
    //  联机管理（踢人 / 提升观战者）
    // ============================================================

    internal async Task HandleKickPlayer(string targetParticipantId)
    {
        if (!_isHost) return;
        try
        {
            await Multiplayer.KickPlayerAsync(targetParticipantId);
        }
        catch (Exception ex)
        {
            _errorToast.Show("踢出玩家失败", ex.Message);
        }
    }

    internal async Task HandlePromoteSpectator(string targetParticipantId)
    {
        if (!_isHost) return;
        try
        {
            await Multiplayer.PromoteSpectatorAsync(targetParticipantId);
        }
        catch (Exception ex)
        {
            _errorToast.Show("提升玩家失败", ex.Message);
        }
    }

    internal async Task HandleDemotePlayer(string targetParticipantId)
    {
        if (!_isHost) return;
        try
        {
            await Multiplayer.DemotePlayerAsync(targetParticipantId);
        }
        catch (Exception ex)
        {
            _errorToast.Show("降级玩家失败", ex.Message);
        }
    }

    // ============================================================
    //  聊天
    // ============================================================

    internal async Task SendChat(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        await Multiplayer.SendChatAsync(message);
    }

    // ============================================================
    //  ROM 加载（单机）
    // ============================================================

    internal async Task<bool> LoadRom(string romId)
    {
        try
        {
            _romId = romId;

            var success = await NesHost.LoadRomAsync(romId);
            if (!success)
            {
                _errorToast.Show("ROM 加载失败", "NES 实例创建失败，请检查 ROM 文件是否完整。");
                return false;
            }

            _romInfo = NesHost.CurrentRomInfo;
            _saveSlots = SaveStateService.GetSlotsForRom(UserService.CurrentUserName, romId);
            _isRomLoaded = true;
            _lastLoadedRom = romId;
            _isPaused = false;
            _frameCount = 0;
            _lastFpsTimestamp = Stopwatch.GetTimestamp();
            _canvasReady = false;

            if (_mode == EmulatorMode.None)
                _mode = EmulatorMode.Single;

            // ★ 防御：确保单机管线已启动（覆盖联机切回等非 firstRender 路径）
            EnsureSinglePlayerPipeline();

            await InvokeAsync(StateHasChanged);
            return true;
        }
        catch (Exception ex)
        {
            _errorToast.Show("ROM 加载失败", ex.Message);
            return false;
        }
    }

    internal async Task OnRomUploaded(RomUploadResult result)
    {
        if (result.Success && result.RomId is not null)
        {
            var loaded = await LoadRom(result.RomId);
            if (!loaded)
            {
                RomStorage.MarkAsFailed(result.RomId);
            }
        }
        else
        {
            _errorToast.Show("上传失败", result.ErrorMessage ?? "未知错误");
        }
    }

    // ============================================================
    //  播放控制
    // ============================================================

    internal async void TogglePause()
    {
        if (_mode == EmulatorMode.Multiplayer)
        {
            if (!_isHost) return;
            if (_roomInfo?.State == RoomState.Waiting)
            {
                try { await Multiplayer.StartGameAsync(); }
                catch (Exception ex) { _errorToast.Show("启动游戏失败", ex.Message); return; }
            }
            else if (_isPaused)
            {
                try { await Multiplayer.ResumeGameAsync(); }
                catch (Exception ex) { _errorToast.Show("恢复游戏失败", ex.Message); return; }
            }
            else
            {
                try { await Multiplayer.PauseGameAsync(); }
                catch (Exception ex) { _errorToast.Show("暂停游戏失败", ex.Message); return; }
            }
            return;
        }

        EnsureAudioResumed();
        _isPaused = !_isPaused;
        if (_isPaused)
        {
            Interlocked.Exchange(ref _framePending, 0);
            NesHost.Pause();
        }
        else
        {
            NesHost.Resume();
        }
    }

    internal void HandleSoftReset()
    {
        if (_mode == EmulatorMode.Multiplayer)
        {
            if (!_isHost) return;
            _ = Multiplayer.ResetGameAsync();
            return;
        }
        EnsureAudioResumed();
        NesHost.SoftReset();
        _isPaused = false;
    }

    internal void HandleHardReset()
    {
        if (_mode == EmulatorMode.Multiplayer)
        {
            if (!_isHost) return;
            _ = Multiplayer.ResetGameAsync();
            return;
        }
        EnsureAudioResumed();
        NesHost.Reset();
        _isPaused = false;
    }

    internal void OnSpeedMultiplierChanged(double speed)
    {
        if (_mode == EmulatorMode.Multiplayer && !_isHost) return;
        EnsureAudioResumed();
        _speedMultiplier = speed.ToString("G");
        if (_mode != EmulatorMode.Multiplayer)
            NesHost.SetSpeedMultiplier(speed);
    }

    internal void OnScaleChanged(int scale) => _canvasScale = scale;
    internal void OnAspectRatioChanged(string ratio) => _aspectRatio = ratio;

    // ============================================================
    //  单机帧回调
    // ============================================================

    internal void OnFrameFromService(byte[] pixelData)
    {
        if (!_canvasReady || _isPaused || _framePending > 2) return;

        _currentFrame = pixelData;
        _frameCount++;

        var now = Stopwatch.GetTimestamp();
        var elapsed = (now - _lastFpsTimestamp) / (double)Stopwatch.Frequency;
        if (elapsed >= 1.0)
        {
            _currentFps = (int)(_frameCount / elapsed);
            _frameCount = 0;
            _lastFpsTimestamp = now;
        }

        var audioChunks = new List<byte[]>();
        while (_pendingAudioChunks.TryDequeue(out var chunk))
            audioChunks.Add(chunk);

        Interlocked.Increment(ref _framePending);
        _ = InvokeAsync(async () =>
        {
            try
            {
                if (_isPaused) return;
                await JS.InvokeVoidAsync("renderNesRle", "nes-canvas", pixelData);
                int totalAudio = audioChunks.Sum(c => c.Length);
                if (totalAudio > 0)
                {
                    var merged = new byte[totalAudio];
                    int offset = 0;
                    foreach (var chunk in audioChunks)
                    {
                        Array.Copy(chunk, 0, merged, offset, chunk.Length);
                        offset += chunk.Length;
                    }
                    try { await JS.InvokeVoidAsync("pushAudioData", merged); }
                    catch (JSDisconnectedException) { }
                }
            }
            catch (JSDisconnectedException) { _canvasReady = false; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"renderNesRle failed: {ex.Message}"); }
            finally { Interlocked.Decrement(ref _framePending); }
        });
    }

    internal void OnAudioFromService(byte[] pcmData)
    {
        _pendingAudioChunks.Enqueue(pcmData);
        while (_pendingAudioChunks.Count > 8)
            _pendingAudioChunks.TryDequeue(out _);
    }

    // ============================================================
    //  全屏 / 截图
    // ============================================================

    internal async void ToggleFullscreen()
    {
        EnsureAudioResumed();
        await JS.InvokeVoidAsync("toggleFullscreen", "emulator-canvas-area");
    }

    internal async void TakeScreenshot()
    {
        await JS.InvokeVoidAsync("downloadCanvasScreenshot", "nes-canvas");
    }

    // ============================================================
    //  存档
    // ============================================================

    internal void LoadAllSaveSlots()
    {
        _allSaveRomSlots.Clear();
        foreach (var r in RomStorage.GetRomList().Where(r => r.IsLoadable))
        {
            var slots = SaveStateService.GetSlotsForRom(UserService.CurrentUserName, r.RomId);
            if (slots.Count > 0)
                _allSaveRomSlots[r.RomId] = slots;
        }
    }

    internal async Task HandleSaveState()
    {
        if (!_isRomLoaded || string.IsNullOrEmpty(_romId)) return;
        try
        {
            byte[]? data;
            if (_mode == EmulatorMode.Multiplayer)
            {
                data = await Multiplayer.RequestSaveStateAsync();
            }
            else
            {
                data = NesHost.GetSaveState();
            }
            if (data != null)
            {
                // 联机时 NES 在服务端运行，需从浏览器 Canvas 捕获像素生成缩略图
                byte[]? frameForThumb = _mode == EmulatorMode.Multiplayer
                    ? await JS.InvokeAsync<byte[]?>("getCanvasRgba", "nes-canvas")
                    : NesHost.GetCurrentFramePixels();
                string? thumb = GenerateThumbnail(frameForThumb);
                var userName = UserService.CurrentUserName;
                SaveStateService.SaveToSlot(userName, _romId, _currentSlot, data,
                    gameName: _romInfo?.GameName ?? _romId,
                    thumbnailBase64: thumb,
                    frameCount: _mode == EmulatorMode.Multiplayer ? 0 : NesHost.FrameCount);
                _saveSlots = SaveStateService.GetSlotsForRom(userName, _romId);
                LoadAllSaveSlots();
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception ex)
        {
            _errorToast.Show("存档失败", ex.Message);
        }
    }

    internal static string? GenerateThumbnail(byte[]? rgba)
    {
        if (rgba == null || rgba.Length < 256 * 224 * 4) return null;
        const int tw = 128, th = 112;
        var thumb = new byte[tw * th * 4];
        for (int y = 0; y < th; y++)
        {
            int sy = y * 224 / th;
            for (int x = 0; x < tw; x++)
            {
                int sx = x * 256 / tw;
                int src = (sy * 256 + sx) * 4;
                int dst = (y * tw + x) * 4;
                thumb[dst] = rgba[src];
                thumb[dst + 1] = rgba[src + 1];
                thumb[dst + 2] = rgba[src + 2];
                thumb[dst + 3] = 255;
            }
        }
        return Convert.ToBase64String(thumb);
    }

    internal async Task HandleLoadState()
    {
        if (!_isRomLoaded || string.IsNullOrEmpty(_romId)) return;
        try
        {
            var data = SaveStateService.LoadFromSlot(UserService.CurrentUserName, _romId, _currentSlot);
            if (data != null)
            {
                if (_mode == EmulatorMode.Multiplayer)
                {
                    await Multiplayer.ApplySaveStateAsync(data);
                }
                else
                {
                    NesHost.LoadSaveState(data);
                }
            }
        }
        catch (Exception ex)
        {
            _errorToast.Show("读档失败", ex.Message);
        }
    }

    internal async Task HandleDeleteSlot(int slotIndex)
    {
        if (!_isRomLoaded || string.IsNullOrEmpty(_romId)) return;
        try
        {
            var userName = UserService.CurrentUserName;
            SaveStateService.DeleteSlot(userName, _romId, slotIndex);
            _saveSlots = SaveStateService.GetSlotsForRom(userName, _romId);
            LoadAllSaveSlots();
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception ex)
        {
            _errorToast.Show("删除存档失败", ex.Message);
        }
    }

    // ============================================================
    //  输入
    // ============================================================

    /// <summary>将命名按键方案列表和端口分配序列化为 JSON 并推送到 JS 端。</summary>
    internal async Task PushKeyProfilesToJs()
    {
        try
        {
            var config = ConfigService.GetConfig().webKeyMap;
            var payload = new
            {
                profiles = config.Profiles,
                portAssignment = config.PortProfileAssignment
            };
            var json = System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
            });
            await JS.InvokeVoidAsync("setKeyProfiles", json);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"PushKeyProfilesToJs failed: {ex.Message}");
        }
    }

    /// <summary>
    /// JS 键盘/手柄输入回调（四端口版本）。由 JS 端 requestAnimationFrame 循环以 ~60fps 调用。
    /// 联机分支：仅提取 mySlot 对应端口的 flags 发送，防止篡改（NF5）。
    /// 单机分支：传递全部 4 端口状态到 SetControllerState。
    /// </summary>
    [JSInvokable]
    public void OnInputChangeCombined(uint raw0, uint raw1, uint raw2, uint raw3)
    {
        uint anyFlags = raw0 | raw1 | raw2 | raw3;
        if (!_audioResumed && anyFlags != 0)
        {
            _audioResumed = true;
            _ = JS.InvokeVoidAsync("resumeAudio");
        }

        if (_mode == EmulatorMode.Multiplayer)
        {
            // 联机：仅取 mySlot 对应端口 flags 发送，其余丢弃（NF5 防篡改）
            int mySlot = _players.FirstOrDefault(p => p.ParticipantId == _myParticipantId)?.SlotIndex ?? 0;
            uint myFlags = mySlot switch
            {
                0 => raw0,
                1 => raw1,
                2 => raw2,
                3 => raw3,
                _ => raw0
            };
            _ = Multiplayer.SendInputAsync(new GameInputPayload
            {
                PlayerIndex = 0,
                ButtonFlags = myFlags
            });
        }
        else
        {
            // 单机：传递全部 4 端口
            NesHost.SetControllerState(new ControllerState
            {
                raw0 = raw0,
                raw1 = raw1,
                raw2 = raw2,
                raw3 = raw3,
                valid = anyFlags != 0
            });
        }
    }

    /// <summary>
    /// JS 键盘/手柄输入回调（单端口回退）。由 JS 端 requestAnimationFrame 循环以 ~60fps 调用。
    /// 虚拟手柄仍使用此入口。
    /// </summary>
    [JSInvokable]
    public void OnInputChange(uint buttonFlags)
    {
        OnInputChangeCombined(buttonFlags, 0, 0, 0);
    }

    /// <summary>
    /// 触屏虚拟手柄按钮回调。
    /// </summary>
    internal void HandleVirtualButton(uint flags)
    {
        OnInputChangeCombined(flags, 0, 0, 0);
    }

    internal void EnsureAudioResumed()
    {
        if (!_audioResumed)
        {
            _audioResumed = true;
            _ = JS.InvokeVoidAsync("resumeAudio");
        }
    }

    // ============================================================
    //  槽位重分配与按键方案（联机 UI 支持）
    // ============================================================

    /// <summary>本地玩家是否为观战者</summary>
    internal bool IsLocalSpectator =>
        _players.FirstOrDefault(p => p.ParticipantId == _myParticipantId)?.Role == PlayerRole.Spectator;

    /// <summary>所有按键方案名称列表</summary>
    internal List<string> ProfileNames =>
        ConfigService.GetConfig().webKeyMap.Profiles.Select(p => p.Name).ToList();

    /// <summary>本地玩家当前端口分配的方案索引</summary>
    internal int CurrentProfileIndex
    {
        get
        {
            int mySlot = _players.FirstOrDefault(p => p.ParticipantId == _myParticipantId)?.SlotIndex ?? 0;
            if (mySlot < 0 || mySlot >= 4) return 0;
            var assign = ConfigService.GetConfig().webKeyMap.PortProfileAssignment;
            return mySlot < assign.Length ? assign[mySlot] : 0;
        }
    }

    /// <summary>房主重分配玩家槽位（仅房主生效）</summary>
    internal async Task ReassignSlot((string ParticipantId, int NewSlotIndex) args)
    {
        if (!_isHost) return;
        try
        {
            await Multiplayer.ReassignSlotAsync(args.ParticipantId, args.NewSlotIndex);
        }
        catch (Exception ex)
        {
            _errorToast.Show("槽位重分配失败", ex.Message);
        }
    }

    /// <summary>
    /// 玩家在联机房间中选择自己的按键方案。更新本地端口分配并推送到 JS。
    /// </summary>
    internal async Task OnMyProfileChanged(int profileIndex)
    {
        try
        {
            int mySlot = _players.FirstOrDefault(p => p.ParticipantId == _myParticipantId)?.SlotIndex ?? 0;
            if (mySlot < 0 || mySlot >= 4) return;

            ConfigService.UpdateConfig(cfg =>
            {
                if (cfg.webKeyMap.PortProfileAssignment.Length > mySlot)
                    cfg.webKeyMap.PortProfileAssignment[mySlot] = profileIndex;
            });
            // SSR 阶段和断线时跳过 JS 互操作
            try
            {
                var json = System.Text.Json.JsonSerializer.Serialize(
                    ConfigService.GetConfig().webKeyMap.PortProfileAssignment);
                await JS.InvokeVoidAsync("setPortAssignment", json);
            }
            catch (Exception) { /* SSR 预渲染或 Circuit 断开时不可用 */ }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OnMyProfileChanged failed: {ex.Message}");
        }
    }

    // ============================================================
    //  生命周期 — Dispose
    // ============================================================

    public async ValueTask DisposeAsync()
    {
        // 单机模式清理
        if (_mode != EmulatorMode.Multiplayer)
        {
            // 切出页面时暂停 NES 引擎
            if (_isRomLoaded) NesHost.Pause();
            await FrameTimer.StopAsync();
            await AudioLoop.StopAsync();
            await AutoSave.StopAsync();
            NesHost.OnFrameReady -= OnFrameFromService;
            AudioLoop.OnAudioData -= OnAudioFromService;
        }

        // 联机模式清理
        if (_mode == EmulatorMode.Multiplayer)
        {
            // 取消事件订阅
            _multiplayerEventsSubscribed = false;
            UnsubscribeMultiplayerEvents();

            // 页面卸载只取消 UI 订阅；Scoped Hub 客户端在 Circuit 销毁时断开，
            // 服务端 OnDisconnectedAsync 统一进入重连宽限期。
        }

        UserService.OnUserChanged -= OnUserChanged;

        _ = JS.InvokeVoidAsync("stopInputPush");
        _ = JS.InvokeVoidAsync("stopGamepadPolling");

        _dotNetRef?.Dispose();

        GC.SuppressFinalize(this);
    }
}

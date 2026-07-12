using System.Collections.Concurrent;
using System.Diagnostics;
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
    [Inject] internal IRoomService RoomService { get; set; } = default!;
    [Inject] internal INESInstanceManager NESInstanceManager { get; set; } = default!;
    [Inject] internal CircuitConnectionState CircuitState { get; set; } = default!;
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

    internal string _myConnectionId = "";
    internal RoomInfo? _roomInfo;
    internal bool _isHost;
    internal List<PlayerSlot> _players = new();
    internal string _roomId = "";
    internal List<ChatMessage> _chatMessages = new();

    // ============================================================
    //  内部状态
    // ============================================================

    internal DotNetObjectReference<Emulator>? _dotNetRef;
    internal ErrorToast _errorToast = default!;

    // FPS 计数器
    internal int _frameCount;
    internal long _lastFpsTimestamp = Stopwatch.GetTimestamp();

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

    // Circuit 生命周期（区分页面内导航与 circuit 断开）
    private string? _initialUri;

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

        // ★ 记录初始 URI，用于在 DisposeAsync 中区分"页面内导航"与"circuit 断开"
        _initialUri = NavigationManager.Uri;

        // ★ SSR 预渲染时通过 User-Agent 预判移动端，避免桌面布局闪现
        DetectMobileFromServer();

        if (!_userChangedSubscribed)
        {
            UserService.OnUserChanged += OnUserChanged;
            _userChangedSubscribed = true;
        }

        // ★ 稳定联机连接 ID（Scoped 服务，同一 Circuit 内组件重建也不变）
        _myConnectionId = CircuitState.ConnectionId;

        // ★ 模式判断：URL 参数或检测已加入的房间
        if (!string.IsNullOrEmpty(room))
        {
            _mode = EmulatorMode.Multiplayer;
        }
        else if (_mode != EmulatorMode.Multiplayer)
        {
            // 检测是否仍在联机房间中（跨导航返回）
            var existingRoom = RoomService.FindRoomIdByConnection(_myConnectionId);
            if (!string.IsNullOrEmpty(existingRoom))
            {
                _mode = EmulatorMode.Multiplayer;
                _roomId = existingRoom;
                room = existingRoom; // 用于后续 InitMultiplayer 查找
            }
        }

        // SSR 预渲染已加载 ROM → 同步状态
        if (NesHost.IsRomLoaded)
        {
            _isRomLoaded = true;
            _lastLoadedRom = NesHost.CurrentRomId;
            _romId = NesHost.CurrentRomId;       // ★ 恢复 ROM ID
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
                // 联机模式：订阅 RoomService 事件，加入房间
                await InitMultiplayer();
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

            // URL ROM 参数加载（单机模式）
            if (!string.IsNullOrEmpty(rom) && _mode != EmulatorMode.Multiplayer)
                _ = LoadRom(rom);

            try
            {
                await JS.InvokeVoidAsync("initNesInput", _dotNetRef);
                await PushKeyMapToJs();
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

            // ★ 返回暂停页面时推送最后一帧画面（防止黑屏）
            if (_isPaused && _mode != EmulatorMode.Multiplayer)
            {
                var lastFrame = NesHost.GetCurrentFramePixels();
                if (lastFrame != null)
                {
                    _currentFrame = lastFrame;
                    _ = JS.InvokeVoidAsync("renderNesFrame", "nes-canvas", lastFrame, 256, 224);
                }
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

        // 订阅 RoomService 事件（注意事件签名含 roomId 首参）
        RoomService.OnFrameReady += OnMultiplayerFrame;
        RoomService.OnPlayerJoined += OnMultiplayerPlayerJoined;
        RoomService.OnPlayerLeft += OnMultiplayerPlayerLeft;
        RoomService.OnRoomUpdated += OnMultiplayerRoomUpdated;
        RoomService.OnHostChanged += OnMultiplayerHostChanged;
        RoomService.OnRoomClosed += OnMultiplayerRoomClosed;
        RoomService.OnGameStarted += OnMultiplayerGameStarted;
        RoomService.OnGamePaused += OnMultiplayerGamePaused;
        RoomService.OnGameResumed += OnMultiplayerGameResumed;
        RoomService.OnGameReset += OnMultiplayerGameReset;

        try
        {
            var request = new JoinRoomRequest
            {
                RoomId = room!,
                UserName = UserService.CurrentUserName
            };
            var result = await RoomService.JoinRoomAsync(_myConnectionId, request);
            if (result != null)
            {
                _roomInfo = result;
                _roomId = result.RoomId;
                _players = result.Slots.Where(s => !string.IsNullOrEmpty(s.ConnectionId)).ToList();
                _isHost = result.HostConnectionId == _myConnectionId;
                _chatMessages.Add(new ChatMessage { Sender = "SYS", Text = $"加入了房间 \"{result.RoomName}\"", Time = DateTime.Now.ToString("HH:mm") });
                StateHasChanged();
            }
            else
            {
                _errorToast.Show("加入房间失败", "房间不存在或已关闭。");
                _mode = EmulatorMode.Single;
            }
        }
        catch (Exception ex)
        {
            _errorToast.Show("加入房间失败", ex.Message);
            _mode = EmulatorMode.Single;
        }
    }

    internal void CleanupMultiplayer()
    {
        _multiplayerEventsSubscribed = false;
        UnsubscribeMultiplayerEvents();

        if (!string.IsNullOrEmpty(_myConnectionId))
        {
            _ = RoomService.LeaveRoomAsync(_myConnectionId);
        }
    }

    /// <summary>取消所有 RoomService 事件订阅（不离开房间）</summary>
    private void UnsubscribeMultiplayerEvents()
    {
        if (RoomService == null) return;
        RoomService.OnFrameReady -= OnMultiplayerFrame;
        RoomService.OnPlayerJoined -= OnMultiplayerPlayerJoined;
        RoomService.OnPlayerLeft -= OnMultiplayerPlayerLeft;
        RoomService.OnRoomUpdated -= OnMultiplayerRoomUpdated;
        RoomService.OnHostChanged -= OnMultiplayerHostChanged;
        RoomService.OnRoomClosed -= OnMultiplayerRoomClosed;
        RoomService.OnGameStarted -= OnMultiplayerGameStarted;
        RoomService.OnGamePaused -= OnMultiplayerGamePaused;
        RoomService.OnGameResumed -= OnMultiplayerGameResumed;
        RoomService.OnGameReset -= OnMultiplayerGameReset;
    }

    internal async Task LeaveRoom()
    {
        CleanupMultiplayer();
        _chatMessages.Clear();
        _players.Clear();
        _roomInfo = null;
        _roomId = "";
        _isHost = false;
        _isRomLoaded = false;
        _canvasReady = false;
        _mode = EmulatorMode.Single;
        await InvokeAsync(StateHasChanged);
    }

    // ============================================================
    //  联机事件回调
    // ============================================================

    internal void OnMultiplayerFrame(string roomId, byte[] jpegData, byte[]? audioBlock)
    {
        if (_mode != EmulatorMode.Multiplayer || roomId != _roomId) return;
        if (!_canvasReady || _isPaused || _framePending > 2) return;

        // 从 NESInstanceManager 获取 RGBA 像素用于 Canvas 渲染
        var runner = NESInstanceManager.Get(_roomId);
        var pixelData = runner?.GetFramePixels();
        if (pixelData == null) return;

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

        // 音频暂存
        if (audioBlock != null && audioBlock.Length > 0)
        {
            _pendingAudioChunks.Enqueue(audioBlock);
            while (_pendingAudioChunks.Count > 8)
                _pendingAudioChunks.TryDequeue(out _);
        }

        Interlocked.Increment(ref _framePending);
        _ = InvokeAsync(async () =>
        {
            try
            {
                if (_isPaused) return;
                await JS.InvokeVoidAsync("renderNesFrame", "nes-canvas", pixelData, 256, 224);

                // 推送音频
                var chunks = new List<byte[]>();
                while (_pendingAudioChunks.TryDequeue(out var c))
                    chunks.Add(c);
                int total = chunks.Sum(c => c.Length);
                if (total > 0)
                {
                    var merged = new byte[total];
                    int off = 0;
                    foreach (var c in chunks) { Array.Copy(c, 0, merged, off, c.Length); off += c.Length; }
                    try { await JS.InvokeVoidAsync("pushAudioData", merged); }
                    catch (JSDisconnectedException) { }
                }
            }
            catch (JSDisconnectedException) { _canvasReady = false; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"renderNesFrame failed: {ex.Message}"); }
            finally { Interlocked.Decrement(ref _framePending); }
        });
    }

    internal void OnMultiplayerPlayerJoined(string roomId, PlayerSlot player)
    {
        if (_mode != EmulatorMode.Multiplayer || roomId != _roomId) return;
        _players = _roomInfo?.Slots.Where(s => !string.IsNullOrEmpty(s.ConnectionId)).ToList() ?? _players;
        _chatMessages.Add(new ChatMessage { Sender = "SYS", Text = $"{player.Nickname} 加入了房间", Time = DateTime.Now.ToString("HH:mm") });
        InvokeAsync(StateHasChanged);
    }

    internal void OnMultiplayerPlayerLeft(string roomId, int slotIndex)
    {
        if (roomId != _roomId) return;
        _players = _roomInfo?.Slots.Where(s => !string.IsNullOrEmpty(s.ConnectionId)).ToList() ?? _players;
        InvokeAsync(StateHasChanged);
    }

    internal void OnMultiplayerRoomUpdated(RoomInfo info)
    {
        if (info.RoomId != _roomId) return;
        _roomInfo = info;
        _players = info.Slots.Where(s => !string.IsNullOrEmpty(s.ConnectionId)).ToList();
        _isHost = info.HostConnectionId == _myConnectionId;
        InvokeAsync(StateHasChanged);
    }

    internal void OnMultiplayerHostChanged(string roomId, string newHostConnId)
    {
        if (roomId != _roomId) return;
        _isHost = newHostConnId == _myConnectionId;
        _chatMessages.Add(new ChatMessage { Sender = "SYS", Text = "房主已变更", Time = DateTime.Now.ToString("HH:mm") });
        InvokeAsync(StateHasChanged);
    }

    internal void OnMultiplayerRoomClosed(string roomId, string reason)
    {
        if (roomId != _roomId) return;
        _chatMessages.Add(new ChatMessage { Sender = "SYS", Text = $"房间已关闭: {reason}", Time = DateTime.Now.ToString("HH:mm") });
        _ = LeaveRoom();
    }

    internal void OnMultiplayerGameStarted(string roomId)
    {
        if (roomId != _roomId) return;
        _isRomLoaded = true;
        _isPaused = false;
        _romInfo = _roomInfo?.RomId != null ? RomStorage.ParseRomHeader(_roomInfo.RomId) : null;
        _canvasReady = false;
        _chatMessages.Add(new ChatMessage { Sender = "SYS", Text = "游戏已开始!", Time = DateTime.Now.ToString("HH:mm") });
        InvokeAsync(StateHasChanged);
    }

    internal void OnMultiplayerGamePaused(string roomId)
    {
        if (roomId != _roomId) return;
        _isPaused = true;
        Interlocked.Exchange(ref _framePending, 0);
        InvokeAsync(StateHasChanged);
    }

    internal void OnMultiplayerGameResumed(string roomId)
    {
        if (roomId != _roomId) return;
        _isPaused = false;
        InvokeAsync(StateHasChanged);
    }

    internal void OnMultiplayerGameReset(string roomId)
    {
        if (roomId != _roomId) return;
        _isPaused = false;
        _frameCount = 0;
        InvokeAsync(StateHasChanged);
    }

    // ============================================================
    //  ROM 列表点击（统一切换入口）
    // ============================================================

    internal async Task HandleRomSelected(string romId)
    {
        if (_mode == EmulatorMode.Multiplayer)
        {
            // 联机模式：只有房主可切换 ROM
            if (!_isHost) return;
            await RoomService.ChangeGameAsync(_roomId, _myConnectionId, romId);
        }
        else
        {
            await LoadRom(romId);
        }
    }

    // ============================================================
    //  聊天
    // ============================================================

    internal async Task SendChat(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _chatMessages.Add(new ChatMessage
        {
            Sender = UserService.CurrentUserName,
            Text = message,
            Time = DateTime.Now.ToString("HH:mm")
        });
        await InvokeAsync(StateHasChanged);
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

    internal void TogglePause()
    {
        if (_mode == EmulatorMode.Multiplayer)
        {
            if (!_isHost) return;
            if (_isPaused)
                _ = RoomService.ResumeGameAsync(_roomId, _myConnectionId);
            else
                _ = RoomService.PauseGameAsync(_roomId, _myConnectionId);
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
            _ = RoomService.ResetGameAsync(_roomId, _myConnectionId);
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
            _ = RoomService.ResetGameAsync(_roomId, _myConnectionId);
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
                await JS.InvokeVoidAsync("renderNesFrame", "nes-canvas", pixelData, 256, 224);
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
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"renderNesFrame failed: {ex.Message}"); }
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
        if (_currentFrame is null) return;
        await JS.InvokeVoidAsync("downloadScreenshot", _currentFrame, 256, 224);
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
        byte[]? data;
        if (_mode == EmulatorMode.Multiplayer)
        {
            data = RoomService.GetRoomSaveState(_roomId);
        }
        else
        {
            data = NesHost.GetSaveState();
        }
        if (data != null)
        {
            // 优先从 NES 引擎获取当前帧（最可靠），_currentFrame 为 fallback
            var frameForThumb = NesHost.GetCurrentFramePixels() ?? _currentFrame;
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

    internal void HandleLoadState()
    {
        if (!_isRomLoaded || string.IsNullOrEmpty(_romId)) return;
        var data = SaveStateService.LoadFromSlot(UserService.CurrentUserName, _romId, _currentSlot);
        if (data != null)
        {
            if (_mode == EmulatorMode.Multiplayer)
            {
                RoomService.LoadRoomSaveState(_roomId, data);
            }
            else
            {
                NesHost.LoadSaveState(data);
            }
        }
    }

    internal async Task HandleDeleteSlot(int slotIndex)
    {
        if (!_isRomLoaded || string.IsNullOrEmpty(_romId)) return;
        var userName = UserService.CurrentUserName;
        SaveStateService.DeleteSlot(userName, _romId, slotIndex);
        _saveSlots = SaveStateService.GetSlotsForRom(userName, _romId);
        LoadAllSaveSlots();
        await InvokeAsync(StateHasChanged);
    }

    // ============================================================
    //  输入
    // ============================================================

    /// <summary>将配置中的键位映射序列化为 JSON 并推送到 JS 端（仅在首次初始化时调用）。</summary>
    internal async Task PushKeyMapToJs()
    {
        try
        {
            var keyMap = ConfigService.GetConfig().webKeyMap.Player1;
            var json = System.Text.Json.JsonSerializer.Serialize(keyMap);
            await JS.InvokeVoidAsync("setKeyMap", json);
        }
        catch (Exception ex)
        {
            // 配置推送失败不影响模拟器运行（JS 端将使用默认映射）
            System.Diagnostics.Debug.WriteLine($"PushKeyMapToJs failed: {ex.Message}");
        }
    }

    /// <summary>
    /// JS 键盘/手柄输入回调。由 JS 端 requestAnimationFrame 循环以 ~60fps 调用。
    /// </summary>
    [JSInvokable]
    public void OnInputChange(uint buttonFlags)
    {
        if (!_audioResumed && buttonFlags != 0)
        {
            _audioResumed = true;
            _ = JS.InvokeVoidAsync("resumeAudio");
        }

        if (_mode == EmulatorMode.Multiplayer)
        {
            // 联机模式：输入发送到 RoomService
            RoomService.ProcessPlayerInput(_roomId, _myConnectionId, new GameInputPayload
            {
                PlayerIndex = 0,
                ButtonFlags = buttonFlags
            });
        }
        else
        {
            NesHost.SetControllerState(new ControllerState
            {
                raw0 = buttonFlags,
                valid = true
            });
        }
    }

    /// <summary>
    /// 触屏虚拟手柄按钮回调。
    /// </summary>
    internal void HandleVirtualButton(uint flags)
    {
        if (flags != 0) EnsureAudioResumed();

        if (_mode == EmulatorMode.Multiplayer)
        {
            RoomService.ProcessPlayerInput(_roomId, _myConnectionId, new GameInputPayload
            {
                PlayerIndex = 0,
                ButtonFlags = flags
            });
        }
        else
        {
            NesHost.SetControllerState(new ControllerState
            {
                raw0 = flags,
                valid = flags != 0
            });
        }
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

            // ★ 区分"页面内导航"与"circuit 断开"
            // 导航时 URI 已变更为目标页面 → 保留房间连接
            // Circuit 断开时 URI 不变 → 离开房间
            bool isNavigatingAway = _initialUri != null && _initialUri != NavigationManager.Uri;
            if (isNavigatingAway)
            {
                // 页面内导航（切换到 Lobby/Settings 等）→ 保留房间连接
                System.Diagnostics.Debug.WriteLine($"Emulator disposed via navigation, keeping room: {_roomId}");
            }
            else
            {
                // Circuit 断开（关闭标签页、刷新、超时）→ 标记断开，保留重连宽限期
                System.Diagnostics.Debug.WriteLine($"Emulator disposed via circuit teardown, marking disconnected: {_roomId}");
                if (!string.IsNullOrEmpty(_myConnectionId))
                {
                    RoomService.MarkDisconnected(_myConnectionId);
                }
            }
        }

        UserService.OnUserChanged -= OnUserChanged;

        _ = JS.InvokeVoidAsync("stopInputPush");
        _ = JS.InvokeVoidAsync("stopGamepadPolling");

        _dotNetRef?.Dispose();

        GC.SuppressFinalize(this);
    }
}

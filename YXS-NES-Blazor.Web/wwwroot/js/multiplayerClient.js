(function () {
    let connection = null, dotNetRef = null, fallbackToken = null;
    let currentRoom = null, participantId = null, reconnectToken = null, lastStatsAt = 0;
    let pendingFrame = null, latencyTimer = 0;
    // 视频帧合并：收到帧只记录最新一帧，用 requestAnimationFrame 渲染，
    // 避免慢设备/主线程繁忙时 WebSocket 消息在 JS 队列中累积、延迟持续增长。
    let latestFrame = null, frameRafId = 0;

    function scheduleFrameRender(frameData) {
        latestFrame = frameData;
        if (frameRafId) return; // 本帧周期已有待渲染帧，直接覆盖为最新帧
        frameRafId = requestAnimationFrame(() => {
            frameRafId = 0;
            const data = latestFrame;
            latestFrame = null;
            if (data && document.getElementById('nes-canvas') && window.renderNesRle) {
                window.renderNesRle('nes-canvas', data);
            }
        });
    }

    const sessionKey = roomId => 'nes_mp_' + roomId;
    const notify = (method, ...args) => dotNetRef
        ? dotNetRef.invokeMethodAsync(method, ...args).catch(() => {})
        : Promise.resolve();

    // SignalR MessagePack 按 C# 属性名区分大小写；JS 互操作则使用 camelCase。
    const ROOM_STATE_MAP = {0: 'Waiting', 1: 'Starting', 2: 'Playing', 3: 'Paused', 4: 'Closing', 5: 'Closed'};
    const PLAYER_ROLE_MAP = {0: 'Host', 1: 'Guest', 2: 'Spectator'};

    function normalizeEnumValues(obj) {
        if (obj == null || typeof obj !== 'object' || obj instanceof Uint8Array || obj instanceof Date)
            return obj;
        if (Array.isArray(obj)) return obj.map(normalizeEnumValues);
        const result = {};
        for (const [key, value] of Object.entries(obj)) {
            if (key === 'state' && typeof value === 'number' && ROOM_STATE_MAP[value] !== undefined)
                result[key] = ROOM_STATE_MAP[value];
            else if (key === 'role' && typeof value === 'number' && PLAYER_ROLE_MAP[value] !== undefined)
                result[key] = PLAYER_ROLE_MAP[value];
            else
                result[key] = normalizeEnumValues(value);
        }
        return result;
    }

    function mapObjectKeys(value, keyMapper) {
        if (value == null || typeof value !== 'object' || value instanceof Uint8Array || value instanceof Date)
            return value;
        if (Array.isArray(value)) return value.map(item => mapObjectKeys(item, keyMapper));
        const result = {};
        for (const [key, item] of Object.entries(value))
            result[keyMapper(key)] = mapObjectKeys(item, keyMapper);
        return result;
    }

    const toPascalCase = value => mapObjectKeys(value,
        key => key.length ? key[0].toUpperCase() + key.slice(1) : key);
    const toCamelCase = value => mapObjectKeys(value,
        key => key.length ? key[0].toLowerCase() + key.slice(1) : key);
    const invoke = async (method, ...args) => normalizeEnumValues(toCamelCase(
        await connection.invoke(method, ...args.map(toPascalCase))));
    const send = (method, ...args) => connection.send(method, ...args.map(toPascalCase));

    function saveSession(result) {
        currentRoom = result.room;
        participantId = result.participantId;
        reconnectToken = result.reconnectToken;
        sessionStorage.setItem(sessionKey(result.room.roomId), JSON.stringify({
            participantId: result.participantId,
            reconnectToken: result.reconnectToken,
            expiresAt: result.reconnectExpiresAt
        }));
    }

    function loadSession(roomId) {
        const value = sessionStorage.getItem(sessionKey(roomId));
        if (!value) return null;
        try {
            const session = JSON.parse(value);
            if (new Date(session.expiresAt) <= new Date()) {
                sessionStorage.removeItem(sessionKey(roomId));
                return null;
            }
            return session;
        } catch (_) {
            sessionStorage.removeItem(sessionKey(roomId));
            return null;
        }
    }

    function clearSession() {
        if (currentRoom) sessionStorage.removeItem(sessionKey(currentRoom.roomId));
        currentRoom = null;
        participantId = null;
        reconnectToken = null;
    }

    function base64ToBytes(value) {
        if (!value) return null;
        if (value instanceof Uint8Array) return value;
        const binary = atob(value);
        const bytes = new Uint8Array(binary.length);
        for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
        return bytes;
    }

    function registerHandlers() {
        connection.on('RoomUpdated', value => {
            const room = normalizeEnumValues(toCamelCase(value));
            currentRoom = room;
            notify('OnRoomUpdated', room);
        });
        connection.on('RoomListUpdated', rooms => notify('OnRoomListUpdated', normalizeEnumValues(toCamelCase(rooms))));
        connection.on('PlayerJoined', player => notify('OnPlayerJoined', normalizeEnumValues(toCamelCase(player))));
        connection.on('PlayerLeft', (id, slot) => notify('OnPlayerLeft', id, slot));
        connection.on('HostChanged', id => notify('OnHostChanged', id));
        connection.on('Kicked', reason => { clearSession(); notify('OnKicked', reason); });
        connection.on('RoomClosed', reason => { clearSession(); notify('OnRoomClosed', reason); });
        connection.on('GameStarted', () => notify('OnGameStarted'));
        connection.on('GamePaused', () => notify('OnGamePaused'));
        connection.on('GameResumed', () => notify('OnGameResumed'));
        connection.on('GameReset', () => notify('OnGameReset'));
        connection.on('Error', message => notify('OnError', message));
        connection.on('ReceiveFrame', value => {
            const frame = toCamelCase(value);
            const frameData = base64ToBytes(frame.frameData);
            if (frameData && window.renderNesRle) {
                if (document.getElementById('nes-canvas')) {
                    scheduleFrameRender(frameData);
                    pendingFrame = null;
                } else {
                    pendingFrame = frameData; // canvas 尚未就绪，缓存最新帧
                }
            }
            const audio = base64ToBytes(frame.audioData);
            if (audio && window.pushAudioData) window.pushAudioData(audio);

            const now = performance.now();
            if (now - lastStatsAt >= 1000) {
                lastStatsAt = now;
                notify('OnFrameStatsUpdated', frame.frameNumber || 0);
            }
        });
        connection.onreconnecting(() => notify('OnConnectionStateChanged', false));
        connection.onreconnected(async () => {
            notify('OnConnectionStateChanged', true);
            if (!currentRoom || !reconnectToken) return;
            try {
                const result = await invoke('JoinRoom', {
                    roomId: currentRoom.roomId, password: null, reconnectToken: reconnectToken
                });
                saveSession(result);
                notify('OnRoomUpdated', result.room);
            } catch (_) {
                notify('OnError', '联机重连失败，请重新加入房间');
            }
        });
        connection.onclose(() => notify('OnConnectionStateChanged', false));
    }

    async function ensureConnected(ref, token) {
        dotNetRef = ref;
        fallbackToken = token;
        if (!connection) {
            connection = new signalR.HubConnectionBuilder()
                .withUrl('/hubs/multiplayer', {
                    accessTokenFactory: () => dotNetRef
                        ? dotNetRef.invokeMethodAsync('GetAccessToken').catch(() => fallbackToken)
                        : fallbackToken
                })
                .withHubProtocol(new signalR.protocols.msgpack.MessagePackHubProtocol())
                .withAutomaticReconnect([0, 2000, 5000, 10000])
                .configureLogging(signalR.LogLevel.Warning)
                .build();
            registerHandlers();
        }
        if (connection.state === signalR.HubConnectionState.Disconnected) {
            await connection.start();
            notify('OnConnectionStateChanged', true);
        }
        // 启动延迟测量定时器（5s 间隔）
        if (!latencyTimer) {
            latencyTimer = setInterval(async () => {
                if (!connection || connection.state !== signalR.HubConnectionState.Connected) return;
                try {
                    const start = performance.now();
                    await connection.invoke('Ping', Date.now());
                    const rtt = Math.round(performance.now() - start);
                    try { await connection.send('ReportLatency', rtt); } catch {}
                } catch {}
            }, 5000);
        }
    }

    window.multiplayerClient = {
        ensureConnected: ensureConnected,
        getRoomList: () => invoke('GetRoomList'),
        createRoom: async request => { const r = await invoke('CreateRoom', request); saveSession(r); return r; },
        joinRoom: async (roomId, password) => {
            const stored = loadSession(roomId);
            // 优先使用重连令牌恢复会话；失败则作为新参与者加入
            let r;
            try {
                r = await invoke('JoinRoom', {
                    roomId: roomId, password: password || null,
                    reconnectToken: stored ? stored.reconnectToken : null
                });
            } catch (first) {
                if (stored) {
                    try {
                        r = await invoke('JoinRoom', {
                            roomId: roomId, password: password || null,
                            reconnectToken: null
                        });
                    } catch { throw first; }
                } else { throw first; }
            }
            saveSession(r);
            return r;
        },
        leaveRoom: async () => {
            if (connection && connection.state === signalR.HubConnectionState.Connected)
                await invoke('LeaveRoom');
            clearSession();
        },
        sendInput: input => send('SendInput', input),
        startGame: () => invoke('StartGame'),
        pauseGame: () => invoke('PauseGame'),
        resumeGame: () => invoke('ResumeGame'),
        resetGame: () => invoke('ResetGame'),
        changeGame: romId => invoke('ChangeGame', romId),
        kickPlayer: id => invoke('KickPlayer', id),
        promoteSpectator: id => invoke('PromoteSpectator', id),
        demotePlayer: id => invoke('DemotePlayer', id),
        reassignSlot: (participantId, newSlotIndex) => invoke('ReassignSlot', participantId, newSlotIndex),
        renderPendingFrame: () => {
            const data = pendingFrame;
            pendingFrame = null;
            if (data && document.getElementById('nes-canvas')) scheduleFrameRender(data);
        },
        requestSaveState: async () => base64ToBytes(await invoke('RequestSaveState')),
        applySaveState: data => invoke('ApplySaveState',
            data instanceof Uint8Array ? data : new Uint8Array(data)),
        dispose: async () => {
            if (latencyTimer) { clearInterval(latencyTimer); latencyTimer = 0; }
            if (connection) await connection.stop();
            connection = null; dotNetRef = null; fallbackToken = null;
            currentRoom = null; participantId = null; reconnectToken = null;
        }
    };
})();

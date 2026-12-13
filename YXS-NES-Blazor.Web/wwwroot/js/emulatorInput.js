// emulatorInput.js — 键盘事件捕获 + Gamepad API 轮询
// 将用户输入转换为 NES 按钮标志

const NES_BUTTONS = {
    UP: 1, DOWN: 2, LEFT: 4, RIGHT: 8,
    A: 16, B: 32, SELECT: 64, START: 128,
    MIC: 256
};

// 默认键位映射（KeyboardEvent.code → NES 按钮名）
const defaultKeyMap = {
    'ArrowUp': 'UP', 'KeyW': 'UP', 'Numpad8': 'UP',
    'ArrowDown': 'DOWN', 'KeyS': 'DOWN', 'Numpad2': 'DOWN',
    'ArrowLeft': 'LEFT', 'KeyA': 'LEFT', 'Numpad4': 'LEFT',
    'ArrowRight': 'RIGHT', 'KeyD': 'RIGHT', 'Numpad6': 'RIGHT',
    'KeyK': 'A', 'KeyX': 'A',
    'KeyJ': 'B', 'KeyZ': 'B',
    'Enter': 'START', 'NumpadEnter': 'START',
    'ShiftLeft': 'SELECT', 'ShiftRight': 'SELECT'
};

// 当前生效的按键方案列表和端口分配
// currentProfiles: [{ name, map: { code→buttonName } }]
// portAssignment[4]: 每个端口对应的 profile 索引
// portFlags[4]: 每个端口的 NES 输入标志位
let currentProfiles = [];
let portAssignment = [0, 0, 0, 0];
let portFlags = [0, 0, 0, 0];
let dotNetRef = null;

/// <summary>
/// 从 C# 端接收键位映射配置并更新运行时映射。
/// </summary>
/// <param name="keyMapJson">
/// JSON 字符串，格式：{ "UP": "ArrowUp", "DOWN": "ArrowDown", ... }
/// NES 按钮名 → KeyboardEvent.code 的正向映射。
/// </param>
window.setKeyProfiles = function (keyProfilesJson) {
    try {
        var data = JSON.parse(keyProfilesJson);
        var profiles = data.profiles || [];
        var assignment = data.portAssignment || [0, 0, 0, 0];

        // 补齐 portAssignment 长度为 4
        while (assignment.length < 4) assignment.push(0);

        // 将每个方案的 keyMap（NES按钮名→code）反转为 code→NES按钮名
        var newProfiles = [];
        for (var p = 0; p < profiles.length; p++) {
            var fwd = profiles[p].keyMap || profiles[p].KeyMap || {};
            var inv = {};
            for (var btn in fwd) {
                if (fwd.hasOwnProperty(btn)) {
                    inv[fwd[btn]] = btn;
                }
            }
            // 自动补充 Numpad 键位别名
            if (inv['Enter']) inv['NumpadEnter'] = inv['Enter'];
            if (inv['ArrowUp']) inv['Numpad8'] = 'UP';
            if (inv['ArrowDown']) inv['Numpad2'] = 'DOWN';
            if (inv['ArrowLeft']) inv['Numpad4'] = 'LEFT';
            if (inv['ArrowRight']) inv['Numpad6'] = 'RIGHT';

            newProfiles.push({ name: profiles[p].name || profiles[p].Name || ('Profile ' + p), map: inv });
        }

        // 至少保证一个默认方案
        if (newProfiles.length === 0) {
            newProfiles.push({ name: 'Default', map: Object.assign({}, defaultKeyMap) });
        }

        currentProfiles = newProfiles;
        portAssignment = assignment;
    } catch (e) {
        // 解析失败时回退到默认
        currentProfiles = [{ name: 'Default', map: Object.assign({}, defaultKeyMap) }];
        portAssignment = [0, 0, 0, 0];
    }
};

/// <summary>
/// 轻量更新端口分配（无需重新发送全部方案）。
/// </summary>
window.setPortAssignment = function (assignmentJson) {
    try {
        var arr = JSON.parse(assignmentJson);
        while (arr.length < 4) arr.push(0);
        if (arr.length > 4) arr = arr.slice(0, 4);
        portAssignment = arr;
    } catch (e) {
        // 静默失败，保持现有分配
    }
};

window.initNesInput = function (dotNetObjectRef) {
    dotNetRef = dotNetObjectRef;

    // 键盘按下
    document.addEventListener('keydown', function (e) {
        var active = document.activeElement;

        // 输入框内不劫持按键（允许正常文字输入）
        if (active && (active.tagName === 'INPUT' || active.tagName === 'TEXTAREA' || active.tagName === 'SELECT' || active.isContentEditable)) {
            return;
        }

        const key = e.code;

        // 按钮/链接上保留原生键盘行为：
        // - Tab / Shift+Tab 正常移动焦点（不再全局拦截）
        // - Enter / Space 激活当前按钮
        // - 其他游戏按键则移出按钮焦点，继续走下面的游戏输入逻辑
        if (active && (active.tagName === 'BUTTON' || active.tagName === 'A')) {
            if (key === 'Tab') return;
            if (key === 'Enter' || key === 'NumpadEnter' || key === 'Space') return;
            active.blur();
        }

        // 遍历所有端口，在各方案中查找按键映射
        let matchedAny = false;
        for (let i = 0; i < 4; i++) {
            var profile = currentProfiles[portAssignment[i]];
            if (profile && profile.map && profile.map[key]) {
                var btn = profile.map[key];
                if (NES_BUTTONS[btn]) {
                    portFlags[i] |= NES_BUTTONS[btn];
                    matchedAny = true;
                }
            }
        }
        if (matchedAny) {
            // ★ 用户手势上下文内恢复 AudioContext（移动端关键）
            if (window.tryResumeAudioSync) window.tryResumeAudioSync();
            e.preventDefault();
        }

        // 阻止方向键和空格的默认行为（Tab 不再拦截，保证键盘导航可用）
        if (['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Numpad8', 'Numpad2', 'Numpad4', 'Numpad6', 'Space', 'Enter', 'NumpadEnter'].includes(key)) {
            e.preventDefault();
        }
    });

    // 键盘释放
    document.addEventListener('keyup', function (e) {
        // 如果焦点在输入框中，跳过游戏按键处理
        var active = document.activeElement;
        if (active && (active.tagName === 'INPUT' || active.tagName === 'TEXTAREA' || active.tagName === 'SELECT' || active.isContentEditable)) {
            return;
        }

        const key = e.code;
        // 遍历所有端口，清除匹配按键
        for (let i = 0; i < 4; i++) {
            var profile = currentProfiles[portAssignment[i]];
            if (profile && profile.map && profile.map[key]) {
                var btn = profile.map[key];
                if (NES_BUTTONS[btn]) {
                    portFlags[i] &= ~NES_BUTTONS[btn];
                }
            }
        }

    });
};

// 更新 .NET 对象引用（用于 Blazor 电路重连后恢复输入，无需重新绑定事件监听器）
window.updateNesInputRef = function (dotNetObjectRef) {
    dotNetRef = dotNetObjectRef;
};

// 手柄轮询
let gamepadInterval = null;

window.startGamepadPolling = function () {
    if (gamepadInterval) return;
    gamepadInterval = setInterval(function () {
        const gamepads = navigator.getGamepads();
        for (const gp of gamepads) {
            if (!gp) continue;
            // D-Pad (axes)
            if (gp.axes[0] < -0.5) portFlags[0] |= NES_BUTTONS.LEFT;
            else if (gp.axes[0] > 0.5) portFlags[0] |= NES_BUTTONS.RIGHT;
            else { portFlags[0] &= ~NES_BUTTONS.LEFT; portFlags[0] &= ~NES_BUTTONS.RIGHT; }
            if (gp.axes[1] < -0.5) portFlags[0] |= NES_BUTTONS.UP;
            else if (gp.axes[1] > 0.5) portFlags[0] |= NES_BUTTONS.DOWN;
            else { portFlags[0] &= ~NES_BUTTONS.UP; portFlags[0] &= ~NES_BUTTONS.DOWN; }
            // Face buttons
            if (gp.buttons[0] && gp.buttons[0].pressed) portFlags[0] |= NES_BUTTONS.A; else portFlags[0] &= ~NES_BUTTONS.A;
            if (gp.buttons[1] && gp.buttons[1].pressed) portFlags[0] |= NES_BUTTONS.B; else portFlags[0] &= ~NES_BUTTONS.B;
            if (gp.buttons[8] && gp.buttons[8].pressed) portFlags[0] |= NES_BUTTONS.SELECT; else portFlags[0] &= ~NES_BUTTONS.SELECT;
            if (gp.buttons[9] && gp.buttons[9].pressed) portFlags[0] |= NES_BUTTONS.START; else portFlags[0] &= ~NES_BUTTONS.START;
        }
    }, 50);
};

window.stopGamepadPolling = function () {
    if (gamepadInterval) {
        clearInterval(gamepadInterval);
        gamepadInterval = null;
    }
};

window.getCurrentInputFlags = function () {
    return portFlags[0];
};

// 输入推送循环：状态变化立即发送，并以 20Hz 心跳重发完整状态。
// 心跳保证长按不会被误判为输入失效，同时限制 SignalR 消息频率。
let inputPushRunning = false;
// 联机模式下 >=0 表示本地槽位：输入直接从浏览器发往联机 Hub，
// 不再绕 Blazor 电路（浏览器→服务端→浏览器→Hub），避免每帧输入多两跳。
let multiplayerInputSlot = -1;

window.setMultiplayerInputSlot = function (slot) {
    multiplayerInputSlot = (Number.isInteger(slot) && slot >= 0 && slot < 4) ? slot : -1;
};

window.startInputPush = function () {
    if (inputPushRunning) return;
    inputPushRunning = true;
    let lastFlags = [0, 0, 0, 0];
    let lastSentAt = 0;
    function push() {
        if (!inputPushRunning) return;
        const now = performance.now();
        let changed = false;
        for (let i = 0; i < 4; i++) {
            if (portFlags[i] !== lastFlags[i]) { changed = true; break; }
        }
        if (changed || now - lastSentAt >= 50) {
            if (multiplayerInputSlot >= 0 && window.multiplayerClient) {
                // 联机：浏览器直发 Hub，输入链路只保留一次网络往返。
                try { window.tryResumeAudioSync(); } catch (_) { }
                try {
                    const sent = window.multiplayerClient.sendInput({
                        playerIndex: 0,
                        buttonFlags: portFlags[multiplayerInputSlot]
                    });
                    if (sent && typeof sent.catch === 'function') sent.catch(function () { });
                } catch (_) { /* 连接重建中，下一次心跳会重发 */ }
            } else if (dotNetRef) {
                // 单机/联机初始化阶段：沿用 Blazor 电路路径。
                dotNetRef.invokeMethodAsync('OnInputChangeCombined', portFlags[0], portFlags[1], portFlags[2], portFlags[3])
                    .catch(function () {
                        // dotNetRef 可能在 Blazor 电路重连后过期，静默处理
                    });
            }
            lastFlags = [portFlags[0], portFlags[1], portFlags[2], portFlags[3]];
            lastSentAt = now;
        }
        requestAnimationFrame(push);
    }
    requestAnimationFrame(push);
};

window.stopInputPush = function () {
    inputPushRunning = false;
};

// ================================================================
//  虚拟手柄触摸事件 — document 级事件委托 + pointer capture
//  使用 pointerId 映射表支持多指同时操作，消除 Blazor SignalR 往返
//  portFlags[0] 由 startInputPush rAF 循环自动同步到服务端
// ================================================================

/** 按 pointerId 追踪每个活动触点的状态 */
var activePointers = new Map();
var gamepadTouchActive = false;
var _vgpAbortController = null;

window.initVirtualGamepad = function () {
    if (gamepadTouchActive) return;
    gamepadTouchActive = true;
    _vgpAbortController = new AbortController();
    var sig = _vgpAbortController.signal;

    // pointerdown — 按钮按下
    document.addEventListener('pointerdown', function (e) {
        var btn = e.target.closest('[data-nes-button]');
        if (!btn) return;
        var nesBtn = btn.getAttribute('data-nes-button');
        if (!nesBtn || !NES_BUTTONS[nesBtn]) return;

        // 位或 — 同一按钮被多指按下时安全（no-op）
        portFlags[0] |= NES_BUTTONS[nesBtn];
        btn.classList.add('pressed');

        // ★ 用户手势上下文内恢复 AudioContext（移动端无声的根本原因）
        if (window.tryResumeAudioSync) window.tryResumeAudioSync();

        // ★ setPointerCapture 确保 pointerup/pointercancel 始终在此元素上触发
        // （即使手指滑出按钮或 DOM 外，解决了 pointerleave 不冒泡的问题）
        try { btn.setPointerCapture(e.pointerId); } catch (_) { /* 元素可能已分离 */ }

        // 记录触点信息，用于精确清除
        activePointers.set(e.pointerId, { nesButton: nesBtn, element: btn });

        e.preventDefault();
    }, { signal: sig });

    // pointerup — 按钮释放
    document.addEventListener('pointerup', function (e) {
        var info = activePointers.get(e.pointerId);
        if (!info) return;  // 不是虚拟手柄触点

        portFlags[0] &= ~NES_BUTTONS[info.nesButton];
        info.element.classList.remove('pressed');
        activePointers.delete(e.pointerId);
        e.preventDefault();
    }, { signal: sig });

    // pointercancel — 系统中断（来电、通知下拉、手势冲突）
    document.addEventListener('pointercancel', function (e) {
        var info = activePointers.get(e.pointerId);
        if (!info) return;

        portFlags[0] &= ~NES_BUTTONS[info.nesButton];
        info.element.classList.remove('pressed');
        activePointers.delete(e.pointerId);
    }, { signal: sig });

    // lostpointercapture — 安全网（元素移除、浏览器强制释放）
    document.addEventListener('lostpointercapture', function (e) {
        var info = activePointers.get(e.pointerId);
        if (!info) return;

        portFlags[0] &= ~NES_BUTTONS[info.nesButton];
        info.element.classList.remove('pressed');
        activePointers.delete(e.pointerId);
    }, { signal: sig });

    // 阻止虚拟手柄按钮的长按上下文菜单
    document.addEventListener('contextmenu', function (e) {
        if (e.target.closest('[data-nes-button]')) {
            e.preventDefault();
        }
    }, { signal: sig });

    // 阻止虚拟手柄按钮的文本选择（长按触发复制行为的另一来源）
    document.addEventListener('selectstart', function (e) {
        if (e.target.closest('[data-nes-button]')) {
            e.preventDefault();
        }
    }, { signal: sig });
};

window.stopVirtualGamepad = function () {
    gamepadTouchActive = false;
    activePointers.clear();
    if (_vgpAbortController) {
        _vgpAbortController.abort();
        _vgpAbortController = null;
    }
};

// Cookie 辅助函数（替代 eval，避免 CSP unsafe-eval）
window.setCookie = function (name, value, maxAge) {
    var c = name + '=' + encodeURIComponent(value) + ';path=/;max-age=' + maxAge + ';SameSite=Lax';
    document.cookie = c;
};
window.clearCookie = function (name) {
    document.cookie = name + '=;path=/;max-age=0';
};

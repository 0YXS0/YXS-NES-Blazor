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
    'Enter': 'START', 'NumpadEnter': 'START', 'ShiftRight': 'START',
    'ShiftLeft': 'SELECT', 'ShiftRight': 'SELECT'
};

// 当前生效的键位映射（初始为默认映射的副本，可通过 setKeyMap 动态替换）
let currentKeyMap = Object.assign({}, defaultKeyMap);

let currentFlags = 0;
let dotNetRef = null;

/// <summary>
/// 从 C# 端接收键位映射配置并更新运行时映射。
/// </summary>
/// <param name="keyMapJson">
/// JSON 字符串，格式：{ "UP": "ArrowUp", "DOWN": "ArrowDown", ... }
/// NES 按钮名 → KeyboardEvent.code 的正向映射。
/// </param>
window.setKeyMap = function (keyMapJson) {
    try {
        var map = JSON.parse(keyMapJson);
        // 反转为 KeyboardEvent.code → NES 按钮名（与 defaultKeyMap 格式一致）
        var newMap = {};
        for (var nesButton in map) {
            if (map.hasOwnProperty(nesButton)) {
                newMap[map[nesButton]] = nesButton;
            }
        }
        // 反转映射后，自动补充 Numpad 键位别名（物理上相同的按键，不同 code）
        if (newMap['Enter']) newMap['NumpadEnter'] = newMap['Enter'];
        if (newMap['ArrowUp']) newMap['Numpad8'] = 'UP';
        if (newMap['ArrowDown']) newMap['Numpad2'] = 'DOWN';
        if (newMap['ArrowLeft']) newMap['Numpad4'] = 'LEFT';
        if (newMap['ArrowRight']) newMap['Numpad6'] = 'RIGHT';

        currentKeyMap = newMap;
    } catch (e) {
        // 解析失败时回退到默认映射
        currentKeyMap = Object.assign({}, defaultKeyMap);
    }
};

window.initNesInput = function (dotNetObjectRef) {
    dotNetRef = dotNetObjectRef;

    // 键盘按下
    document.addEventListener('keydown', function (e) {
        // 如果焦点在按钮上，先移除焦点（防止 Enter/Space 触发按钮点击而非游戏输入）
        var active = document.activeElement;
        if (active && active.tagName === 'BUTTON') {
            active.blur();
        }

        // 如果焦点在输入框中，跳过游戏按键处理（允许正常文字输入）
        if (active && (active.tagName === 'INPUT' || active.tagName === 'TEXTAREA' || active.tagName === 'SELECT' || active.isContentEditable)) {
            return;
        }

        const key = e.code;

        // 游戏按键映射
        const btn = currentKeyMap[key];
        if (btn && NES_BUTTONS[btn]) {
            currentFlags |= NES_BUTTONS[btn];
            // ★ 用户手势上下文内恢复 AudioContext（移动端关键）
            if (window.tryResumeAudioSync) window.tryResumeAudioSync();
            e.preventDefault();
        }

        // 阻止方向键和空格的默认行为
        if (['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Numpad8', 'Numpad2', 'Numpad4', 'Numpad6', 'Space', 'Enter', 'NumpadEnter', 'Tab'].includes(key)) {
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
        const btn = currentKeyMap[key];
        if (btn && NES_BUTTONS[btn]) {
            currentFlags &= ~NES_BUTTONS[btn];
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
            if (gp.axes[0] < -0.5) currentFlags |= NES_BUTTONS.LEFT;
            else if (gp.axes[0] > 0.5) currentFlags |= NES_BUTTONS.RIGHT;
            else { currentFlags &= ~NES_BUTTONS.LEFT; currentFlags &= ~NES_BUTTONS.RIGHT; }
            if (gp.axes[1] < -0.5) currentFlags |= NES_BUTTONS.UP;
            else if (gp.axes[1] > 0.5) currentFlags |= NES_BUTTONS.DOWN;
            else { currentFlags &= ~NES_BUTTONS.UP; currentFlags &= ~NES_BUTTONS.DOWN; }
            // Face buttons
            if (gp.buttons[0] && gp.buttons[0].pressed) currentFlags |= NES_BUTTONS.A; else currentFlags &= ~NES_BUTTONS.A;
            if (gp.buttons[1] && gp.buttons[1].pressed) currentFlags |= NES_BUTTONS.B; else currentFlags &= ~NES_BUTTONS.B;
            if (gp.buttons[8] && gp.buttons[8].pressed) currentFlags |= NES_BUTTONS.SELECT; else currentFlags &= ~NES_BUTTONS.SELECT;
            if (gp.buttons[9] && gp.buttons[9].pressed) currentFlags |= NES_BUTTONS.START; else currentFlags &= ~NES_BUTTONS.START;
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
    return currentFlags;
};

// 输入推送循环：状态变化立即发送，并以 20Hz 心跳重发完整状态。
// 心跳保证长按不会被误判为输入失效，同时限制 SignalR 消息频率。
let inputPushRunning = false;
window.startInputPush = function () {
    if (inputPushRunning) return;
    inputPushRunning = true;
    let lastFlags = 0;
    let lastSentAt = 0;
    function push() {
        if (!inputPushRunning) return;
        const now = performance.now();
        if ((currentFlags !== lastFlags || now - lastSentAt >= 50) && dotNetRef) {
            // fire-and-forget：不 await，避免在 rAF 循环中产生并发调用风暴
            dotNetRef.invokeMethodAsync('OnInputChange', currentFlags)
                .catch(function () {
                    // dotNetRef 可能在 Blazor 电路重连后过期，静默处理
                });
            lastFlags = currentFlags;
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
//  currentFlags 由 startInputPush rAF 循环自动同步到服务端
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
        currentFlags |= NES_BUTTONS[nesBtn];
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

        currentFlags &= ~NES_BUTTONS[info.nesButton];
        info.element.classList.remove('pressed');
        activePointers.delete(e.pointerId);
        e.preventDefault();
    }, { signal: sig });

    // pointercancel — 系统中断（来电、通知下拉、手势冲突）
    document.addEventListener('pointercancel', function (e) {
        var info = activePointers.get(e.pointerId);
        if (!info) return;

        currentFlags &= ~NES_BUTTONS[info.nesButton];
        info.element.classList.remove('pressed');
        activePointers.delete(e.pointerId);
    }, { signal: sig });

    // lostpointercapture — 安全网（元素移除、浏览器强制释放）
    document.addEventListener('lostpointercapture', function (e) {
        var info = activePointers.get(e.pointerId);
        if (!info) return;

        currentFlags &= ~NES_BUTTONS[info.nesButton];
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

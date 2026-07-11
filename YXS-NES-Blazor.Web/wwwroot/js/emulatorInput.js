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
        const btn = defaultKeyMap[key];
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

// 输入推送循环：通过 requestAnimationFrame 以 ~60fps 将输入标志推送到 .NET
let inputPushRunning = false;
window.startInputPush = function () {
    if (inputPushRunning) return;
    inputPushRunning = true;
    let lastFlags = 0;
    function push() {
        if (!inputPushRunning) return;
        if (currentFlags !== lastFlags && dotNetRef) {
            // fire-and-forget：不 await，避免在 rAF 循环中产生并发调用风暴
            dotNetRef.invokeMethodAsync('OnInputChange', currentFlags)
                .catch(function () {
                    // dotNetRef 可能在 Blazor 电路重连后过期，静默处理
                });
            lastFlags = currentFlags;
        }
        requestAnimationFrame(push);
    }
    requestAnimationFrame(push);
};

window.stopInputPush = function () {
    inputPushRunning = false;
};

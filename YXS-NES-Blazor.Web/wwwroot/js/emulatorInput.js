// emulatorInput.js — 键盘事件捕获 + Gamepad API 轮询
// 将用户输入转换为 NES 按钮标志

const NES_BUTTONS = {
    UP: 1, DOWN: 2, LEFT: 4, RIGHT: 8,
    A: 16, B: 32, SELECT: 64, START: 128,
    MIC: 256
};

// 默认键位映射
const defaultKeyMap = {
    'ArrowUp': 'UP', 'KeyW': 'UP',
    'ArrowDown': 'DOWN', 'KeyS': 'DOWN',
    'ArrowLeft': 'LEFT', 'KeyA': 'LEFT',
    'ArrowRight': 'RIGHT', 'KeyD': 'RIGHT',
    'KeyK': 'A', 'KeyX': 'A',
    'KeyJ': 'B', 'KeyZ': 'B',
    'Enter': 'START', 'ShiftRight': 'START',
    'ShiftLeft': 'SELECT', 'ShiftRight': 'SELECT'
};

// 快捷键映射 (不产生输入标志，而是触发页面功能)
const shortcutKeys = {
    'Space': 'Space',       // 开始/暂停
    'F5': 'F5',            // 存档
    'F6': 'F6',            // 软复位
    'F7': 'F7',            // 读档
    'F1': 'F1',            // 快捷键参考
    'F11': 'F11',          // 全屏
    'F12': 'F12',          // 截图
    'Tab': 'Tab',          // 快进
    'Escape': 'Escape',    // 关闭弹窗
    'Digit0': '0', 'Digit1': '1', 'Digit2': '2', 'Digit3': '3', 'Digit4': '4',
    'Digit5': '5', 'Digit6': '6', 'Digit7': '7', 'Digit8': '8', 'Digit9': '9'
};

let currentFlags = 0;
let dotNetRef = null;

window.initNesInput = function (dotNetObjectRef) {
    dotNetRef = dotNetObjectRef;

    // 键盘按下
    document.addEventListener('keydown', function (e) {
        // 如果焦点在输入框中，跳过游戏按键处理（允许正常文字输入）
        var active = document.activeElement;
        if (active && (active.tagName === 'INPUT' || active.tagName === 'TEXTAREA' || active.tagName === 'SELECT' || active.isContentEditable)) {
            return;
        }

        const key = e.code;

        // 先检查是否是快捷键
        if (shortcutKeys[key]) {
            e.preventDefault();
            if (dotNetRef) {
                dotNetRef.invokeMethodAsync('OnKeyDown', shortcutKeys[key])
                    .catch(function () { /* 静默处理过期引用 */ });
            }
            // Tab/F1/F5/F6/F7/F11/F12 不作为游戏输入
            // 注：Space 从排除列表中移除——它既触发暂停又作为 SELECT 按键
            if (['F1', 'F5', 'F6', 'F7', 'F11', 'F12', 'Tab', 'Escape'].includes(key)) {
                return;
            }
        }

        // 游戏按键映射
        const btn = defaultKeyMap[key];
        if (btn && NES_BUTTONS[btn]) {
            currentFlags |= NES_BUTTONS[btn];
            e.preventDefault();
        }

        // 阻止方向键和空格的默认行为
        if (['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Space'].includes(key)) {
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

        // Tab 释放时恢复速度
        if (key === 'Tab' && dotNetRef) {
            // 速度恢复由页面端处理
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

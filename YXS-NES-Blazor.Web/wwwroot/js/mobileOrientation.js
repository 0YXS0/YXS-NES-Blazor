// mobileOrientation.js — 屏幕方向检测与旋转事件转发
// 用于移动端 Blazor 组件中实时响应竖屏/横屏切换

/**
 * 获取当前屏幕方向
 * @returns {"portrait"|"landscape"}
 */
window.getOrientation = function () {
    return window.innerWidth > window.innerHeight ? 'landscape' : 'portrait';
};

/**
 * 监听屏幕方向变化，通过 invokeMethodAsync 回调 .NET 实例
 * @param {DotNetObjectReference} dotNetRef — 要调用的 .NET 对象引用
 * @param {string} methodName — .NET 对象上的方法名（默认为 "OnOrientationChanged"）
 */
window.listenOrientationChange = function (dotNetRef, methodName) {
    methodName = methodName || 'OnOrientationChanged';

    var orientationHandler = null;

    // 防抖处理：200ms 内多次触发只执行一次
    var debounceTimer = null;
    function debouncedHandler() {
        clearTimeout(debounceTimer);
        debounceTimer = setTimeout(function () {
            var orientation = window.innerWidth > window.innerHeight ? 'landscape' : 'portrait';
            dotNetRef.invokeMethodAsync(methodName, orientation);
        }, 200);
    }

    // screen.orientation API（首选，精确检测旋转事件）
    if (window.screen && window.screen.orientation) {
        orientationHandler = function () {
            // 小延迟等待布局稳定后再检测
            setTimeout(debouncedHandler, 150);
        };
        window.screen.orientation.addEventListener('change', orientationHandler);
    }

    // resize 兜底（screen.orientation 不可用时）
    window.addEventListener('resize', debouncedHandler);

    // 保存清理函数引用
    if (!window._orientationCleanups) window._orientationCleanups = [];
    window._orientationCleanups.push(function () {
        window.removeEventListener('resize', debouncedHandler);
        if (window.screen && window.screen.orientation && orientationHandler) {
            window.screen.orientation.removeEventListener('change', orientationHandler);
        }
    });
};

/**
 * 停止所有方向监听（在 Blazor 组件 dispose 时调用）
 */
window.stopOrientationListener = function () {
    if (window._orientationCleanups) {
        window._orientationCleanups.forEach(function (fn) { fn(); });
        window._orientationCleanups = [];
    }
};

/**
 * 检测是否为移动端设备（触屏能力 + UA 双重判断，不依赖窗口宽度）
 * @returns {boolean}
 */
window.isMobileDevice = function () {
    // 触屏检测 — 移动端最本质的特征
    if (navigator.maxTouchPoints > 0) return true;
    // UA 检测 — 桌面模式平板等边缘场景
    var ua = navigator.userAgent || '';
    return /Mobi|Android|iPhone|iPad|iPod/i.test(ua);
};

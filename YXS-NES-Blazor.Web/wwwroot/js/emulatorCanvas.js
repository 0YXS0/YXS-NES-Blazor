// emulatorCanvas.js — Canvas 2D 渲染模块
// 将 RGBA 像素数据渲染到 Canvas 元素

window.renderNesFrame = (function () {
    var cachedImageData = null;
    var cachedWidth = 0, cachedHeight = 0;

    return function (canvasId, pixelData, width, height) {
        const canvas = document.getElementById(canvasId);
        if (!canvas) return;

        const ctx = canvas.getContext('2d');

        // 仅在尺寸变化时重新分配 ImageData（消除每帧 229KB 的 GC 压力）
        if (width !== cachedWidth || height !== cachedHeight) {
            cachedImageData = ctx.createImageData(width, height);
            cachedWidth = width;
            cachedHeight = height;
        }

        // pixelData 是 Blazor JS Interop 反序列化后的 Uint8Array，可直接传入 set()
        cachedImageData.data.set(pixelData);
        ctx.putImageData(cachedImageData, 0, 0);
    };
})();

// 联机模式直接解码 SignalR 二进制 JPEG，避免通过 Blazor Circuit 传输 RGBA 原始帧。
window.renderNesJpeg = async function (canvasId, jpegData) {
    const canvas = document.getElementById(canvasId);
    if (!canvas || !jpegData) return;
    const blob = new Blob([jpegData], { type: 'image/jpeg' });
    const bitmap = await createImageBitmap(blob);
    try {
        const ctx = canvas.getContext('2d');
        ctx.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    } finally {
        bitmap.close();
    }
};

// 将 Canvas 缩放到适应父容器（保持原始宽高比，不超出容器边界）
// 同时启动 ResizeObserver 监听容器大小变化，自动重新适配
window.fitCanvasToContainer = function (canvasId, containerSelector) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;

    const container = canvas.closest(containerSelector);
    if (!container) return;

    function doFit() {
        const cw = container.clientWidth;
        const ch = container.clientHeight;
        if (cw <= 0 || ch <= 0) return;

        // canvas 原始像素尺寸（可见区域 256×224）
        const pw = canvas.width;
        const ph = canvas.height;

        // CRT 电视框占位（::before inset 8px + border 3px ≈ 11px/边）预留余量
        const inset = 24; // 上下左右各 12px

        // 计算不超出容器可见区域的最大缩放比例
        const availW = cw - inset;
        const availH = ch - inset;
        const scale = Math.min(availW / pw, availH / ph);
        const dw = Math.floor(pw * scale);
        const dh = Math.floor(ph * scale);

        // ★ 防止 ResizeObserver 反馈循环：动画过渡期间容器尺寸被 canvas 尺寸反作用
        //    新旧尺寸差 &lt; 2px 时跳过更新（避免"不断缩小"的连续重计算）
        const curW = parseInt(canvas.style.width) || 0;
        const curH = parseInt(canvas.style.height) || 0;
        if (Math.abs(curW - dw) < 2 && Math.abs(curH - dh) < 2) return;

        canvas.style.width = dw + 'px';
        canvas.style.height = dh + 'px';
        canvas.style.visibility = 'visible';
    }

    doFit();

    // 启动 ResizeObserver 自动响应容器大小变化（100ms 去抖防止移动端虚拟键盘/地址栏频繁触发）
    if (window._fitObserver) window._fitObserver.disconnect();
    var fitDebounceTimer = null;
    window._fitObserver = new ResizeObserver(function () {
        if (fitDebounceTimer) clearTimeout(fitDebounceTimer);
        fitDebounceTimer = setTimeout(doFit, 100);
    });
    window._fitObserver.observe(container);
};

// 停止适应模式的 ResizeObserver
window.stopFitObserver = function () {
    if (window._fitObserver) {
        window._fitObserver.disconnect();
        window._fitObserver = null;
    }
};

// 从 RGBA Uint8Array 渲染缩略图到 canvas
window.renderSaveThumbnail = function (canvasRef, pixelData, w, h) {
    const canvas = canvasRef;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    const imgData = ctx.createImageData(w, h);
    imgData.data.set(pixelData.slice(0, imgData.data.length));
    ctx.putImageData(imgData, 0, 0);
};

// 将 RGBA 帧数据渲染到临时 Canvas 并触发 PNG 下载
window.downloadScreenshot = function (pixelData, width, height) {
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext('2d');
    const imageData = ctx.createImageData(width, height);
    imageData.data.set(pixelData);
    ctx.putImageData(imageData, 0, 0);

    canvas.toBlob(function (blob) {
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'nes-screenshot-' + new Date().toISOString().slice(0, 19).replace(/:/g, '-') + '.png';
        a.click();
        URL.revokeObjectURL(url);
    }, 'image/png');
};

window.downloadCanvasScreenshot = function (canvasId) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;
    canvas.toBlob(function (blob) {
        if (!blob) return;
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'nes-screenshot-' + new Date().toISOString().slice(0, 19).replace(/:/g, '-') + '.png';
        a.click();
        URL.revokeObjectURL(url);
    }, 'image/png');
};

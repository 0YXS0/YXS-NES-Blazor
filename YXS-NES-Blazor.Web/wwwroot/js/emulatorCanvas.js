// emulatorCanvas.js — Canvas 2D 渲染模块
// 将 RGBA 像素数据渲染到 Canvas 元素

window.renderNesFrame = function (canvasId, pixelData, width, height) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;

    const ctx = canvas.getContext('2d');
    const imageData = ctx.createImageData(width, height);

    // pixelData 是 Blazor JS Interop 反序列化后的 Uint8Array，可直接传入 set()
    imageData.data.set(pixelData);
    ctx.putImageData(imageData, 0, 0);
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

        canvas.style.width = dw + 'px';
        canvas.style.height = dh + 'px';
        canvas.style.visibility = 'visible';
    }

    doFit();

    // 启动 ResizeObserver 自动响应容器大小变化
    if (window._fitObserver) window._fitObserver.disconnect();
    window._fitObserver = new ResizeObserver(function () {
        doFit();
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

// 从 base64 RGBA 数据渲染缩略图到 canvas
window.renderSaveThumbnail = function (canvasRef, base64Rgba, w, h) {
    const canvas = canvasRef;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    const imgData = ctx.createImageData(w, h);
    const bytes = atob(base64Rgba);
    for (let i = 0; i < bytes.length && i < imgData.data.length; i++) {
        imgData.data[i] = bytes.charCodeAt(i);
    }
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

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

// NES 64 色调色板（RGBA 256 字节），与 NESPalette.cs 完全一致。
// PPU 6 位调色板索引（0-63）通过此表映射为 RGBA 像素值。
var NES_PALETTE = new Uint8Array([
    0x66, 0x66, 0x66, 0xFF, 0x00, 0x2A, 0x88, 0xFF, 0x14, 0x12, 0xA0, 0xFF, 0x3B, 0x00, 0xA4, 0xFF,
    0x5C, 0x00, 0x7E, 0xFF, 0x6E, 0x00, 0x40, 0xFF, 0x6C, 0x06, 0x00, 0xFF, 0x56, 0x1D, 0x00, 0xFF,
    0x33, 0x35, 0x00, 0xFF, 0x0B, 0x48, 0x00, 0xFF, 0x00, 0x52, 0x00, 0xFF, 0x00, 0x4F, 0x08, 0xFF,
    0x00, 0x40, 0x4D, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
    0xAD, 0xAD, 0xAD, 0xFF, 0x15, 0x5F, 0xD9, 0xFF, 0x42, 0x40, 0xFF, 0xFF, 0x75, 0x27, 0xFE, 0xFF,
    0xA0, 0x1A, 0xCC, 0xFF, 0xB7, 0x1E, 0x7B, 0xFF, 0xB5, 0x31, 0x20, 0xFF, 0x99, 0x4E, 0x00, 0xFF,
    0x6B, 0x6D, 0x00, 0xFF, 0x38, 0x87, 0x00, 0xFF, 0x0C, 0x93, 0x00, 0xFF, 0x00, 0x8F, 0x32, 0xFF,
    0x00, 0x7C, 0x8D, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
    0xFF, 0xFE, 0xFF, 0xFF, 0x64, 0xB0, 0xFF, 0xFF, 0x92, 0x90, 0xFF, 0xFF, 0xC6, 0x7B, 0xFF, 0xFF,
    0xF3, 0x6A, 0xFF, 0xFF, 0xFE, 0x6C, 0xCC, 0xFF, 0xFE, 0x81, 0x70, 0xFF, 0xEA, 0x9E, 0x22, 0xFF,
    0xBC, 0xBE, 0x00, 0xFF, 0x88, 0xD8, 0x00, 0xFF, 0x5C, 0xE4, 0x30, 0xFF, 0x45, 0xE0, 0x82, 0xFF,
    0x48, 0xCD, 0xDE, 0xFF, 0x4F, 0x4F, 0x4F, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
    0xFF, 0xFE, 0xFF, 0xFF, 0xC0, 0xDF, 0xFF, 0xFF, 0xD3, 0xD2, 0xFF, 0xFF, 0xE8, 0xC8, 0xFF, 0xFF,
    0xFB, 0xC2, 0xFF, 0xFF, 0xFE, 0xC4, 0xEA, 0xFF, 0xFE, 0xCC, 0xC5, 0xFF, 0xF7, 0xD8, 0xA5, 0xFF,
    0xE4, 0xE5, 0x94, 0xFF, 0xCB, 0xEF, 0x8B, 0xFF, 0xB7, 0xF5, 0x9B, 0xFF, 0xA9, 0xF3, 0xBF, 0xFF,
    0xA9, 0xEB, 0xF3, 0xFF, 0xB2, 0xB2, 0xB2, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF
]);

// RLE 帧解码渲染：标签 0x00=RAW(直接索引), 0x01=RLE16(2字节运行体展开)
// 解码后通过调色板查表生成 RGBA ImageData 并渲染到 Canvas。
window.renderNesRle = (function () {
    var FRAME_PIXELS = 57344; // 256 * 224
    var FRAME_WIDTH = 256;
    var FRAME_HEIGHT = 224;
    var cachedImageData = null;

    return function (canvasId, rleBytes) {
        var canvas = document.getElementById(canvasId);
        if (!canvas || !rleBytes) return;

        var ctx = canvas.getContext('2d');

        // 缓存 ImageData，避免每帧分配 229KB 内存
        if (!cachedImageData) {
            cachedImageData = ctx.createImageData(FRAME_WIDTH, FRAME_HEIGHT);
        }

        var data = cachedImageData.data;
        var tag = rleBytes[0];
        var src, i, ci, pi, di;

        if (tag === 0x00) {
            // RAW 模式：字节 1..57344 为调色板索引，直接查表
            src = rleBytes.subarray(1, 1 + FRAME_PIXELS);
            for (i = 0; i < FRAME_PIXELS; i++) {
                ci = src[i];
                pi = ci << 2;
                di = i << 2;
                data[di]     = NES_PALETTE[pi];
                data[di + 1] = NES_PALETTE[pi + 1];
                data[di + 2] = NES_PALETTE[pi + 2];
                data[di + 3] = 0xFF;
            }
        } else if (tag === 0x01) {
            // RLE16 模式：解码 2 字节运行体
            var offset = 1;
            var pixelPos = 0;
            var rleLen = rleBytes.length;
            var value, color, length, r, g, b, end, j;

            while (offset + 1 < rleLen && pixelPos < FRAME_PIXELS) {
                value = (rleBytes[offset] << 8) | rleBytes[offset + 1];
                color = value >>> 10;
                length = (value & 0x3FF) + 1;
                offset += 2;

                pi = color << 2;
                r = NES_PALETTE[pi];
                g = NES_PALETTE[pi + 1];
                b = NES_PALETTE[pi + 2];

                di = pixelPos << 2;
                end = Math.min(length, FRAME_PIXELS - pixelPos);
                for (j = 0; j < end; j++) {
                    data[di]     = r;
                    data[di + 1] = g;
                    data[di + 2] = b;
                    data[di + 3] = 0xFF;
                    di += 4;
                }
                pixelPos += end;
            }
        }

        ctx.putImageData(cachedImageData, 0, 0);
    };
})();

// 单机路径：一次 JS 互操作同时完成画面渲染与音频入队。
// 原先每帧先 renderNesRle 再 pushAudioData 两次往返，高 RTT 下会把有效帧率压到
// "3 / (2 × RTT)"，合并后恢复为每帧一次往返。
window.renderNesRleWithAudio = function (canvasId, rleBytes, audioBytes) {
    window.renderNesRle(canvasId, rleBytes);
    if (audioBytes && audioBytes.length > 0 && window.pushAudioData) {
        window.pushAudioData(audioBytes);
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

// 从 Canvas 获取 RGBA 像素数据（联机存档缩略图用）
window.getCanvasRgba = function (canvasId) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return null;
    const ctx = canvas.getContext("2d");
    if (!ctx) return null;
    const imageData = ctx.getImageData(0, 0, 256, 224);
    return new Uint8Array(imageData.data.buffer);
};

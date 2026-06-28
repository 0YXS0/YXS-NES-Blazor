// emulatorCanvas.js — Canvas 2D 渲染模块
// 将 RGBA 像素数据渲染到 Canvas 元素

window.renderNesFrame = function (canvasId, pixelData, width, height) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;

    const ctx = canvas.getContext('2d');
    const imageData = ctx.createImageData(width, height);

    // pixelData 是 RGBA byte[], 长度 = width * height * 4
    imageData.data.set(new Uint8ClampedArray(pixelData));
    ctx.putImageData(imageData, 0, 0);
};

// 将 RGBA 帧数据渲染到临时 Canvas 并触发 PNG 下载
window.downloadScreenshot = function (pixelData, width, height) {
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext('2d');
    const imageData = ctx.createImageData(width, height);
    imageData.data.set(new Uint8ClampedArray(pixelData));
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

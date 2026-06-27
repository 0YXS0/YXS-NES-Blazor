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

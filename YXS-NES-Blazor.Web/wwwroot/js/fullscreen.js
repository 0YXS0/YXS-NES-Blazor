// fullscreen.js — Fullscreen API 封装

window.requestFullscreen = function (elementId) {
    const el = document.getElementById(elementId);
    if (el && el.requestFullscreen) {
        el.requestFullscreen().catch(e => console.log('Fullscreen failed:', e));
    }
};

window.exitFullscreen = function () {
    if (document.fullscreenElement) {
        document.exitFullscreen();
    }
};

window.isFullscreen = function () {
    return !!document.fullscreenElement;
};

window.toggleFullscreen = function (elementId) {
    if (document.fullscreenElement) {
        document.exitFullscreen();
    } else {
        window.requestFullscreen(elementId);
    }
};

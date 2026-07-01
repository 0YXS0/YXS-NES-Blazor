// emulatorAudio.js — Web Audio API 模块
// 通过 AudioWorklet 播放 PCM 音频采样

let audioCtx = null;
let audioWorkletReady = false;

window.initAudio = async function (sampleRate) {
    if (audioCtx) {
        await audioCtx.close();
    }

    audioCtx = new (window.AudioContext || window.webkitAudioContext)({
        sampleRate: sampleRate || 48000
    });

    const bufferSize = 2048;
    const scriptNode = audioCtx.createScriptProcessor(bufferSize, 0, 1);
    scriptNode.onaudioprocess = function (e) {
        const output = e.outputBuffer.getChannelData(0);
        const available = window._audioBuffer ? window._audioBuffer.length : 0;

        if (available >= bufferSize) {
            // 缓冲区充足，取出一整块播放
            const samples = new Float32Array(window._audioBuffer.splice(0, bufferSize));
            for (let i = 0; i < bufferSize; i++) {
                output[i] = (samples[i] - 128) / 128.0;
            }
        } else if (available > 0) {
            // 缓冲区不足但有所剩余——输出已有的部分，剩余填充静音
            const samples = new Float32Array(window._audioBuffer.splice(0, available));
            for (let i = 0; i < available; i++) {
                output[i] = (samples[i] - 128) / 128.0;
            }
            // 剩余部分保持 0（静音），无需额外处理
        }
        // else: 缓冲区完全为空 → 输出全部静音（默认行为）
    };
    scriptNode.connect(audioCtx.destination);
    audioWorkletReady = true;
    window._audioBuffer = [];

    // 尝试自动恢复（部分浏览器允许非用户手势创建但需显式 resume）
    if (audioCtx.state === 'suspended') {
        try { await audioCtx.resume(); } catch(e) {}
    }
};

window.pushAudioData = function (pcmBytes) {
    if (!window._audioBuffer) window._audioBuffer = [];

    // 限制缓冲区上限（~85ms @ 48000Hz），超出部分丢弃最旧数据以防止音频延迟累积
    const MAX_BUFFER_SIZE = 4096;
    if (window._audioBuffer.length + pcmBytes.length > MAX_BUFFER_SIZE) {
        var excess = window._audioBuffer.length + pcmBytes.length - MAX_BUFFER_SIZE;
        if (excess < window._audioBuffer.length) {
            window._audioBuffer.splice(0, excess);
        } else {
            window._audioBuffer.length = 0;
        }
    }

    // 批量写入（避免逐元素 push 的性能开销）
    if (pcmBytes.length > 512) {
        window._audioBuffer.push(...pcmBytes);
    } else {
        for (let i = 0; i < pcmBytes.length; i++) {
            window._audioBuffer.push(pcmBytes[i]);
        }
    }
};

window.resumeAudio = async function () {
    if (audioCtx && audioCtx.state === 'suspended') {
        // 丢弃暂停期间累积的旧音频数据（这些数据对应的画面早已播放完毕）
        window._audioBuffer = [];
        await audioCtx.resume();
        console.log('AudioContext resumed:', audioCtx.state);
    }
};

window.closeAudio = function () {
    if (audioCtx) { audioCtx.close(); audioCtx = null; }
    window._audioBuffer = [];
};

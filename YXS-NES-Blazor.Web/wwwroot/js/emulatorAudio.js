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
        if (window._audioBuffer && window._audioBuffer.length >= bufferSize) {
            const samples = new Float32Array(window._audioBuffer.splice(0, bufferSize));
            for (let i = 0; i < bufferSize && i < samples.length; i++) {
                output[i] = (samples[i] - 128) / 128.0;
            }
        }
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
        await audioCtx.resume();
        console.log('AudioContext resumed:', audioCtx.state);
    }
};

window.closeAudio = function () {
    if (audioCtx) { audioCtx.close(); audioCtx = null; }
    window._audioBuffer = [];
};

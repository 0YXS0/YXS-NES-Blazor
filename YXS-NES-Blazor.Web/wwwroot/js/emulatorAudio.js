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

    // 创建 ScriptProcessorNode 作为简化的音频输出 (AudioWorklet 更优但需要独立文件)
    // 此处使用 ScriptProcessorNode 作为初始实现
    const bufferSize = 2048;
    const scriptNode = audioCtx.createScriptProcessor(bufferSize, 0, 1);
    scriptNode.onaudioprocess = function (e) {
        const output = e.outputBuffer.getChannelData(0);
        // 从全局缓冲区读取数据
        if (window._audioBuffer && window._audioBuffer.length >= bufferSize) {
            const samples = new Float32Array(window._audioBuffer.splice(0, bufferSize));
            for (let i = 0; i < bufferSize && i < samples.length; i++) {
                output[i] = (samples[i] - 128) / 128.0; // 8-bit unsigned → float
            }
        }
    };
    scriptNode.connect(audioCtx.destination);
    audioWorkletReady = true;

    // 音频缓冲区
    window._audioBuffer = [];
};

window.pushAudioData = function (pcmBytes) {
    if (!window._audioBuffer) window._audioBuffer = [];
    // 合并新数据到缓冲区
    for (let i = 0; i < pcmBytes.length; i++) {
        window._audioBuffer.push(pcmBytes[i]);
    }
};

window.resumeAudio = function () {
    if (audioCtx && audioCtx.state === 'suspended') audioCtx.resume();
};

window.closeAudio = function () {
    if (audioCtx) { audioCtx.close(); audioCtx = null; }
    window._audioBuffer = [];
};

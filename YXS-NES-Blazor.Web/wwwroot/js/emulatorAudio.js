// emulatorAudio.js — Web Audio API 模块
// 使用 AudioWorklet（独立高优先级线程）播放 PCM 音频采样
//   desktop: AudioWorklet 完全脱离主线程
//   mobile: 同上，但 resume 必须在用户手势内同步调用（见 tryResumeAudioSync）

let audioCtx = null;
let workletNode = null;
let scriptNode = null;  // AudioWorklet 不可用时的降级
let gainNode = null;    // 音量控制 GainNode（所有路径共用）

// 主音量浏览器持久化：页面切换/刷新后恢复，避免回到 100%
const VOLUME_STORAGE_KEY = 'nes_master_volume';

function readSavedVolume() {
    try {
        const raw = window.localStorage.getItem(VOLUME_STORAGE_KEY);
        if (raw === null) return 100;
        const value = parseInt(raw, 10);
        return Number.isFinite(value) ? Math.max(0, Math.min(100, value)) : 100;
    } catch (e) {
        return 100;
    }
}

function writeSavedVolume(volume) {
    try { window.localStorage.setItem(VOLUME_STORAGE_KEY, String(volume)); } catch (e) { }
}

window.initAudio = async function (sampleRate) {
    if (audioCtx) {
        await audioCtx.close();
    }

    // ★ sampleRate 选项在某些移动浏览器上不支持 → 静默回退
    try {
        audioCtx = new (window.AudioContext || window.webkitAudioContext)({
            sampleRate: sampleRate || 48000
        });
    } catch (e) {
        console.warn('AudioContext with sampleRate failed, using default:', e.message);
        audioCtx = new (window.AudioContext || window.webkitAudioContext)();
    }

    // ★ 创建 GainNode 用于音量控制，连接至 destination
    gainNode = audioCtx.createGain();
    gainNode.gain.value = readSavedVolume() / 100.0;
    gainNode.connect(audioCtx.destination);

    // ★ AudioWorklet 优先 → 不支持时降级 createScriptProcessor
    if (audioCtx.audioWorklet) {
        try {
            await audioCtx.audioWorklet.addModule('/js/nes-audio-processor.js');
            workletNode = new AudioWorkletNode(audioCtx, 'nes-audio-processor');
            workletNode.connect(gainNode);
            console.log('Audio: AudioWorklet 已激活');
            return;
        } catch (e) {
            console.warn('AudioWorklet 加载失败，降级到 ScriptProcessor:', e.message);
        }
    }

    // === 降级: createScriptProcessor（已弃用但兼容旧设备） ===
    const bufferSize = 2048;
    scriptNode = audioCtx.createScriptProcessor(bufferSize, 0, 1);
    window._audioBuffer = [];
    scriptNode.onaudioprocess = function (e) {
        const output = e.outputBuffer.getChannelData(0);
        const available = window._audioBuffer ? window._audioBuffer.length : 0;
        if (available >= bufferSize) {
            const samples = new Float32Array(window._audioBuffer.splice(0, bufferSize));
            for (let i = 0; i < bufferSize; i++) {
                output[i] = (samples[i] - 128) / 128.0;
            }
        } else if (available > 0) {
            const samples = new Float32Array(window._audioBuffer.splice(0, available));
            for (let i = 0; i < available; i++) {
                output[i] = (samples[i] - 128) / 128.0;
            }
        }
    };
    scriptNode.connect(gainNode);
    console.log('Audio: createScriptProcessor（降级模式）');
};

/// <summary>
/// ★ 移动端关键：在用户手势事件（touch/keydown）中同步调用，
///    确保 AudioContext.resume() 在浏览器手势上下文中执行。
///    桌面端 browser 策略宽松，此调用同样安全（已 suspended 才 resume）。
/// </summary>
window.tryResumeAudioSync = function () {
    if (audioCtx && audioCtx.state === 'suspended') {
        audioCtx.resume().catch(function (e) {
            console.warn('AudioContext resume failed:', e.message);
        });
    }
};

window.setAudioVolume = function (volume) {
    // volume: 0-100, 映射到 gain 0.0-1.0，并持久化到 localStorage
    var clamped = Math.max(0, Math.min(100, Math.round(Number(volume) || 0)));
    if (gainNode) {
        gainNode.gain.value = clamped / 100.0;
    }
    writeSavedVolume(clamped);
};

// 读取当前主音量（0-100），供 C# 页面初始化时同步滑块
window.getAudioVolume = function () {
    if (gainNode) return Math.round(gainNode.gain.value * 100);
    return readSavedVolume();
};

window.pushAudioData = function (pcmBytes) {
    if (workletNode) {
        // AudioWorklet 路径：异步零主线程开销
        workletNode.port.postMessage({ type: 'push', data: pcmBytes });
    } else if (window._audioBuffer) {
        // ScriptProcessor 降级路径
        var buf = window._audioBuffer;
        var maxSize = 4096;
        if (buf.length + pcmBytes.length > maxSize) {
            var excess = buf.length + pcmBytes.length - maxSize;
            if (excess < buf.length) buf.splice(0, excess);
            else buf.length = 0;
        }
        if (pcmBytes.length > 512) {
            buf.push.apply(buf, Array.from(pcmBytes));
        } else {
            for (var i = 0; i < pcmBytes.length; i++) buf.push(pcmBytes[i]);
        }
    }
};

window.resumeAudio = async function () {
    if (audioCtx && audioCtx.state === 'suspended') {
        // 丢弃暂停期间累积的旧音频数据
        if (workletNode) workletNode.port.postMessage({ type: 'clear' });
        if (window._audioBuffer) window._audioBuffer = [];
        await audioCtx.resume();
        console.log('AudioContext resumed:', audioCtx.state);
    }
};

window.closeAudio = function () {
    if (workletNode) { workletNode.disconnect(); workletNode = null; }
    if (scriptNode) { scriptNode.disconnect(); scriptNode = null; }
    if (gainNode) { gainNode.disconnect(); gainNode = null; }
    if (audioCtx) { audioCtx.close(); audioCtx = null; }
    window._audioBuffer = null;
};

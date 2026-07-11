// nes-audio-processor.js — AudioWorklet 处理器（独立线程）
// 替代已弃用的 createScriptProcessor，音频处理完全脱离浏览器主线程

class NesAudioProcessor extends AudioWorkletProcessor {
    constructor() {
        super();
        // 环形缓冲区：8-bit PCM 采样（~170ms @ 48000Hz）
        this.buffer = new Uint8Array(8192);
        this.readIdx = 0;
        this.writeIdx = 0;
        this.available = 0;

        this.port.onmessage = (e) => {
            const msg = e.data;
            if (msg.type === 'push' && msg.data) {
                const data = msg.data;
                for (let i = 0; i < data.length; i++) {
                    if (this.available >= this.buffer.length) {
                        // 缓冲区满 → 丢弃最旧采样（防止音频延迟累积）
                        this.readIdx = (this.readIdx + 1) % this.buffer.length;
                        this.available--;
                    }
                    this.buffer[this.writeIdx] = data[i];
                    this.writeIdx = (this.writeIdx + 1) % this.buffer.length;
                    this.available++;
                }
            } else if (msg.type === 'clear') {
                // 清空缓冲区（暂停恢复时调用，丢弃过期音频）
                this.readIdx = 0;
                this.writeIdx = 0;
                this.available = 0;
            }
        };
    }

    process(inputs, outputs) {
        const output = outputs[0];
        if (!output || !output[0]) return true;

        const channel = output[0];
        const frameCount = channel.length;

        for (let i = 0; i < frameCount; i++) {
            if (this.available > 0) {
                // 8-bit unsigned (0-255) → Float32 (-1.0 to 1.0)
                channel[i] = (this.buffer[this.readIdx] - 128) / 128.0;
                this.readIdx = (this.readIdx + 1) % this.buffer.length;
                this.available--;
            } else {
                channel[i] = 0; // 缓冲区欠载 → 静音
            }
        }

        return true; // 保持处理器活跃
    }
}

registerProcessor('nes-audio-processor', NesAudioProcessor);

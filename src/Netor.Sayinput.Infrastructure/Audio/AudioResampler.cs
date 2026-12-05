namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 流式线性重采样到 16 kHz。
/// <para>
/// 关键点：WASAPI 每 20 ms 交一个包，如果把每个包都当成独立一段从位置 0 重算（旧实现如此），
/// 包边界处的采样点会被重复计入，累积起来就是采样率偏高、音高抖动；包末尾又拿不到下一包首点，
/// 只能用「原地保持」补齐，于是边界处出现台阶，听感是轻微咔哒。
/// </para>
/// <para>
/// 这里保留跨包的源采样缓冲与小数位置：只有拿到下一个源采样才输出插值结果，
/// 拿不到就留在缓冲里等下一包补齐。输出点数与理论值一致，边界连续。
/// </para>
/// </summary>
internal sealed class AudioResampler
{
    /// <summary>已消费前缀超过该长度时压缩缓冲，避免长时运行后无界增长。</summary>
    private const int CompactThreshold = 4096;

    private readonly List<float> _buffer = [];
    private readonly double _step;
    private int _readOffset;
    private double _position;

    public AudioResampler(int sourceRate, int targetRate)
    {
        SourceRate = sourceRate < 1 ? targetRate : sourceRate;
        TargetRate = targetRate < 1 ? SourceRate : targetRate;
        _step = SourceRate / (double)TargetRate;
    }

    public int SourceRate { get; }

    public int TargetRate { get; }

    public bool IsPassthrough => SourceRate == TargetRate;

    /// <summary>追加一块单声道源采样，把能确定的输出写入 <paramref name="target"/>。</summary>
    public void Append(List<float> target, ReadOnlySpan<float> mono)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (mono.IsEmpty)
        {
            return;
        }

        if (IsPassthrough)
        {
            foreach (var sample in mono)
            {
                target.Add(sample);
            }

            return;
        }

        _buffer.AddRange(mono);
        Drain(target);
    }

    /// <summary>
    /// 冲刷剩余采样。流结束时调用：末尾已经没有下一个点了，用最后一点补齐，
    /// 保证输出点数与「时长 × 目标采样率」一致，不会因为差半个点而丢掉尾部音节。
    /// </summary>
    public void Flush(List<float> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsPassthrough)
        {
            return;
        }

        var available = _buffer.Count - _readOffset;
        if (available <= 0)
        {
            return;
        }

        while (_position < available)
        {
            var index = (int)_position;
            var fraction = _position - index;
            var current = _buffer[_readOffset + index];
            // 末尾没有下一点时用当前点补齐，只影响最后不足一个源采样的区间。
            var next = index + 1 < available ? _buffer[_readOffset + index + 1] : current;
            target.Add((float)(current + ((next - current) * fraction)));
            _position += _step;
        }

        _readOffset += available;
        _position -= available;
        Reset();
    }

    /// <summary>清空跨包状态。切换设备或重新开流时调用，避免用旧音频残留插值。</summary>
    public void Reset()
    {
        _buffer.Clear();
        _readOffset = 0;
        _position = 0;
    }

    private void Drain(List<float> target)
    {
        var available = _buffer.Count - _readOffset;
        while (true)
        {
            var index = (int)_position;
            var fraction = _position - index;
            if (index >= available)
            {
                break;
            }

            // 需要下一个源采样才能插值；没有就先留着，等下一包补齐。
            if (fraction > 0 && index + 1 >= available)
            {
                break;
            }

            var current = _buffer[_readOffset + index];
            var next = index + 1 < available ? _buffer[_readOffset + index + 1] : current;
            target.Add((float)(current + ((next - current) * fraction)));
            _position += _step;
        }

        // 只丢弃「确定不再需要」的前缀：位置之前的点都不用，但要保留位置之后的点供插值。
        //
        // 上界必须是 available，不能直接用 (int)_position：
        // 步长非整数时（例如 44100 / 16000 = 2.75625），_position 每步累积小数，
        // 循环退出时它可能已经超过本包的实际可用点数（差一点就多出一个点）。
        // 旧写法把 _readOffset 推到 _buffer.Count 之外，压缩缓冲时
        // RemoveRange(0, _readOffset) 抛 ArgumentException，采集线程被杀、会话重建——
        // 用户听到的是每几秒断一次音频，转写与语音唤醒跟着断。
        // 夹到 available 后，多出的零头留在 _position 里等下一包补齐，相位不丢也不越界。
        var consumed = Math.Min((int)_position, available);
        if (consumed > 0)
        {
            _readOffset += consumed;
            _position -= consumed;
        }

        if (_readOffset > 0 && _readOffset >= CompactThreshold && _readOffset <= _buffer.Count)
        {
            _buffer.RemoveRange(0, _readOffset);
            _readOffset = 0;
        }
    }
}

/// <summary>一次性重采样：给回放这类「整段已在内存」的场景用，末尾自动冲刷。</summary>
internal static class AudioResamplerOneShot
{
    public static float[] ResampleMono(this ReadOnlySpan<float> source, int sourceRate, int targetRate)
    {
        var target = new List<float>((source.Length * targetRate / Math.Max(sourceRate, 1)) + 2);
        var resampler = new AudioResampler(sourceRate, targetRate);
        resampler.Append(target, source);
        resampler.Flush(target);
        return [.. target];
    }
}

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>线性重采样到 16 kHz。只服务采集线程。</summary>
internal static class AudioResampler
{
    public static void AppendMono(List<float> target, ReadOnlySpan<float> mono, int sourceRate, int targetRate)
    {
        if (mono.IsEmpty)
        {
            return;
        }

        if (sourceRate == targetRate || sourceRate < 1 || targetRate < 1)
        {
            foreach (var sample in mono)
            {
                target.Add(sample);
            }

            return;
        }

        var position = 0.0;
        var step = sourceRate / (double)targetRate;
        var last = mono.Length - 1;
        while (position <= last)
        {
            var index = (int)position;
            var fraction = position - index;
            var next = index < last ? mono[index + 1] : mono[index];
            target.Add((float)(mono[index] + ((next - mono[index]) * fraction)));
            position += step;
        }
    }
}

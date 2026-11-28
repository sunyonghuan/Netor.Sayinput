using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// RMS 降级切句。不读取 onnx，不把模型文件存在写成已加载 Silero。
/// </summary>
[TestClass]
public sealed class RmsSpeechSegmenterTests
{
    [TestMethod]
    public void Create_WhenModelMissing_CutsSpeechByRms()
    {
        var logger = new ListLogger();
        using var segmenter = Create(logger, sileroModelPath: MissingModelPath());

        var during = Feed(segmenter, seconds: 0.5, amplitude: 0.2f);
        var emitted = Feed(segmenter, seconds: 1, amplitude: 0f);

        var segment = Assert.ContainsSingle(emitted);
        Assert.HasCount(0, during);
        Assert.AreEqual(0.5, segment.DurationSeconds, 1e-9);
        Assert.AreEqual(8_000, segment.Samples.Length);
        Assert.IsFalse(segmenter.HasSpeech);
        var warning = Assert.ContainsSingle(logger.Warnings);
        Assert.Contains("降级", warning);
        Assert.Contains("RMS", warning);
    }

    [TestMethod]
    public void Create_WhenPathBlank_LogsFallback()
    {
        var logger = new ListLogger();
        using var segmenter = Create(logger, sileroModelPath: "  ");

        Feed(segmenter, seconds: 0.3, amplitude: 0.2f);

        Assert.IsTrue(segmenter.HasSpeech);
        Assert.HasCount(1, logger.Warnings);
        Assert.HasCount(0, logger.Other);
    }

    [TestMethod]
    public void Create_WhenModelFileExists_LoadsSileroInsteadOfRms()
    {
        // 模型文件存在时必须走 Silero 分支，不得静默降级成 RMS。
        // 内容无效导致加载失败也算通过：只要抛出，并且没有输出 RMS 降级警告，就说明没走降级分支。
        var path = Path.GetTempFileName();
        var logger = new ListLogger();
        try
        {
            Assert.Throws<Exception>(() => Create(logger, sileroModelPath: path));
            Assert.HasCount(0, logger.Warnings);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Accept_WhenBlockRmsBelowSilence_DoesNotStartSpeech()
    {
        var logger = new ListLogger();
        using var segmenter = Create(logger, sileroModelPath: null, silenceRms: 0.25);

        Feed(segmenter, seconds: 1, amplitude: 0.125f);

        Assert.IsFalse(segmenter.HasSpeech);
        Assert.IsNull(segmenter.Flush(16_000));
    }

    [TestMethod]
    public void Accept_WhenBlockRmsEqualsSilence_StartsSpeech()
    {
        var logger = new ListLogger();
        using var segmenter = Create(
            logger,
            sileroModelPath: null,
            silenceRms: 0.25,
            minSpeechPeak: 0,
            minVoicedSeconds: 0);

        Feed(segmenter, seconds: 0.3, amplitude: 0.25f);

        Assert.IsTrue(segmenter.HasSpeech);
    }

    [TestMethod]
    public void Accept_WhenVadThresholdIsOne_StillCuts()
    {
        var logger = new ListLogger();
        using var segmenter = Create(logger, sileroModelPath: null, vadThreshold: 1);

        Feed(segmenter, seconds: 0.5, amplitude: 0.2f);
        var emitted = Feed(segmenter, seconds: 0.5, amplitude: 0f);

        var segment = Assert.ContainsSingle(emitted);
        Assert.AreEqual(0.5, segment.DurationSeconds, 1e-9);
    }

    [TestMethod]
    public void Accept_LowPeakAboveSilenceRms_DiscardsSegment()
    {
        var logger = new ListLogger();
        using var segmenter = Create(logger, sileroModelPath: null);

        Feed(segmenter, seconds: 2, amplitude: 0.015f);
        var emitted = Feed(segmenter, seconds: 0.5, amplitude: 0f);


        Assert.HasCount(0, emitted);
        Assert.IsFalse(segmenter.HasSpeech);
    }

    [TestMethod]
    public void Accept_DoesNotLogAgain()
    {
        var logger = new ListLogger();
        using var segmenter = Create(logger, sileroModelPath: null);

        Feed(segmenter, seconds: 0.5, amplitude: 0.2f);
        Feed(segmenter, seconds: 0.5, amplitude: 0f);
        segmenter.Flush(16_000);

        Assert.HasCount(1, logger.Entries);
        Assert.AreEqual(LogLevel.Warning, logger.Entries[0].Level);
    }

    private static ISpeechSegmenter Create(
        ListLogger logger,
        string? sileroModelPath,
        double? silenceRms = null,
        double? vadThreshold = null,
        double? minSpeechPeak = null,
        double? minVoicedSeconds = null)
    {
        var audio = new AudioOptions
        {
            SilenceRms = silenceRms ?? 0.004,
            VadThreshold = vadThreshold ?? 0.25,
            MinSpeechPeak = minSpeechPeak ?? 0.02,
        };
        var ptt = new PttOptions
        {
            MinVoicedSeconds = minVoicedSeconds ?? 0.18,
        };
        return SpeechSegmenterFactory.Create(audio, ptt, sileroModelPath, logger);
    }

    private static List<AudioSegment> Feed(ISpeechSegmenter segmenter, double seconds, float amplitude)
    {
        const int sampleRate = 16_000;
        var frame = sampleRate / 50;
        var total = (int)Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero);
        var buffer = new float[frame];
        Array.Fill(buffer, amplitude);
        var emitted = new List<AudioSegment>();
        var left = total;
        while (left > 0)
        {
            var count = Math.Min(frame, left);
            var segment = segmenter.Accept(buffer.AsSpan(0, count), sampleRate);
            if (segment is not null)
                emitted.Add(segment);
            left -= count;
        }

        return emitted;
    }

    private static string MissingModelPath() =>
        Path.Combine(Path.GetTempPath(), "sayinput-missing-" + Guid.NewGuid().ToString("N"), "silero_vad.onnx");

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IReadOnlyList<string> Warnings =>
            Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToArray();

        public IReadOnlyList<(LogLevel Level, string Message)> Other =>
            Entries.Where(entry => entry.Level != LogLevel.Warning).ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}

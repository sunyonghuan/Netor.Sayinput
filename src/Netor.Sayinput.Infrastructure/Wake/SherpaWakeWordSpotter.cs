using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using SherpaOnnx;

namespace Netor.Sayinput.Infrastructure.Wake;

/// <summary>
/// sherpa-onnx 1.13.8 流式 KWS。加载失败时保持不可用，<see cref="Accept"/> 返回 null，不抛异常。
/// 模型文件与 Python 1.13.8 实测一致：chunk-16 left-64，encoder/joiner 用 int8，decoder 用 fp32。
/// </summary>
public sealed class SherpaWakeWordSpotter : IWakeWordSpotter
{
    public const string EncoderFileName = "encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx";

    public const string DecoderFileName = "decoder-epoch-13-avg-2-chunk-16-left-64.onnx";

    public const string JoinerFileName = "joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx";

    public const string TokensFileName = "tokens.txt";

    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly KeywordSpotter? _spotter;
    private readonly OnlineStream? _stream;
    private float[] _scratch = [];
    private int _warned;
    private string? _pendingWarning;
    private int _disposed;

    private SherpaWakeWordSpotter(
        ILogger logger,
        KeywordSpotter? spotter,
        OnlineStream? stream,
        string? unavailableReason)
    {
        _logger = logger;
        _spotter = spotter;
        _stream = stream;
        UnavailableReason = unavailableReason;
    }

    public bool IsAvailable => _spotter is not null && _stream is not null;

    public string? UnavailableReason { get; }

    /// <summary>
    /// 尝试加载。缺文件、路径为空或本机库失败时返回不可用实例，并记一次警告。
    /// </summary>
    public static SherpaWakeWordSpotter TryCreate(
        string modelDirectory,
        string? keywordsFile,
        double threshold,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            var reason = Validate(modelDirectory, keywordsFile);
            if (reason is not null)
            {
                logger.LogWarning("wake=disabled，{Reason}", reason);
                return new SherpaWakeWordSpotter(logger, null, null, reason);
            }

            var config = BuildConfig(modelDirectory, keywordsFile!, threshold);
            var spotter = new KeywordSpotter(config);
            var stream = spotter.CreateStream();
            return new SherpaWakeWordSpotter(logger, spotter, stream, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "wake=disabled，KWS 加载失败，降级为仅 PTT。");
            return new SherpaWakeWordSpotter(logger, null, null, ex.Message);
        }
    }

    /// <inheritdoc />
    public string? Accept(ReadOnlySpan<float> block, int sampleRate)
    {
        if (!IsAvailable || block.IsEmpty || sampleRate <= 0 || Volatile.Read(ref _disposed) != 0)
        {
            return null;
        }

        try
        {
            lock (_gate)
            {
                if (_spotter is null || _stream is null || Volatile.Read(ref _disposed) != 0)
                {
                    return null;
                }

                if (_scratch.Length != block.Length)
                {
                    _scratch = new float[block.Length];
                }

                block.CopyTo(_scratch);
                _stream.AcceptWaveform(sampleRate, _scratch);
                while (_spotter.IsReady(_stream))
                {
                    _spotter.Decode(_stream);
                    var word = ToOriginal(_spotter.GetResult(_stream).Keyword);
                    if (word is null)
                    {
                        continue;
                    }

                    _spotter.Reset(_stream);
                    return word;
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            Remember(ex);
            return null;
        }
    }

    /// <inheritdoc />
    public void Reset()
    {
        FlushWarning();
        if (!IsAvailable || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                if (_spotter is not null && _stream is not null && Volatile.Read(ref _disposed) == 0)
                {
                    _spotter.Reset(_stream);
                }
            }
        }
        catch (Exception ex)
        {
            Remember(ex);
            FlushWarning();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_gate)
        {
            _stream?.Dispose();
            _spotter?.Dispose();
        }

        FlushWarning();
    }

    private static string? Validate(string modelDirectory, string? keywordsFile)
    {
        if (string.IsNullOrWhiteSpace(keywordsFile))
        {
            return "没有关键词文件，不启动 KWS。";
        }

        if (string.IsNullOrWhiteSpace(modelDirectory) || !Directory.Exists(modelDirectory))
        {
            return "kws-model 目录不存在。";
        }

        foreach (var name in new[] { EncoderFileName, DecoderFileName, JoinerFileName, TokensFileName })
        {
            if (!File.Exists(Path.Combine(modelDirectory, name)))
            {
                return "缺少模型文件 " + name + "。";
            }
        }

        if (!File.Exists(keywordsFile))
        {
            return "关键词文件不存在。";
        }

        return null;
    }

    private static KeywordSpotterConfig BuildConfig(string modelDirectory, string keywordsFile, double threshold)
    {
        var config = new KeywordSpotterConfig
        {
            MaxActivePaths = 4,
            NumTrailingBlanks = 1,
            KeywordsScore = 1.0f,
            KeywordsThreshold = NormalizeThreshold(threshold),
            KeywordsFile = keywordsFile,
        };
        var model = config.ModelConfig;
        var transducer = model.Transducer;
        transducer.Encoder = Path.Combine(modelDirectory, EncoderFileName);
        transducer.Decoder = Path.Combine(modelDirectory, DecoderFileName);
        transducer.Joiner = Path.Combine(modelDirectory, JoinerFileName);
        model.Transducer = transducer;
        model.Tokens = Path.Combine(modelDirectory, TokensFileName);
        model.NumThreads = 2;
        model.Provider = "cpu";
        model.Debug = 0;
        config.ModelConfig = model;
        return config;
    }

    private static float NormalizeThreshold(double threshold)
    {
        if (!double.IsFinite(threshold) || threshold < 0)
        {
            return 0.12f;
        }

        return (float)threshold;
    }

    private static string? ToOriginal(string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return null;
        }

        var at = keyword.LastIndexOf('@');
        var text = (at >= 0 ? keyword[(at + 1)..] : keyword).Trim();
        return text.Length == 0 ? null : text;
    }

    private void Remember(Exception ex)
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            _pendingWarning = ex.Message;
        }
    }

    private void FlushWarning()
    {
        var message = Interlocked.Exchange(ref _pendingWarning, null);
        if (message is null)
        {
            return;
        }

        _logger.LogWarning("wake=unavailable，KWS 推理异常，已忽略：{Message}", message);
    }
}

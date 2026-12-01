namespace Netor.Sayinput.Domain.Speech;

/// <summary><c>SessionStart</c>（0x01）载荷（03 §5.2）。</summary>
public sealed record SessionStartPayload
{
    public int ProtocolVersion { get; init; } = SpeechFrameType.ProtocolVersion;

    /// <summary>16 位小写十六进制，会话内唯一。</summary>
    public required string SessionId { get; init; }

    public required SessionAudioDescriptor Audio { get; init; }

    public string? Language { get; init; }

    public IReadOnlyList<string>? Hotwords { get; init; }

    /// <summary>若供应商承担整理，透传人格标识；否则忽略。</summary>
    public string? Persona { get; init; }
}

/// <summary><c>SessionStart.audio</c>：主进程的固定输出声明，不是协商项（02 §9 D7）。</summary>
public sealed record SessionAudioDescriptor
{
    public const int SampleRateValue = 16000;
    public const int ChannelsValue = 1;
    public const string FormatValue = "pcm_s16le";
    public const int ChunkMsValue = 40;

    public int SampleRate { get; init; } = SampleRateValue;

    public int Channels { get; init; } = ChannelsValue;

    public string Format { get; init; } = FormatValue;

    public int ChunkMs { get; init; } = ChunkMsValue;

    public static SessionAudioDescriptor MainProcess { get; } = new();

    /// <summary>四项是否与契约固定值完全一致；不一致时子进程应回 <c>Failed(1006)</c>。</summary>
    public bool IsSupported =>
        SampleRate == SampleRateValue
        && Channels == ChannelsValue
        && ChunkMs == ChunkMsValue
        && string.Equals(Format, FormatValue, StringComparison.Ordinal);
}

/// <summary><c>ProcessState</c>（0x80）载荷（03 §5.1）。</summary>
public sealed record ProcessStatePayload
{
    public required string State { get; init; }

    /// <summary>0..100；缺失表示不确定进度。</summary>
    public int? Progress { get; init; }

    public string? Message { get; init; }
}

/// <summary><c>Ready</c>（0x81）载荷（03 §5.4）。</summary>
public sealed record ReadyPayload
{
    public required string SessionId { get; init; }

    public string? Upstream { get; init; }

    public string? Engine { get; init; }
}

/// <summary><c>Partial</c>（0x82）载荷（03 §5.5）。</summary>
public sealed record PartialPayload
{
    public required string SessionId { get; init; }

    public required int SegmentId { get; init; }

    public required int Seq { get; init; }

    public required string Text { get; init; }
}

/// <summary><c>Final</c>（0x83）载荷（03 §5.6）。</summary>
public sealed record FinalPayload
{
    public required string SessionId { get; init; }

    public required int SegmentId { get; init; }

    /// <summary>该段最后一个已发 <c>Partial</c> 的序号；从未发过为 -1。</summary>
    public int Seq { get; init; } = -1;

    public required string Text { get; init; }

    public double? Confidence { get; init; }
}

/// <summary><c>Failed</c>（0x84）载荷（03 §5.7）。</summary>
public sealed record FailedPayload
{
    public required int Code { get; init; }

    /// <summary>面向用户的短句，不得包含配置值、请求头或 Token。</summary>
    public required string Message { get; init; }

    public bool Recoverable { get; init; }

    public string? SessionId { get; init; }
}

/// <summary><c>Closed</c>（0x85）载荷（03 §5.8）。</summary>
public sealed record ClosedPayload
{
    public required string SessionId { get; init; }

    public required string Reason { get; init; }

    /// <summary>已收音频帧数，仅用于诊断。</summary>
    public int AudioChunks { get; init; }

    /// <summary>被丢弃的上行帧数，仅用于验证背压是否触发。</summary>
    public int AudioDropped { get; init; }
}

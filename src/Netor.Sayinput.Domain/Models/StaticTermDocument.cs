namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 静态术语表的读写快照。编辑文本是「一行一个词」的纯词表，不含注释；
/// <see cref="Path"/> 是实际读到的文件（相对路径时可能是用户数据目录或安装目录）。
/// </summary>
public sealed record StaticTermDocument
{
    /// <summary>实际解析到的文件绝对路径；文件不存在时为按规则将要写入的路径。</summary>
    public string Path { get; init; } = "";

    /// <summary>文件当前是否真实存在。false 表示读到的是空表。</summary>
    public bool Exists { get; init; }

    /// <summary>给编辑框用的文本，一行一个词。</summary>
    public string EditorText { get; init; } = "";

    /// <summary>解析出的词条数（去重后）。</summary>
    public int TermCount { get; init; }
}

/// <summary>
/// 静态术语表写入结果。<see cref="Warning"/> 非空时表示写入成功但存在需要用户知道的问题，
/// 例如词条数超过 <see cref="EffectiveMaxTerms"/>，超出部分不会进入偏置。
/// </summary>
public sealed record StaticTermWriteResult
{
    public string Path { get; init; } = "";

    public int TermCount { get; init; }

    /// <summary>当前生效的词条上限（hotwords.staticMaxTerms）。</summary>
    public int EffectiveMaxTerms { get; init; }

    /// <summary>写入失败时的错误说明；成功且无异常时为 null。</summary>
    public string? Error { get; init; }

    /// <summary>写入成功但有需要注意的情况时给出说明；否则为 null。</summary>
    public string? Warning { get; init; }

    public bool Succeeded => Error is null;
}

using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 静态术语表（terms.txt）的读写口。设置页用它在界面里直接编辑热词，保存时落回文件。
/// 只负责文本与文件，不解析偏置、不碰推理。
/// </summary>
public interface IStaticTermStore
{
    /// <summary>读取当前生效的术语表，返回给编辑框用的纯词表文本。</summary>
    Task<StaticTermDocument> ReadAsync(CancellationToken ct);

    /// <summary>
    /// 把编辑文本写回文件。相对路径一律写用户数据目录，绝不改安装目录（安装目录可能只读）。
    /// 写入前保留原文件里的注释，避免丢失候选池。
    /// </summary>
    Task<StaticTermWriteResult> SaveAsync(string editorText, CancellationToken ct);
}

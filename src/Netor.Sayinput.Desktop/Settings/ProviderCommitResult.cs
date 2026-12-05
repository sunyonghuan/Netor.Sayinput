namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 供应商区在页面保存时的提交结果（05 §7.1）。
/// <para>
/// 供应商卡片不再有自己的保存按钮，所以它不能直接写 <c>AppOptions</c>：
/// 选择项要交给设置页主模型，和其余字段一次性写入。
/// 这个类型就是那一份「交回去的选择」。
/// </para>
/// </summary>
public sealed record ProviderCommitResult
{
    /// <summary>新建一个提交结果。仅供本类型与同一程序集内的供应商视图模型使用。</summary>
    internal ProviderCommitResult(bool succeeded, string? providerId, string error)
    {
        Succeeded = succeeded;
        ProviderId = providerId;
        Error = error;
    }

    /// <summary>本次提交是否成功。<see langword="false" /> 时页面保存必须中止。</summary>
    public bool Succeeded { get; }

    /// <summary>
    /// 要写入 <c>provider.active.asr</c> 的 id。
    /// <see langword="null" /> 表示没有选中项（页面保存不动该键）。
    /// </summary>
    public string? ProviderId { get; }

    /// <summary>失败原因；成功时为空串。</summary>
    public string Error { get; }

    /// <summary>没有选中项，什么都不用提交。</summary>
    public static ProviderCommitResult Nothing { get; } = new(true, null, string.Empty);

    /// <summary>提交失败。参数：可展示的原因。</summary>
    public static ProviderCommitResult Failed(string error) => new(false, null, error ?? string.Empty);

    /// <summary>提交成功并带回选中的 id。</summary>
    public static ProviderCommitResult Selected(string providerId) => new(true, providerId, string.Empty);
}

using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// <see cref="ProviderFieldRow"/> 的「候选值」部分（05 §5.5）：把某个命令在执行期取回的
/// <c>data.choices</c> 灌进下拉。本类不认识任何 providerId，只认 manifest 的声明。
/// </summary>
public sealed partial class ProviderFieldRow
{
    private IReadOnlyList<ProviderEnumOption> _options = [];

    /// <summary>本行是否由命令提供候选值。</summary>
    public bool HasChoices => Field.Choices is not null;

    /// <summary>提供候选值的命令名；无则为空串。</summary>
    public string ChoicesCommand => Field.Choices?.Command ?? string.Empty;

    /// <summary>拉取按钮的悬停说明；缺省给内置文案。</summary>
    public string ChoicesLabel => string.IsNullOrWhiteSpace(Field.Choices?.Label)
        ? ProviderSettingsText.FetchChoices
        : Field.Choices!.Label!;

    /// <summary>
    /// 拉取候选值的命令；由 <see cref="ProviderSettingsViewModel"/> 在生成表单时注入。
    /// 未注入时按钮不显示，不影响其它字段。
    /// </summary>
    public AsyncRelayCommand? FetchChoicesCommand { get; private set; }

    /// <summary>是否显示拉取按钮：声明了 choices 且已注入命令。</summary>
    public bool HasFetchButton => HasChoices && FetchChoicesCommand is not null;

    /// <summary>
    /// 候选值是否为空。拉取候选值前的落盘据此跳过本字段：它是用户此刻要选的值，
    /// 不能让「必填」把拉取自己拦死；为空时不写盘，保留磁盘上的旧值。
    /// </summary>
    public bool IsEmptyChoice() => string.IsNullOrWhiteSpace(_text);

    /// <summary>由设置页注入拉取动作（同一行只注入一次）。</summary>
    public void AttachFetchCommand(AsyncRelayCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        FetchChoicesCommand = command;
        OnPropertyChanged(nameof(FetchChoicesCommand));
        OnPropertyChanged(nameof(HasFetchButton));
    }

    /// <summary>
    /// 用命令返回的候选值替换下拉内容，并尽量保留当前选择；
    /// 当前值不在新列表里时回落到第一个候选。空集时保持原值不动。
    /// </summary>
    public void ApplyChoices(IReadOnlyList<ProviderEnumOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Count == 0)
        {
            return;
        }

        var current = _selected?.Value ?? _text;
        _options = options;

        OnPropertyChanged(nameof(Options));

        _selected = _options.FirstOrDefault(o => string.Equals(o.Value, current, StringComparison.Ordinal))
            ?? _options.FirstOrDefault();

        if (_selected is not null)
        {
            _text = _selected.Value;
        }

        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(Text));
        ClearError();
    }

    /// <summary>
    /// 初始化下拉选项：<c>enum</c> 用 <c>constraints.options</c>；
    /// 动态下拉在手动拉取前只展示当前值，没有名称时用原值作标签。
    /// <paramref name="choiceLabels"/> 是 provider config.json 保留键里的 {fieldKey:{id:名称}} 对照表，
    /// 能查到名称时用名称作标签，查不到回落为 id。
    /// </summary>
    private void LoadOptions(string? value, object? choiceLabels)
    {
        if (Field.Constraints?.Options is { Count: > 0 } declared)
        {
            _options = declared;
            return;
        }

        if (!HasChoices)
        {
            return;
        }

        var current = Type == ProviderFieldType.String ? value : null;
        if (string.IsNullOrWhiteSpace(current) && Field.Default is { ValueKind: System.Text.Json.JsonValueKind.String } element)
        {
            current = element.GetString();
        }

        if (!string.IsNullOrWhiteSpace(current))
        {
            var label = ProviderChoiceLabels.TryResolve(choiceLabels, Key, current) ?? current;
            _options = [new ProviderEnumOption { Value = current, Label = label }];
        }
    }
}

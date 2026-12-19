using System.Globalization;
using System.Text.RegularExpressions;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 设置页上按 manifest <c>fields[]</c> 渲染的一行（05 §5、§5.4）。
/// 不含任何 providerId 判断：控件种类只由 <see cref="ProviderFieldType"/> 决定。
/// </summary>
public sealed partial class ProviderFieldRow : Bindable
{
    /// <summary>未声明 <c>group</c> 时的分组标题（05 §5.1）。</summary>
    public const string DefaultGroup = "通用";

    private string _text = string.Empty;
    private decimal _number;

    private bool _flag;
    private ProviderEnumOption? _selected;
    private string _error = string.Empty;

    /// <param name="value">已存配置值或 manifest 默认值。</param>
    /// <param name="choiceLabels">
    /// 可选：provider config.json 保留键里的 {fieldKey:{id:名称}} 对照表（读回时为 JsonElement），
    /// 用于把动态下拉的 id 还原成显示名。
    /// </param>
    public ProviderFieldRow(ProviderField field, object? value, object? choiceLabels = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        Field = field;
        Key = field.Key;
        Label = field.Label;
        Help = field.Help ?? string.Empty;
        Placeholder = field.Placeholder ?? string.Empty;
        IsAdvanced = field.Advanced;
        Group = string.IsNullOrWhiteSpace(field.Group) ? DefaultGroup : field.Group!;
        LoadOptions(value as string, choiceLabels);
        Apply(value);
    }

    public ProviderField Field { get; }

    public string Key { get; }

    public string Label { get; }

    public string Help { get; }

    public string Placeholder { get; }

    public string Group { get; }

    public bool IsAdvanced { get; }

    public IReadOnlyList<ProviderEnumOption> Options => _options;

    public ProviderFieldType Type => Field.Type;

    public bool IsText => Type == ProviderFieldType.Text;

    public bool IsStringLike =>
        Type is ProviderFieldType.String or ProviderFieldType.Path or ProviderFieldType.List
        && !HasChoices;

    public bool IsInt => Type == ProviderFieldType.Int;

    /// <summary>数字框下限；未声明时给一个很宽的范围，避免 Arc 把未设的值夹成 0。</summary>
    public decimal Minimum => Field.Constraints?.Min ?? -1_000_000_000m;

    /// <summary>数字框上限；未声明时给一个很宽的范围。</summary>
    public decimal Maximum => Field.Constraints?.Max ?? 1_000_000_000m;



    public bool IsBool => Type == ProviderFieldType.Bool;

    public bool IsEnum => Type == ProviderFieldType.Enum;

    /// <summary>真正的下拉控件：<c>enum</c> 固定选项，或 <c>string</c> + <c>choices</c> 运行时拉取。</summary>
    public bool IsPicker => Type == ProviderFieldType.Enum || HasChoices;

    public bool HasError => _error.Length > 0;

    public string Error
    {
        get => _error;
        private set
        {
            if (SetField(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    /// <summary>单行/多行/路径输入；<c>list</c> 时是逗号分隔原文。</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetField(ref _text, value ?? string.Empty))
            {
                ClearError();
            }
        }
    }

    public decimal Number

    {
        get => _number;
        set
        {
            if (!SetField(ref _number, value))
            {
                return;
            }

            OnPropertyChanged(nameof(NumberValue));
            ClearError();
        }
    }

    /// <summary>
    /// 数字框用的数值视图。设置页自有的 <c>NumberBox</c> 只认 <see cref="double"/>，
    /// 这里做一个不丢精度的转发，避免在 AXAML 里引入转换器。
    /// </summary>
    public double NumberValue
    {
        get => (double)_number;
        set => Number = (decimal)value;
    }

    public bool Flag
    {
        get => _flag;
        set
        {
            if (SetField(ref _flag, value))
            {
                ClearError();
            }
        }
    }

    public ProviderEnumOption? Selected
    {
        get => _selected;
        set
        {
            if (!SetField(ref _selected, value))
            {
                return;
            }

            // 带 choices 的 string 字段：选中项就是配置值，同步回文本框，避免存盘时读到旧文本。
            if (HasChoices && Type != ProviderFieldType.Enum && value is not null)
            {
                _text = value.Value;
                OnPropertyChanged(nameof(Text));
            }

            ClearError();
        }
    }

    /// <summary>把当前控件值还原成配置存储要求的运行期对象（05 §5.2）。</summary>
    public object? ReadValue() => Type switch
    {
        ProviderFieldType.Int => (long)decimal.Round(_number, MidpointRounding.AwayFromZero),

        ProviderFieldType.Bool => _flag,
        ProviderFieldType.Enum => _selected?.Value ?? string.Empty,
        ProviderFieldType.List => ParseList(_text),
        _ => HasChoices ? _selected?.Value ?? _text ?? string.Empty : _text ?? string.Empty,
    };

    /// <summary>按 <c>constraints</c> 本地校验（05 §5.3）。返回 false 时 <see cref="Error"/> 已写入原因。</summary>
    public bool Validate()
    {
        var constraints = Field.Constraints;

        if (constraints is not null)
        {
            switch (Type)
            {
                case ProviderFieldType.Int:
                    return ValidateInt(constraints);

                case ProviderFieldType.Enum:
                    return ValidateEnum();

                case ProviderFieldType.List:
                    return ValidateList(constraints);

                default:
                    if (ValidateText(constraints) is { } textError)
                    {
                        return textError;
                    }

                    break;
            }
        }

        if (Field.Required && Type != ProviderFieldType.Bool && IsEmpty())
        {
            return Fail("此项必填");
        }
        return Pass();
    }

    /// <summary>用 manifest 默认值或已存配置填充控件。</summary>
    public void Apply(object? value)
    {
        switch (Type)
        {
            case ProviderFieldType.Int:
                _number = value is null ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

                break;

            case ProviderFieldType.Bool:
                _flag = value is bool flag && flag;
                break;

            case ProviderFieldType.Enum:
                var current = value as string ?? string.Empty;
                _selected = Options.FirstOrDefault(o => string.Equals(o.Value, current, StringComparison.Ordinal))
                    ?? Options.FirstOrDefault();
                break;

            case ProviderFieldType.List:
                _text = value switch
                {
                    string single => single,
                    IEnumerable<string> items => string.Join(", ", items),
                    _ => string.Empty,
                };
                break;

            default:
                _text = value as string ?? string.Empty;
                if (HasChoices)
                {
                    _selected = _options.FirstOrDefault(o => string.Equals(o.Value, _text, StringComparison.Ordinal));
                }

                break;
        }

        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Number));
        OnPropertyChanged(nameof(Flag));
        OnPropertyChanged(nameof(Selected));
        ClearError();
    }

    private bool ValidateInt(ProviderFieldConstraints constraints)
    {
        var value = (long)decimal.Round(_number, MidpointRounding.AwayFromZero);

        if (constraints.Min is { } min && value < min)
        {
            return Fail("不能小于 " + min);
        }

        if (constraints.Max is { } max && value > max)
        {
            return Fail("不能大于 " + max);
        }

        return Pass();
    }

    private bool ValidateEnum()
    {
        var value = _selected?.Value ?? string.Empty;
        if (!Options.Any(o => string.Equals(o.Value, value, StringComparison.Ordinal)))
        {
            return Fail("请选择有效选项");
        }

        return Pass();
    }

    private bool ValidateList(ProviderFieldConstraints constraints)
    {
        var items = ParseList(_text);

        if (constraints.MinLength is { } minCount && items.Length < minCount)
        {
            return Fail("至少 " + minCount + " 项");
        }

        if (constraints.MaxLength is { } maxCount && items.Length > maxCount)
        {
            return Fail("最多 " + maxCount + " 项");
        }

        if (!string.IsNullOrEmpty(constraints.ItemPattern))
        {
            foreach (var item in items)
            {
                if (!Matches(constraints.ItemPattern, item))
                {
                    return Fail("条目「" + item + "」不符合要求");
                }
            }
        }

        return Pass();
    }

    /// <summary>文本类校验：命中返回 false，通过返回 null（便于 default 分支直接返回）。</summary>
    private bool? ValidateText(ProviderFieldConstraints constraints)
    {
        var text = _text ?? string.Empty;
        var length = text.Length;

        if (constraints.MinLength is { } minLength && length < minLength)
        {
            return Fail("至少 " + minLength + " 个字符");
        }

        if (constraints.MaxLength is { } maxLength && length > maxLength)
        {
            return Fail("最多 " + maxLength + " 个字符");
        }

        if (!string.IsNullOrEmpty(constraints.Pattern) && length > 0 && !Matches(constraints.Pattern, text))
        {
            return Fail("格式不符合要求");
        }

        return null;
    }

    private bool IsEmpty() => Type switch
    {
        ProviderFieldType.Int => false,
        ProviderFieldType.List => ParseList(_text).Length == 0,
        _ => string.IsNullOrWhiteSpace(_text),
    };

    private static string[] ParseList(string? text) => string.IsNullOrWhiteSpace(text)
        ? []
        : text.Split([',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static bool Matches(string pattern, string value)
    {
        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        }
        catch (ArgumentException)
        {
            // manifest 正则已在 ManifestValidator 判过；这里异常按不匹配处理，不打断保存。
            return false;
        }
    }

    private bool Pass()
    {
        Error = string.Empty;
        return true;
    }

    private bool Fail(string reason)
    {
        Error = reason;
        return false;
    }

    private void ClearError()
    {
        if (_error.Length > 0)
        {
            Error = string.Empty;
        }
    }
}

/// <summary>一组字段（同 <c>group</c>，或「高级」折叠区）。</summary>
public sealed class ProviderFieldGroup
{
    public ProviderFieldGroup(string title, IReadOnlyList<ProviderFieldRow> rows, bool isAdvanced)
    {
        Title = title;
        Rows = rows;
        IsAdvanced = isAdvanced;
    }

    public string Title { get; }

    public IReadOnlyList<ProviderFieldRow> Rows { get; }

    public bool IsAdvanced { get; }
}

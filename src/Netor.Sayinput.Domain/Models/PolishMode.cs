namespace Netor.Sayinput.Domain.Models;

public enum PolishMode
{
    Light,
    Deep,
    Mail,
    GenZ,

    /// <summary>软件工程师：术语准确的技术表述，用于 issue、提交说明、给同事讲技术。</summary>
    Tech,

    /// <summary>技术方案：结论先行的结构化设计说明，用于方案、决策、汇报。</summary>
    Spec,

    /// <summary>代码评审：分点列出问题与建议，用于 review 和提意见。</summary>
    Review,
}

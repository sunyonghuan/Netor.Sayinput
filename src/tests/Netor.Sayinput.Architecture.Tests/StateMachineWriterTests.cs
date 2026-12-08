namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// AT-05：状态机唯一写入方。AppStateMachine.Transition 的唯一调用方必须是 PipelineHostedService。
/// 状态机（T2.1）落地前无调用点，约束平凡成立；落地后本测试持续校验唯一写入方。
/// </summary>
[TestClass]
public sealed class StateMachineWriterTests
{
    [TestMethod]
    public void SingleWriter_StateMachine()
    {
        var files = RepoLayout.ProductionProjects
            .SelectMany(RepoLayout.SourceFiles)
            .ToList();

        var stateMachineDefined = files.Any(f =>
            File.ReadAllText(f).Contains("class AppStateMachine", StringComparison.Ordinal));

        if (!stateMachineDefined)
        {
            // AppStateMachine 尚未实现（T2.1），无违规调用点。
            return;
        }

        // 状态机落地后：AppStateMachine.Transition 调用点只能出现在 PipelineHostedService 定义文件内。
        // AT-05 只约束听写主状态机 AppStateMachine；助理子状态机 AssistantCallStateMachine 由
        // AssistantSessionOrchestrator 单一持有（4a 裁定），其写入方唯一性由编排器自身结构保证，不在本测试约束范围。
        // 旧探针 ".Transition(" 过宽，会把助理状态机的 Transition 误报成违规。
        // 文本扫描无法解析接收者类型，改用字段声明探针：先找出声明了
        // 「AppStateMachine 类型字段/局部变量」的文件（如 private readonly AppStateMachine _machine;），
        // 再确认同文件内确有「该标识符.Transition(」调用（带词边界，避免子串误匹配）；
        // 两个条件同时成立才计入违规。AssistantSessionOrchestrator 的 _machine 声明为
        // AssistantCallStateMachine 类型，不命中 AppStateMachine 声明探针，故不误报；
        // 第三方文件若注入 AppStateMachine 并调用其 Transition（无论字段名），仍能被检出。
        var declarationProbe = new System.Text.RegularExpressions.Regex(
            @"\bAppStateMachine\s+(?<name>[A-Za-z_]\w*)\s*[;=,)]");

        var transitionCalls = files
            .Where(f =>
            {
                var text = File.ReadAllText(f);
                return declarationProbe.Matches(text)
                    .Any(m => System.Text.RegularExpressions.Regex.IsMatch(
                        text,
                        @"\b" + System.Text.RegularExpressions.Regex.Escape(m.Groups["name"].Value) + @"\.Transition\("));
            })
            .Where(f => !Path.GetFileNameWithoutExtension(f).Equals("PipelineHostedService", StringComparison.Ordinal))
            .ToArray();

        Assert.AreEqual(
            0,
            transitionCalls.Length,
            "AppStateMachine.Transition 的唯一调用方必须是 PipelineHostedService，违规文件：" +
            string.Join(", ", transitionCalls.Select(Path.GetFileName)));
    }
}

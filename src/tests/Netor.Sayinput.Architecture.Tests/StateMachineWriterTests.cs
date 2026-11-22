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

        // 状态机落地后：.Transition( 调用点只能出现在 PipelineHostedService 定义文件内。
        var transitionCalls = files
            .Where(f => File.ReadAllText(f).Contains(".Transition(", StringComparison.Ordinal))
            .Where(f => !Path.GetFileNameWithoutExtension(f).Equals("PipelineHostedService", StringComparison.Ordinal))
            .ToArray();

        Assert.AreEqual(
            0,
            transitionCalls.Length,
            "AppStateMachine.Transition 的唯一调用方必须是 PipelineHostedService，违规文件：" +
            string.Join(", ", transitionCalls.Select(Path.GetFileName)));
    }
}

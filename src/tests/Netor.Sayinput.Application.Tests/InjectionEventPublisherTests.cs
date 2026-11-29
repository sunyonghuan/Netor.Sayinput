using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class InjectionEventPublisherTests
{
    [TestMethod]
    public async Task PublishAsync_EmitsTerminalBeforeWarnings()
    {
        var pipeline = new PipelineChannel();
        var publisher = new InjectionEventPublisher(pipeline);
        var execution = new InjectionExecution("request-1", InjectResult.Success, ["warning"]);

        await publisher.PublishAsync("text", execution);

        var terminal = await pipeline.Reader.ReadAsync();
        var warning = await pipeline.Reader.ReadAsync();
        Assert.IsInstanceOfType<InjectSucceededEvent>(terminal);
        Assert.IsInstanceOfType<WarningRaisedEvent>(warning);
        Assert.AreEqual("request-1", ((WarningRaisedEvent)warning).RequestId);
    }

    [TestMethod]
    public async Task PublishAsync_MapsCopiedAndFailedResults()
    {
        var pipeline = new PipelineChannel();
        var publisher = new InjectionEventPublisher(pipeline);

        await publisher.PublishAsync("paste", new InjectionExecution("dispatched", InjectResult.PasteDispatched, []));
        Assert.IsInstanceOfType<InjectSucceededEvent>(await pipeline.Reader.ReadAsync());
        await publisher.PublishAsync("explicit", new InjectionExecution("copy-only", InjectResult.Copied, [], CopyOnly: true));
        Assert.IsInstanceOfType<InjectSucceededEvent>(await pipeline.Reader.ReadAsync());
        await publisher.PublishAsync("copied", new InjectionExecution("copy", InjectResult.Copied, []));
        await publisher.PublishAsync("failed", new InjectionExecution("fail", InjectResult.Unknown(), []));

        Assert.IsInstanceOfType<InjectCopiedForManualPasteEvent>(await pipeline.Reader.ReadAsync());
        Assert.IsInstanceOfType<InjectFailedEvent>(await pipeline.Reader.ReadAsync());
    }
}

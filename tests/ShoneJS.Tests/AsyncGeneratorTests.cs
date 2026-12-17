using ShoneJs;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class AsyncGeneratorTests
{
    [Fact]
    public void QueuesNextRequestsAndAwaitsYieldedValues()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            let trace = '';
            async function* values() {
                yield await Promise.resolve(1);
                trace += 'second;';
                yield 2;
                return 3;
            }
            const iterator = values();
            iterator.next().then(x => trace += `${x.value}:${x.done};`, error => trace += `error:${error};`);
            iterator.next().then(x => trace += `${x.value}:${x.done};`, error => trace += `error:${error};`);
            iterator.next().then(x => trace += `${x.value}:${x.done};`, error => trace += `error:${error};`);
            """);

        engine.DrainJobs();

        Assert.Equal("second;1:false;2:false;3:true;", engine.GetGlobal("trace").ToJsString());
        Assert.True(engine.Evaluate("iterator[Symbol.asyncIterator]() === iterator").ToBoolean());
    }

    [Fact]
    public void ReturnAndThrowRequestsRunFinallyInQueueOrder()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            let trace = '';
            async function* values() {
                try { yield 1; yield 2; }
                catch (error) { trace += `caught:${error};`; yield 3; }
                finally { trace += 'finally;'; }
            }
            const iterator = values();
            iterator.next().then(x => trace += `${x.value}:${x.done};`);
            iterator.throw('boom').then(x => trace += `${x.value}:${x.done};`);
            iterator.return(9).then(x => trace += `${x.value}:${x.done};`);
            """);

        engine.DrainJobs();

        Assert.Equal("caught:boom;1:false;3:false;finally;9:true;", engine.GetGlobal("trace").ToJsString());
    }

    [Fact]
    public void ReturnAwaitsItsValueAndRequestQueueHonorsConfiguredLimit()
    {
        var engine = new JsEngine();
        var gate = engine.CreatePromise(out var resolve, out _);
        engine.SetGlobal("gate", gate);
        engine.Evaluate("""
            let result = '';
            const iterator = (async function* () { yield 1; })();
            iterator.next();
            iterator.return(gate).then(x => result = `${x.value}:${x.done}`);
            """);
        engine.DrainJobs();
        Assert.Equal("", engine.GetGlobal("result").ToJsString());
        resolve(JsValue.From("finished"));
        engine.DrainJobs();
        Assert.Equal("finished:true", engine.GetGlobal("result").ToJsString());

        var limited = new JsEngine(new JsEngineOptions { MaximumPendingJobs = 1 });
        limited.Evaluate("const iterator = (async function* () { yield 1; })(); iterator.next();");
        Assert.Throws<InvalidOperationException>(() => limited.Evaluate("iterator.next();"));
    }

    [Fact]
    public void AsyncGeneratorFailuresRejectQueuedRequests()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            let result = '';
            async function* values() { yield 1; throw 'failure'; }
            const iterator = values();
            iterator.next().then(x => result += x.value);
            iterator.next().catch(error => result += error);
            iterator.next().then(x => result += `${x.value}:${x.done}`);
            """);

        engine.DrainJobs();

        Assert.Equal("1failureundefined:true", engine.GetGlobal("result").ToJsString());
    }
}

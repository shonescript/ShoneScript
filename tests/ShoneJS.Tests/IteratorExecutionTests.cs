// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class IteratorExecutionTests
{
    [Fact]
    public void NextSuspendsWithoutReplayingAndRestoresEachInvocation()
    {
        var engine = new JsEngine();
        Assert.Equal(0d, engine.Evaluate("""
            let calls = 0;
            const obj = { n: 5, *g(x) { calls++; const y = yield this.n + x; calls++; return y + x; } };
            const a = obj.g(1), b = obj.g(2); calls;
            """).ToNumber());
        Assert.Equal("[true,6,7,10,12,4,true,true,true]", engine.Evaluate("""
            const v = a.next(100), w = b.next(), end = a.next(9);
            JSON.stringify([a[Symbol.iterator]() === a, v.value, w.value, end.value, b.next(10).value,
                calls, end.done, a.next().done, a.next().value === undefined]);
            """).ToJsString());
    }

    [Fact]
    public void DelegationForwardsNextThrowAndReturnAndDoesNotSwallowFinally()
    {
        Assert.Equal("[1,8,7,9,true,\"io\"]", new JsEngine().Evaluate("""
            let log = '';
            function* inner() { try { const x = yield 1; yield x + 1; } catch (e) { yield e; }
                finally { log += 'i'; } }
            function* outer() { try { yield* inner(); } finally { log += 'o'; } }
            const it = outer();
            JSON.stringify([it.next().value, it.next(7).value, it.throw(7).value, it.return(9).value, it.next().done, log]);
            """).ToJsString());
    }

    [Fact]
    public void ReturnMaySuspendInsideFinallyAndCannotBeCaught()
    {
        Assert.Equal("[0,1,2,false,3,true,1]", new JsEngine().Evaluate("""
            let calls = 0;
            function* g() { calls++; try { yield 1; } catch (e) { yield 99; } finally { yield 2; } }
            const a = g(); a.return(7); const before = calls;
            const b = g(), first = b.next(), second = b.return(3), end = b.next();
            JSON.stringify([before, first.value, second.value, second.done, end.value, end.done, calls]);
            """).ToJsString());
    }

    [Fact]
    public void ConsumerEarlyExitClosesExactlyOnceAndDoesNotReadPastTheBreak()
    {
        Assert.Equal("[12,2,1,0]", new JsEngine().Evaluate("""
            let read = 0, closed = 0, exhausted = 0, sum = 0;
            const source = { [Symbol.iterator]() { return {
                next() { return { value: ++read, done: false }; },
                return() { closed++; return {}; }
            }; } };
            outer: for (const n of source) { sum = sum * 10 + n; if (n === 1) continue outer; break outer; }
            for (const n of { *[Symbol.iterator]() { return 1; } }) exhausted++;
            JSON.stringify([sum, read, closed, exhausted]);
            """).ToJsString());
    }

    [Fact]
    public void ForOfUsesPerIterationEnvironmentsAndPropagatesReturnThroughNestedGenerators()
    {
        Assert.Equal("[1,2,21,\"io\"]", new JsEngine().Evaluate("""
            const f = []; for (const n of [1,2]) f.push(() => n);
            let log = '';
            function* inner() { try { yield 20; yield 40; } finally { log += 'i'; } }
            function* outer() { try { for (const x of inner()) yield x + 1; } finally { log += 'o'; } }
            function first() { for (let x of outer()) return x; }
            JSON.stringify([f[0](), f[1](), first(), log]);
            """).ToJsString());
    }

    [Fact]
    public void AbruptIterationPreservesTheOriginalThrowButRejectsNonObjectCloseResults()
    {
        Assert.Equal("[42,true,2]", new JsEngine().Evaluate("""
            let log = [], count = 0;
            const it = { [Symbol.iterator]() { return this; }, next() { return {value: 1}; }, return() { count++; return 0; } };
            try { for (let x of it) throw 42; } catch (e) { log.push(e); }
            try { for (let x of it) break; } catch (e) { log.push(e instanceof TypeError); }
            log.push(count); JSON.stringify(log);
            """).ToJsString());
    }

    [Fact]
    public void IterationSupportsUnicodeArrayMutationAndDelegatedReturnValues()
    {
        Assert.Equal("[3,4,1,2,9,6]", new JsEngine().Evaluate("""
            const arr = [3], log = [];
            for (var n of arr) { log.push(n); if (n === 3) arr.push(4); }
            for (const c of 'a𝄞') log.push(c.length);
            function* inner() { return 9; }
            function* outer() { const n = yield* inner(); yield n; yield* [6]; }
            log.push(...Array.from(outer())); JSON.stringify(log);
            """).ToJsString());
    }

    [Fact]
    public void NaturalCompletionSkipsReturnAndDoesNotInspectTheTerminalValue()
    {
        Assert.Equal("[1,1,1,0]", new JsEngine().Evaluate("""
            let reads = 0, calls = 0, closed = 0;
            const it = { [Symbol.iterator]() { return this; },
                get next() { reads++; return () => ++calls === 1 ? { value: 1 } : { done: true, get value() { throw 7; } }; },
                return() { closed++; return {}; } };
            const values = [...it];
            JSON.stringify([values.length, values[0], reads, closed]);
            """).ToJsString());
    }

    [Fact]
    public void StepLimitEscapesWithoutRunningScriptCleanupAndClosesTheGenerator()
    {
        var engine = new JsEngine(new JsEngineOptions { MaximumSteps = 150 });
        engine.Evaluate("function* g() { try { yield 1; while (true) {} } finally { cleaned = true; } } let cleaned = false; const it = g(); it.next();");
        var error = Assert.Throws<InvalidOperationException>(() => engine.Evaluate("it.next()"));
        Assert.Contains("step limit", error.Message);
        Assert.True(engine.Evaluate("it.next().done && !cleaned").ToBoolean());
    }

    [Fact]
    public void ArrayDestructuringConsumesOnlyRequestedValuesAndClosesTheGenerator()
    {
        Assert.Equal("[1,true]", new JsEngine().Evaluate("""
            let closed = false;
            function* g() { try { yield* arguments; throw 1; } finally { closed = true; } }
            const [a] = g(1, 2); JSON.stringify([a, closed]);
            """).ToJsString());
    }

    [Theory]
    [InlineData("for (const x of {}) {}")]
    [InlineData("for (const x of { [Symbol.iterator]() { return 0; } }) {}")]
    [InlineData("for (const x of { [Symbol.iterator]() { return {next() { return 3; }}; } }) {}")]
    [InlineData("function* g() { yield i.next(); } const i = g(); i.next();")]
    public void InvalidIteratorsAndGeneratorReentryThrowTypeErrors(string source) =>
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => new JsEngine().Evaluate(source)).ErrorName);

    [Theory]
    [InlineData("function* g() { while (true) yield 1; } const i=g(); i.next(); i.next(); i.next(); i.next();")]
    [InlineData("for (const x of [1, 2, 3, 4]) {}")]
    [InlineData("[...{ [Symbol.iterator]() { return this; }, next() { return {value:1}; } }];")]
    public void NestedNextCallsAndIteratorConsumersShareTheExecutionBudget(string script)
    {
        var engine = new JsEngine(new JsEngineOptions { MaximumLoopIterations = 3 });
        Assert.Throws<InvalidOperationException>(() => engine.Evaluate(script));
        Assert.Equal(42d, engine.Evaluate("40+2").ToNumber());
    }
}

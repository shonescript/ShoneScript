// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneCs.Tests;

public sealed class CSharpEngineTests
{
    [Fact]
    public async Task EvaluatesFormulaWithDefaultImports()
    {
        var engine = new CSharpEngine();
        var result = await engine.EvaluateFormulaAsync("Enumerable.Range(1, 6).Sum() * 2");

        Assert.Equal(42, Assert.IsType<int>(result));
    }

    [Fact]
    public async Task EvaluatesFormulaWithHostGlobals()
    {
        var engine = new CSharpEngine();
        var result = await engine.EvaluateAsync("Quantity * UnitPrice", new FormulaGlobals(6, 7));

        Assert.Equal(42, Assert.IsType<int>(result));
    }

    [Fact]
    public async Task ExecutesParsedFormulaRepeatedlyWithFreshLocals()
    {
        var engine = new CSharpEngine();
        var formula = engine.ParseFormula("var value = 40; value += 2; value");

        Assert.Equal(42, Assert.IsType<int>(await engine.ExecuteAsync(formula)));
        Assert.Equal(42, Assert.IsType<int>(await engine.ExecuteAsync(formula)));
    }

    [Fact]
    public void RestrictedSessionPersistsVariablesAndExposesOnlyBrowserFacade()
    {
        var title = "start";
        var logs = new List<(string Level, string Message)>();
        var session = new CSharpEngine().CreateRestrictedSession(() => title, value => title = value,
            () => "https://example.test/", (level, message) => logs.Add((level, message)));

        session.Execute("var count = 40; count += 2; window.document.title = \"42\"; console.info(window.location.href);", 200, default);
        var result = session.Execute("count + 1", 50, default);

        Assert.Equal(43, Assert.IsType<int>(result));
        Assert.Equal("42", title);
        Assert.Equal([("info", "https://example.test/")], logs);
    }

    [Theory]
    [InlineData("#r \"System.IO\"")]
    [InlineData("#load \"other.csx\"")]
    [InlineData("System.IO.File.ReadAllText(\"x\")")]
    [InlineData("window.GetType()")]
    [InlineData("while (true) { }")]
    [InlineData("window.location.href = \"changed\"")]
    public void RestrictedSessionRejectsDirectivesClrAndUnsupportedSyntax(string source)
    {
        var session = new CSharpEngine().CreateRestrictedSession(() => "", _ => { }, () => "", (_, _) => { });
        Assert.Throws<SharpCompilationException>(() => session.Execute(source, 100, default));
    }

    [Fact]
    public void RestrictedSessionSupportsExplicitPrimitiveTypesAndMultipleConsoleArguments()
    {
        var messages = new List<string>();
        var session = new CSharpEngine().CreateRestrictedSession(() => "", _ => { }, () => "", (_, message) => messages.Add(message));

        session.Execute("int value = 42; string label = \"answer\"; console.log(label, value);", 100, default);

        Assert.Equal(["answer 42"], messages);
    }

    [Fact]
    public void RestrictedSessionEnforcesBudgetAndCancellation()
    {
        var session = new CSharpEngine().CreateRestrictedSession(() => "", _ => { }, () => "", (_, _) => { });
        Assert.Throws<TimeoutException>(() => session.Execute("1 + 2", 1, default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => session.Execute("1", 100, cancelled.Token));
    }

    [Fact]
    public async Task ExecutesProgramInItsOwnCollectibleLoadContext()
    {
        const string source = """
            using System.Reflection;
            using System.Runtime.Loader;

            var context = AssemblyLoadContext.GetLoadContext(Assembly.GetExecutingAssembly());
            return context?.IsCollectible == true ? 42 : 1;
            """;
        var engine = new CSharpEngine();
        var result = await engine.ExecuteProgramAsync(source);

        Assert.Equal(new SingleFileExecutionResult(42, null), result);
    }

    [Fact]
    public async Task ExecutesSingleFileWithArgumentsAndAsyncExitCode()
    {
        const string source = """
            using System.Threading.Tasks;

            await Task.Yield();
            return int.Parse(args[0]) + int.Parse(args[1]);
            """;
        var directory = Directory.CreateTempSubdirectory("shone-cs-tests-");
        try
        {
            var path = Path.Combine(directory.FullName, "Add.cs");
            await File.WriteAllTextAsync(path, source);
            var result = await new CSharpEngine().ExecuteSingleFileAsync(path, ["40", "2"]);

            Assert.Equal(new SingleFileExecutionResult(42, null), result);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

public sealed record FormulaGlobals(int Quantity, int UnitPrice);

// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT
using ShoneJs.Parsing;
using ShoneProlog.Parsing;
using ShoneProlog.Runtime;

namespace ShoneProlog;

public sealed class PrologOptions
{
    public int MaximumParseDepth { get; init; } = 512;
    public int MaximumSearchDepth { get; init; } = 10_000;
    public int MaximumSolutions { get; init; } = 1_000;
    public int MaximumExecutionSteps { get; init; } = 1_000_000;
    public CancellationToken CancellationToken { get; init; }
}

public sealed record PrologProgram(IReadOnlyList<PrologClause> Clauses, string? FileName = null);
public sealed record PrologQuery(IReadOnlyList<PrologGoal> Goals, IReadOnlyList<string> Variables, string? FileName = null);
public sealed record PrologScript(PrologProgram Program, PrologQuery Query, string? FileName = null);
internal sealed record PrologIncrementalScript(PrologProgram Program, PrologQuery? Query);
public sealed record PrologSolution(IReadOnlyDictionary<string, string> Bindings);
public sealed record PrologQueryResult(IReadOnlyList<PrologSolution> Solutions)
{
    public bool Succeeded => Solutions.Count != 0;
}

public sealed class PrologParseException(string message, SourceSpan span, string? fileName = null) : Exception(message)
{
    public SourceSpan Span { get; } = span;
    public SourcePosition Position => Span.Start;
    public int Line => Position.Line;
    public int Column => Position.Column;
    public string? FileName { get; } = fileName;
}

public sealed class PrologRuntimeException(string message) : Exception(message);

public sealed class PrologEngine
{
    private readonly PrologOptions _options;
    private readonly Dictionary<(string Name, int Arity), Func<string>?> _hostPredicates = [];
    private PrologProgram _program = new([]);

    public PrologEngine(PrologOptions? options = null)
    {
        _options = options ?? new();
        ArgumentOutOfRangeException.ThrowIfNegative(_options.MaximumParseDepth, nameof(PrologOptions.MaximumParseDepth));
        ArgumentOutOfRangeException.ThrowIfNegative(_options.MaximumSearchDepth, nameof(PrologOptions.MaximumSearchDepth));
        ArgumentOutOfRangeException.ThrowIfNegative(_options.MaximumSolutions, nameof(PrologOptions.MaximumSolutions));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaximumExecutionSteps, nameof(PrologOptions.MaximumExecutionSteps));
    }

    public PrologProgram ParseProgram(string source, string? fileName = null) => new PrologParser(source, fileName, _options.MaximumParseDepth).ParseProgram();
    public PrologQuery ParseQuery(string source, string? fileName = null) => new PrologParser(source, fileName, _options.MaximumParseDepth).ParseQuery();
    public PrologScript ParseScript(string source, string? fileName = null) => new PrologParser(source, fileName, _options.MaximumParseDepth).ParseScript();
    private PrologIncrementalScript ParseIncrementalScript(string source, string? fileName) => new PrologParser(source, fileName, _options.MaximumParseDepth).ParseIncrementalScript();

    public void Load(string source, string? fileName = null) => Load(ParseProgram(source, fileName));
    public void Load(PrologProgram program) => _program = program ?? throw new ArgumentNullException(nameof(program));

    public PrologQueryResult Execute(PrologScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return Run(script.Program.Clauses.Count == 0 ? _program : script.Program, script.Query, _options.CancellationToken);
    }

    public PrologQueryResult Execute(PrologQuery query) => Query(query);
    public PrologQueryResult Execute(string source, string? fileName = null) => Execute(ParseScript(source, fileName));

    public void RegisterReader(string name, Func<string> read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(read);
        RegisterHost(name, 1, read, null);
    }

    public void RegisterAction(string name, Action<string> action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);
        RegisterHost(name, 1, null, action);
    }

    public PrologQueryResult ExecuteIncremental(string source, string label, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(label);
        token.ThrowIfCancellationRequested();
        PrologIncrementalScript script = ParseIncrementalScript(source, label);
        token.ThrowIfCancellationRequested();
        if (script.Program.Clauses.Count != 0)
            _program = new(_program.Clauses.Concat(script.Program.Clauses).ToArray(), label);
        return script.Query is null ? new([]) : Run(_program, script.Query, token);
    }

    private void RegisterHost(string name, int arity, Func<string>? reader, Action<string>? action)
    {
        var key = (name, arity);
        if (_hostPredicates.ContainsKey(key)) throw new InvalidOperationException($"Host predicate '{name}/{arity}' is already registered.");
        _hostPredicates.Add(key, reader);
        if (action is not null) _hostActions.Add(key, action);
    }

    private readonly Dictionary<(string Name, int Arity), Action<string>> _hostActions = [];
    public PrologQueryResult Evaluate(string source, string? fileName = null) => Execute(source, fileName);

    public PrologQueryResult Query(string source) => Query(ParseQuery(source));
    public PrologQueryResult Query(PrologQuery query) => Run(_program, query, _options.CancellationToken);

    private PrologQueryResult Run(PrologProgram program, PrologQuery query, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(query);
        token.ThrowIfCancellationRequested();
        if (_options.MaximumSolutions == 0) return new([]);
        var predicates = program.Clauses.GroupBy(c => (c.Head.Name, c.Head.Arguments.Count))
            .ToDictionary(group => group.Key, group => group.ToArray());
        var variables = new Dictionary<string, Variable>(StringComparer.Ordinal);
        foreach (var variable in query.Goals.SelectMany(g => g.Variables))
            if (variable.Name != "_") variables.TryAdd(variable.Name, variable);
        var answers = new List<PrologSolution>();
        var committedActions = new List<(Action<string> Action, string Argument)>();
        foreach (Bindings env in Solve(query.Goals, predicates, token, committedActions))
        {
            var formatted = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in query.Variables)
                if (variables.TryGetValue(name, out var variable)) formatted[name] = TermFormatter.Format(variable, env);
            answers.Add(new(formatted));
            foreach (var effect in committedActions)
            {
                token.ThrowIfCancellationRequested();
                effect.Action(effect.Argument);
                token.ThrowIfCancellationRequested();
            }
            if (committedActions.Count != 0 || answers.Count >= _options.MaximumSolutions) break;
        }
        return new(answers);
    }

    private sealed record PendingGoal(PrologGoal Goal, PendingGoal? Next, int CutBoundary);
    private sealed record ClauseChoice(IReadOnlyList<PrologClause> Clauses, int NextClause, PendingGoal Goal, int Depth, int Mark, int EffectMark = 0);
    private sealed class Search
    {
        public Stack<ClauseChoice> Choices { get; } = new();
        public PendingGoal? Goals { get; set; }
        public int Depth { get; set; }
    }
    private sealed record NegationFrame(Search Parent, int Mark, int EffectMark);

    private IEnumerable<Bindings> Solve(IReadOnlyList<PrologGoal> query, Dictionary<(string, int), PrologClause[]> predicates, CancellationToken token, List<(Action<string> Action, string Argument)> effects)
    {
        // A single binding trail serves all branches; choice points and negation
        // frames restore it to the mark captured before entering that branch.
        var remainingSteps = _options.MaximumExecutionSteps;
        var env = new Bindings(Tick);
        var frames = new Stack<NegationFrame>();
        var search = new Search { Goals = Prepend(query, null, 0) };
        bool backtrack = false;
        while (true)
        {
            Tick();
            if (backtrack)
            {
                if (search.Choices.TryPop(out var choice))
                {
                    env.Restore(choice.Mark);
                    RestoreEffects(choice.EffectMark);
                    backtrack = !TryClause(choice);
                    continue;
                }
                if (!frames.TryPop(out var frame)) yield break;
                // Exhausting the inner search makes negation succeed.
                env.Restore(frame.Mark);
                RestoreEffects(frame.EffectMark);
                search = frame.Parent;
                backtrack = false;
                continue;
            }

            if (search.Depth > _options.MaximumSearchDepth)
                throw new PrologRuntimeException("Maximum search depth exceeded.");
            if (search.Goals is not { } current)
            {
                if (frames.TryPop(out var frame))
                {
                    // A single inner solution is enough to make negation fail.
                    env.Restore(frame.Mark);
                    RestoreEffects(frame.EffectMark);
                    search = frame.Parent;
                }
                else yield return env;
                backtrack = true;
                continue;
            }

            search.Goals = current.Next;
            int depth = search.Depth++;
            switch (current.Goal)
            {
                case CutGoal:
                    while (search.Choices.Count > current.CutBoundary) search.Choices.Pop();
                    break;
                case NegationGoal negation:
                    frames.Push(new(search, env.Mark, effects.Count));
                    search = new Search { Goals = new(negation.Goal, null, 0), Depth = search.Depth };
                    break;
                case UnificationGoal unification:
                    backtrack = !Unifier.Unify(unification.Left, unification.Right, env);
                    break;
                case ComparisonGoal comparison:
                    backtrack = !EvaluateComparison(comparison, env);
                    break;
                case CallGoal { Name: "true", Arguments.Count: 0 }:
                    break;
                case CallGoal { Name: "fail", Arguments.Count: 0 }:
                    backtrack = true;
                    break;
                case CallGoal call:
                    var key = (call.Name, call.Arguments.Count);
                    if (_hostPredicates.TryGetValue(key, out var reader))
                    {
                        Tick();
                        if (reader is not null)
                        {
                            string value = reader();
                            token.ThrowIfCancellationRequested();
                            backtrack = !Unifier.Unify(call.Arguments[0], ToTerm(value), env);
                        }
                        else if (_hostActions.TryGetValue(key, out var action))
                        {
                            string argument = FormatHostArgument(call.Arguments[0], env);
                            effects.Add((action, argument));
                        }
                        else backtrack = true;
                    }
                    else backtrack = !predicates.TryGetValue(key, out var candidates) ||
                        !TryClause(new(candidates, 0, current, depth, env.Mark));
                    break;
                default:
                    throw new PrologRuntimeException("Unsupported goal.");
            }
        }

        bool TryClause(ClauseChoice choice)
        {
            var call = (CallGoal)choice.Goal.Goal;
            for (int i = choice.NextClause; i < choice.Clauses.Count; i++)
            {
                Tick();
                var fresh = choice.Clauses[i].Fresh();
                bool matches = true;
                for (int j = 0; j < call.Arguments.Count; j++)
                    if (!Unifier.Unify(call.Arguments[j], fresh.Head.Arguments[j], env)) { matches = false; break; }
                if (!matches) { env.Restore(choice.Mark); continue; }
                int boundary = search.Choices.Count;
                if (i + 1 < choice.Clauses.Count) search.Choices.Push(choice with { NextClause = i + 1, EffectMark = effects.Count });
                search.Goals = Prepend(fresh.Body, choice.Goal.Next, boundary);
                search.Depth = choice.Depth + 1;
                return true;
            }
            return false;
        }

        void Tick()
        {
            token.ThrowIfCancellationRequested();
            if (remainingSteps-- <= 0) throw new PrologRuntimeException("Maximum Prolog execution steps exceeded.");
        }

        void RestoreEffects(int mark)
        {
            if (effects.Count > mark) effects.RemoveRange(mark, effects.Count - mark);
        }
    }

    private static Term ToTerm(string value) => new AtomTerm(value);

    private static string FormatHostArgument(Term term, Bindings env) => env.Dereference(term) switch
    {
        AtomTerm atom => atom.Name,
        NumberTerm number => number.Value.ToString("G", System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new PrologRuntimeException("Host actions accept only instantiated atoms or numbers.")
    };

    private static PendingGoal? Prepend(IReadOnlyList<PrologGoal> goals, PendingGoal? tail, int cutBoundary)
    {
        for (int i = goals.Count - 1; i >= 0; i--) tail = new(goals[i], tail, cutBoundary);
        return tail;
    }

    private static bool EvaluateComparison(ComparisonGoal comparison, Bindings env)
    {
        if (comparison.Operator == "=") return Unifier.Unify(comparison.Left, comparison.Right, env);
        if (comparison.Operator == "is")
            return Unifier.Unify(comparison.Left, new NumberTerm(Arithmetic.Evaluate(comparison.Right, env)), env);
        double left = Arithmetic.Evaluate(comparison.Left, env), right = Arithmetic.Evaluate(comparison.Right, env);
        return comparison.Operator switch
        {
            "=:=" => left == right, "=\\=" => left != right, "<" => left < right,
            "=<" => left <= right, ">" => left > right, ">=" => left >= right,
            _ => throw new PrologRuntimeException($"Unsupported comparison '{comparison.Operator}'.")
        };
    }
}

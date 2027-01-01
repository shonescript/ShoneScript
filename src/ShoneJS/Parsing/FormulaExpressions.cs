// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Text;

namespace ShoneJs.Parsing;

/// <summary>Rewrites Shone.Jaunt formula expressions into ordinary JavaScript.</summary>
internal static class FormulaExpressions
{
    private readonly record struct Candidate(TokenKind Kind, int Start, int End);

    public static string Rewrite(string source)
    {
        if (string.IsNullOrEmpty(source) ||
            !(source.Contains("if", StringComparison.Ordinal) || source.Contains("else", StringComparison.Ordinal) ||
              source.Contains("switch", StringComparison.Ordinal) || source.Contains("for", StringComparison.Ordinal)))
            return source;
        try
        {
            var tokens = new Lexer(source).Scan();
            var candidates = FindCandidates(tokens, source);
            if (candidates.Count == 0) return source;
            var outer = candidates.Where(candidate => !candidates.Any(parent =>
                parent.Start < candidate.Start && parent.End >= candidate.End)).ToList();
            outer.Sort((left, right) => right.Start.CompareTo(left.Start));
            var output = new StringBuilder(source);
            foreach (var candidate in outer)
            {
                var replacement = RewriteCandidate(source[candidate.Start..candidate.End], candidate.Kind);
                if (replacement is null) continue;
                output.Remove(candidate.Start, candidate.End - candidate.Start);
                output.Insert(candidate.Start, replacement);
            }
            return output.ToString();
        }
        catch (JsSyntaxException)
        {
            return source;
        }
    }

    private static List<Candidate> FindCandidates(IReadOnlyList<Token> tokens, string source)
    {
        var result = new List<Candidate>();
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            var kind = tokens[i].Kind;
            if (kind is not (TokenKind.If or TokenKind.Else or TokenKind.For or TokenKind.Switch) ||
                tokens[i + 1].Kind != TokenKind.LeftParen)
                continue;
            var depth = 0;
            var close = -1;
            for (var j = i + 1; j < tokens.Count; j++)
            {
                if (tokens[j].Kind == TokenKind.LeftParen) depth++;
                else if (tokens[j].Kind == TokenKind.RightParen && --depth == 0)
                {
                    close = j;
                    break;
                }
            }
            if (close < 0) continue;
            var inner = tokens.Skip(i + 2).Take(close - i - 2).ToArray();
            if (LooksLikeFormula(inner, kind, source))
                result.Add(new Candidate(kind, tokens[i].Offset, tokens[close].End.Offset));
        }
        return result;
    }

    private static bool LooksLikeFormula(IReadOnlyList<Token> inner, TokenKind kind, string source)
    {
        var separators = TopLevel(inner, TokenKind.Semicolon);
        if (kind is TokenKind.If or TokenKind.Else) return separators.Count is 1 or 2;
        if (kind == TokenKind.For)
        {
            if (separators.Count != 1) return false;
            var head = Slice(source, inner[0].Offset, inner[separators[0]].Offset);
            return FindTopLevelWord(head, "in", out _) || FindTopLevelWord(head, "of", out _);
        }
        return kind == TokenKind.Switch && separators.Count > 0 && TopLevel(inner, TokenKind.Colon).Count >= separators.Count;
    }

    private static string? RewriteCandidate(string text, TokenKind kind)
    {
        var tokens = new Lexer(text).Scan();
        var open = Array.FindIndex(tokens.ToArray(), token => token.Kind == TokenKind.LeftParen);
        var close = Array.FindIndex(tokens.ToArray(), open + 1, token => token.Kind == TokenKind.RightParen);
        if (open < 0 || close < 0) return null;
        var inner = tokens.Skip(open + 1).Take(close - open - 1).ToArray();
        var separators = TopLevel(inner, TokenKind.Semicolon);
        if (kind is TokenKind.If or TokenKind.Else)
        {
            if (separators.Count is not (1 or 2)) return null;
            var parts = Split(text, inner, separators);
            var test = Rewrite(parts[0]);
            var yes = Rewrite(parts[1]);
            var no = parts.Count == 3 ? Rewrite(parts[2]) : "undefined";
            return kind == TokenKind.If
                ? $"(({test}) ? ({yes}) : ({no}))"
                : $"(({test}) ? (undefined) : ({yes}))";
        }
        if (kind == TokenKind.For)
        {
            if (separators.Count != 1) return null;
            var parts = Split(text, inner, separators);
            var head = parts[0].Trim();
            var projection = Rewrite(parts[1]);
            var declaration = "";
            foreach (var keyword in new[] { "let", "const", "var" })
            {
                if (!head.StartsWith(keyword + " ", StringComparison.Ordinal)) continue;
                declaration = keyword + " ";
                head = head[(keyword.Length + 1)..].TrimStart();
                break;
            }
            if (!FindTopLevelWord(head, "in", out var inIndex) && !FindTopLevelWord(head, "of", out inIndex)) return null;
            var op = head.AsSpan(inIndex).TrimStart().StartsWith("in", StringComparison.Ordinal) ? "in" : "of";
            var binding = head[..inIndex].Trim();
            var iterable = Rewrite(head[(inIndex + op.Length)..].Trim());
            return $"(()=>{{const __shoneFormulaResult=[];for({declaration}{binding} {op} ({iterable}))__shoneFormulaResult.push(({projection}));return __shoneFormulaResult;}})()";
        }
        if (kind == TokenKind.Switch)
        {
            if (separators.Count == 0) return null;
            var parts = Split(text, inner, separators);
            var result = new StringBuilder($"(()=>{{const __shoneFormulaInput=({Rewrite(parts[0])});switch(__shoneFormulaInput){{");
            var hasDefault = false;
            for (var i = 1; i < parts.Count; i++)
            {
                var colon = FindTopLevelColon(parts[i]);
                if (colon < 0) return null;
                var key = parts[i][..colon].Trim();
                var body = Rewrite(parts[i][(colon + 1)..].Trim());
                if (key == "_") { result.Append($"default:return({body});"); hasDefault = true; }
                else result.Append($"case({Rewrite(key)}):return({body});");
            }
            if (!hasDefault) result.Append("default:return undefined;");
            result.Append("}})()");
            return result.ToString();
        }
        return null;
    }

    private static List<string> Split(string source, IReadOnlyList<Token> tokens, IReadOnlyList<int> separators)
    {
        var result = new List<string>(separators.Count + 1);
        var start = tokens.Count == 0 ? 0 : tokens[0].Offset;
        foreach (var separator in separators)
        {
            var offset = tokens[separator].Offset;
            result.Add(Slice(source, start, offset));
            start = tokens[separator].End.Offset;
        }
        var end = tokens.Count == 0 ? start : tokens[^1].End.Offset;
        result.Add(Slice(source, start, end));
        return result;
    }

    private static int FindTopLevelColon(string source)
    {
        var tokens = new Lexer(source).Scan();
        var indexes = TopLevel(tokens.Take(tokens.Count - 1).ToArray(), TokenKind.Colon);
        return indexes.Count == 0 ? -1 : tokens[indexes[0]].Offset;
    }

    private static List<int> TopLevel(IReadOnlyList<Token> tokens, TokenKind kind)
    {
        var result = new List<int>();
        var parens = 0;
        var brackets = 0;
        var braces = 0;
        var conditional = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            switch (tokens[i].Kind)
            {
                case TokenKind.LeftParen: parens++; break;
                case TokenKind.RightParen: parens--; break;
                case TokenKind.LeftBracket: brackets++; break;
                case TokenKind.RightBracket: brackets--; break;
                case TokenKind.LeftBrace: braces++; break;
                case TokenKind.RightBrace: braces--; break;
                case TokenKind.Question when parens == 0 && brackets == 0 && braces == 0: conditional++; break;
                case TokenKind.Colon when parens == 0 && brackets == 0 && braces == 0 && conditional > 0: conditional--; break;
            }
            if (parens == 0 && brackets == 0 && braces == 0 && conditional == 0 && tokens[i].Kind == kind)
                result.Add(i);
        }
        return result;
    }

    private static bool FindTopLevelWord(string source, string word, out int index)
    {
        var tokens = new Lexer(source).Scan();
        var parens = 0;
        var brackets = 0;
        var braces = 0;
        foreach (var token in tokens)
        {
            if (parens == 0 && brackets == 0 && braces == 0 &&
                (token.Kind is TokenKind.Identifier or TokenKind.In) && token.Text == word)
            {
                index = token.Offset;
                return true;
            }
            switch (token.Kind)
            {
                case TokenKind.LeftParen: parens++; break;
                case TokenKind.RightParen: parens--; break;
                case TokenKind.LeftBracket: brackets++; break;
                case TokenKind.RightBracket: brackets--; break;
                case TokenKind.LeftBrace: braces++; break;
                case TokenKind.RightBrace: braces--; break;
            }
        }
        index = -1;
        return false;
    }

    private static string Slice(string source, int start, int end) => start >= end ? string.Empty : source[start..end];
}



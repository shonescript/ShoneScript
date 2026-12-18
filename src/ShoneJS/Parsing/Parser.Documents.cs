// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Parsing;

public sealed partial class Parser
{
    private bool IsDocumentType(Token token) => token.Kind == TokenKind.String ||
        (token.Kind is TokenKind.Identifier or TokenKind.Undefined && !IsReserved(token.Text));

    private static bool IsDocumentName(Token token) => token.Kind == TokenKind.String || IsIdentifierName(token);

    private bool IsDocumentLiteralAhead(bool allowLineBreakBeforeBrace = false)
    {
        if (!IsDocumentType(Current)) return false;
        var next = PeekToken(1);
        if (next.Kind != TokenKind.Dot)
        {
            if (next.Kind == TokenKind.LeftBrace) return allowLineBreakBeforeBrace || IsSameDocumentLine(Current, next);
            return IsDocumentCliPropertyAt(1);
        }

        var nameOrValue = PeekToken(2);
        if (nameOrValue.Kind == TokenKind.String && IsSameDocumentLine(next, nameOrValue))
            return true;
        return IsDocumentName(nameOrValue) &&
            HasNamedDocumentBody(nameOrValue, PeekToken(3), allowLineBreakBeforeBrace);
    }

    private static bool HasNamedDocumentBody(Token name, Token body, bool allowLineBreakBeforeBrace) =>
        body.Kind == TokenKind.LeftBrace && (allowLineBreakBeforeBrace || IsSameDocumentLine(name, body)) ||
        body.Kind == TokenKind.String && IsSameDocumentLine(name, body);

    // A line break can terminate an ordinary expression statement.
    private static bool IsSameDocumentLine(Token previous, Token next) =>
        !next.HasLineTerminatorBefore && next.Line == previous.End.Line;

    private bool IsDocumentPropertyAhead() => IsDocumentName(Current) &&
        PeekToken(1).Kind is TokenKind.Colon or TokenKind.String;

    private bool IsDocumentCliPropertyAt(int offset) => PeekToken(offset).Kind == TokenKind.Identifier &&
        PeekToken(offset + 1).Kind == TokenKind.String && IsSameDocumentLine(PeekToken(offset), PeekToken(offset + 1));

    private DocumentExpr DocumentLiteral(Token type, bool allowLineBreakBeforeBrace = false)
    {
        EnterParse();
        try
        {
            var typeName = ReadDocumentName(type);
            string? name = null;
            if (Match(TokenKind.Dot))
            {
                // A quoted name is followed by a body. A lone string after the dot is the value.
                if (Current.Kind != TokenKind.String || HasNamedDocumentBody(Current, PeekToken(1), allowLineBreakBeforeBrace))
                    name = ReadDocumentName(Take());
                if (Current.Kind == TokenKind.String)
                    return new DocumentExpr(typeName, name, [new("value", ReadDocumentStringValue())]) { Span = SpanFrom(type.Start) };
            }
            List<DocumentEntry> entries = [];
            while (IsDocumentCliPropertyAt(0))
            {
                var key = Take();
                entries.Add(new DocumentEntry(key.Text, ReadDocumentStringValue()));
            }
            if (Current.Kind != TokenKind.LeftBrace)
                return new DocumentExpr(typeName, name, entries) { Span = SpanFrom(type.Start) };

            Take();
            if (Current.Kind != TokenKind.RightBrace)
            {
                var child = IsDocumentLiteralAhead(allowLineBreakBeforeBrace: true);
                if (!child && !IsDocumentPropertyAhead())
                {
                    // A bare expression is the entire body, with an optional trailing comma.
                    entries.Add(new DocumentEntry("value", ExpressionWithIn(1)));
                    Match(TokenKind.Comma);
                }
                else
                {
                    while (true)
                    {
                        entries.Add(child ? new DocumentEntry(null, DocumentLiteral(Take(), allowLineBreakBeforeBrace: true)) : ReadDocumentProperty());
                        if (Current.Kind == TokenKind.RightBrace) break;
                        if (Match(TokenKind.Comma) || Match(TokenKind.Semicolon))
                        {
                            if (Current.Kind == TokenKind.RightBrace) break;
                            child = IsDocumentLiteralAhead(allowLineBreakBeforeBrace: true);
                            continue;
                        }
                        break;
                    }
                }
            }
            Need(TokenKind.RightBrace);
            return new DocumentExpr(typeName, name, entries) { Span = SpanFrom(type.Start) };
        }
        finally { _parseDepth--; }
    }

    private DocumentEntry ReadDocumentProperty()
    {
        var key = Take();
        var property = ReadDocumentName(key);
        if (property == "children") throw Error("'children' is reserved for document child nodes", key);
        var value = Match(TokenKind.Colon) ? ExpressionWithIn(1) : ReadDocumentStringValue();
        return new DocumentEntry(property, value);
    }

    private string ReadDocumentName(Token token)
    {
        if (!IsDocumentName(token)) throw Error("Expected a document name or property key", token);
        if (token.Kind == TokenKind.String) ValidateString(token);
        return token.Text;
    }

    private LiteralExpr ReadDocumentStringValue()
    {
        if (Current.Kind != TokenKind.String) throw Error("Expected ':' or a string property value", Current);
        var token = Take();
        return StringLiteral(token) with { Span = token.Span };
    }
}

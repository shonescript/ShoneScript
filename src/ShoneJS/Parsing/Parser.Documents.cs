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
        var last = Current;
        if (!IsDocumentType(last)) return false;
        var body = PeekToken(1);
        var named = body.Kind == TokenKind.Dot;
        if (named)
        {
            last = PeekToken(2);
            if (!IsDocumentName(last)) return false;
            body = PeekToken(3);
        }
        // A line break can terminate an ordinary expression statement.
        var sameLine = !body.HasLineTerminatorBefore && body.Line == last.End.Line;
        return body.Kind == TokenKind.LeftBrace && (sameLine || allowLineBreakBeforeBrace) ||
            named && body.Kind == TokenKind.String && sameLine;
    }

    private bool IsDocumentPropertyAhead() => IsDocumentName(Current) &&
        PeekToken(1).Kind is TokenKind.Colon or TokenKind.String;

    private DocumentExpr DocumentLiteral(Token type)
    {
        EnterParse();
        try
        {
            var typeName = ReadDocumentName(type);
            var name = Match(TokenKind.Dot) ? ReadDocumentName(Take()) : null;
            if (name is not null && Current.Kind == TokenKind.String)
                return new DocumentExpr(typeName, name, [new("value", ReadDocumentStringValue())]) { Span = SpanFrom(type.Start) };
            Need(TokenKind.LeftBrace);

            List<DocumentEntry> entries = [];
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
                        entries.Add(child ? new DocumentEntry(null, DocumentLiteral(Take())) : ReadDocumentProperty());
                        if (!Match(TokenKind.Comma) || Current.Kind == TokenKind.RightBrace) break;
                        child = IsDocumentLiteralAhead(allowLineBreakBeforeBrace: true);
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

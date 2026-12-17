// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Parsing;

public sealed partial class Parser
{
    private bool IsDocumentType(Token token) => token.Kind == TokenKind.String ||
        (token.Kind is TokenKind.Identifier or TokenKind.Undefined && !IsReserved(token.Text));

    private static bool IsDocumentName(Token token) => token.Kind == TokenKind.String || IsIdentifierName(token);

    private bool IsDocumentLiteralAhead()
    {
        var last = Current;
        if (!IsDocumentType(last)) return false;
        var open = PeekToken(1);
        if (open.Kind == TokenKind.Dot)
        {
            last = PeekToken(2);
            if (!IsDocumentName(last)) return false;
            open = PeekToken(3);
        }
        // A line break before the brace can terminate an ordinary expression statement.
        return open.Kind == TokenKind.LeftBrace && !open.HasLineTerminatorBefore && open.Line == last.End.Line;
    }

    private DocumentExpr DocumentLiteral(Token type)
    {
        EnterParse();
        try
        {
            var typeName = ReadDocumentName(type);
            var name = Match(TokenKind.Dot) ? ReadDocumentName(Take()) : null;
            if (Current.Kind == TokenKind.Dot) throw Error("A document node allows only one name", Current);
            Need(TokenKind.LeftBrace);

            List<DocumentEntry> entries = [];
            while (Current.Kind != TokenKind.RightBrace)
            {
                var key = Take();
                if (Current.Kind is TokenKind.LeftBrace or TokenKind.Dot && IsDocumentType(key))
                {
                    entries.Add(new DocumentEntry(null, DocumentLiteral(key)));
                }
                else
                {
                    var property = ReadDocumentName(key);
                    if (property == "children") throw Error("'children' is reserved for document child nodes", key);
                    var value = Match(TokenKind.Colon) ? ExpressionWithIn(1) : ReadDocumentStringValue();
                    entries.Add(new DocumentEntry(property, value));
                }
                if (!Match(TokenKind.Comma)) break;
            }
            Need(TokenKind.RightBrace);
            return new DocumentExpr(typeName, name, entries) { Span = SpanFrom(type.Start) };
        }
        finally { _parseDepth--; }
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

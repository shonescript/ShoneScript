// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public class WebsiteRegexTests
{
    [Fact]
    public void JQueryCommentPatternPreservesEscapedSlashesAndExecutes()
    {
        const string source = """
            var r = /\/\*[.\s\S]*\*\//g;
            var input = 'before/* first\r\n\u2028\uFEFF\u0085 second */after';
            var result = r.exec(input);
            result[0] === '/* first\r\n\u2028\uFEFF\u0085 second */' &&
                result.index === 6 && result.input === input &&
                r.lastIndex === input.length - 5 &&
                r.exec(input) === null && r.lastIndex === 0 &&
                r.source === '\\/\\*[.\\s\\S]*\\*\\/' && r.flags === 'g';
            """;

        var token = Assert.Single(new Lexer(source).Scan(), token => token.Kind == TokenKind.RegExp);
        Assert.Equal(@"\/\*[.\s\S]*\*\/", token.Text);
        Assert.Equal(@"/\/\*[.\s\S]*\*\//g", token.Raw);
        Assert.Equal("true", new JsEngine().Evaluate(source).ToJsString());
    }

    [Fact]
    public void CommentPatternsWorkThroughConstructorsMatchAndReplace()
    {
        Assert.Equal("true", new JsEngine().Evaluate("""
            var input = 'a/* one */b/* two\nthree */c';
            var literal = /\/\*[.\s\S]*?\*\//g;
            var constructed = new RegExp('\\/\\*[.\\s\\S]*?\\*\\/', 'g');
            var matches = input.match(literal);
            matches.length === 2 && matches[0] === '/* one */' &&
                matches[1] === '/* two\nthree */' &&
                input.replace(constructed, '') === 'abc' && constructed.lastIndex === 0 &&
                /\/\*[.\s\S]*\*\//.exec(input)[0] === '/* one */b/* two\nthree */';
            """).ToJsString());
    }

    [Theory]
    [InlineData(@"/[.\s\S]/")]
    [InlineData(@"/[.\S\s]/")]
    [InlineData(@"/[\S]/")]
    [InlineData(@"/[^\S]/")]
    [InlineData(@"/[a\S]/")]
    [InlineData(@"/[\S/]/")]
    [InlineData(@"/[\S\]]/")]
    [InlineData(@"/\/\*[.\s\S]*\*\//g")]
    public void ValidWebsitePatternsParseAndConstruct(string literal)
    {
        var engine = new JsEngine();
        engine.ParseScript("function probe() { return " + literal + "; }");
        engine.SetGlobal("pattern", JsValue.From(literal[1..literal.LastIndexOf('/')]));
        engine.SetGlobal("flags", JsValue.From(literal[(literal.LastIndexOf('/') + 1)..]));
        Assert.Equal("true", engine.Evaluate("new RegExp(pattern, flags) instanceof RegExp").ToJsString());
    }

    [Theory]
    [InlineData(@"[\S", "")]
    [InlineData(@"[.\s\S", "")]
    [InlineData(@"[z-a\S]", "")]
    [InlineData(@"[\S])", "")]
    [InlineData(@"[\S]**", "")]
    [InlineData(@"[\S]", "gg")]
    [InlineData(@"[\S]", "z")]
    public void InvalidWebsitePatternsKeepSyntaxErrors(string pattern, string flags)
    {
        var engine = new JsEngine();
        Assert.Throws<JsSyntaxException>(() => engine.ParseScript("function probe() { return /" + pattern + "/" + flags + "; }"));
        engine.SetGlobal("pattern", JsValue.From(pattern));
        engine.SetGlobal("flags", JsValue.From(flags));
        Assert.Equal("SyntaxError", engine.Evaluate("try { new RegExp(pattern, flags); 'accepted'; } catch (error) { error.name; }").ToJsString());
    }

    [Theory]
    [InlineData(@"/^<(\w+)\s*\/?>(?:<\/\1>|)$/", "<div></div>", "<div></span>")]
    [InlineData("""/require\(\s*(['"])([^'"]+)\1\s*\)/g""", "require('module')", "require('module\")")]
    [InlineData(@"/^<([a-z][^\/\0>:\x20\t\r\n\f]*)[\x20\t\r\n\f]*\/?>(?:<\/\1>|)$/i", "<DIV></div>", "<div></span>")]
    [InlineData("""/\.|\[(?:[^[\]]*|(["'])(?:(?!\1)[^\\]|\\.)*?\1)\]/""", "['a\\'b']", "[")]
    public void CachedWebsiteBackreferencesParseAndExecute(string literal, string matching, string missing)
    {
        var engine = new JsEngine();
        engine.ParseScript("function probe() { return " + literal + "; }");
        engine.SetGlobal("matching", JsValue.From(matching));
        engine.SetGlobal("missing", JsValue.From(missing));
        Assert.Equal("true", engine.Evaluate("var regex = " + literal + "; regex.test(matching) && (regex.lastIndex = 0, !regex.test(missing))").ToJsString());
    }

    [Theory]
    [InlineData(@"/^(a)\1$/", "aa", true)]
    [InlineData(@"/^(a)\1$/", "ab", false)]
    [InlineData(@"/^\1(a)$/", "a", true)]
    [InlineData(@"/^(a\1)$/", "a", true)]
    [InlineData(@"/^(a|(b))\2c$/", "ac", true)]
    [InlineData(@"/^(a|(b))\2c$/", "bbc", true)]
    [InlineData(@"/^(a)?\1$/", "", true)]
    [InlineData(@"/^(a)+\1$/", "aaa", true)]
    [InlineData(@"/^(a)\1{2}$/", "aaa", true)]
    [InlineData(@"/^(?!a(b))\1c$/", "c", true)]
    [InlineData(@"/^(a)\1$/i", "aA", true)]
    [InlineData(@"/^\2(a)(b)$/", "ab", true)]
    [InlineData(@"/^(a)(b)(c)(d)(e)(f)(g)(h)(i)(j)\10$/", "abcdefghijj", true)]
    [InlineData(@"/^\1$/", "\u0001", true)]
    [InlineData(@"/^\11$/", "\t", true)]
    [InlineData(@"/^\118$/", "\t8", true)]
    [InlineData(@"/^(a)\11$/", "a\t", true)]
    [InlineData(@"/^[\1]$/", "\u0001", true)]
    [InlineData(@"/^(a)[\1]$/", "a\u0001", true)]
    [InlineData(@"/^\377$/", "\u00FF", true)]
    [InlineData(@"/^\400$/", " 0", true)]
    [InlineData(@"/^\08\9$/", "\u000089", true)]
    [InlineData(@"/^\\1$/", @"\1", true)]
    public void NumericReferencesAndLegacyEscapesPreserveJavaScriptMatching(string literal, string input, bool expected)
    {
        var engine = new JsEngine();
        engine.SetGlobal("input", JsValue.From(input));
        Assert.Equal(expected, engine.Evaluate(literal + ".test(input)").ToBoolean());
    }

    [Theory]
    [InlineData(@"(a|(b))+\2", "bb")]
    [InlineData(@"(?:(a)?b)+\1", "abb")]
    [InlineData(@"(a\1)+", "a")]
    [InlineData(@"(?<name>a)(b)\1", "aba")]
    public void NumericReferencesWorkWithNamedAndRepeatedCaptures(string pattern, string input)
    {
        var engine = new JsEngine();
        Assert.NotNull(engine.ParseScript("var regex = /" + pattern + "/;"));
        engine.SetGlobal("pattern", JsValue.From(pattern));
        engine.SetGlobal("input", JsValue.From(input));
        Assert.Equal("accepted", engine.Evaluate("try { RegExp(pattern).test(input) ? 'accepted' : 'miss'; } catch (error) { error.name; }").ToJsString());
    }

    [Theory]
    [InlineData(@"\p{L}\2(a)", "u")]
    [InlineData(@"\p{L}\01", "u")]
    [InlineData(@"\p{L}[\1]", "u")]
    [InlineData(@"\p{L}\8", "v")]
    [InlineData(@"\p{L}\08", "v")]
    public void UnicodePatternsRejectLegacyDecimalEscapes(string pattern, string flags)
    {
        var engine = new JsEngine();
        Assert.Throws<JsSyntaxException>(() => engine.ParseScript("var regex = /" + pattern + "/" + flags + ";"));
        engine.SetGlobal("pattern", JsValue.From(pattern));
        engine.SetGlobal("flags", JsValue.From(flags));
        Assert.Equal("SyntaxError", engine.Evaluate("try { RegExp(pattern, flags); 'accepted'; } catch (error) { error.name; }").ToJsString());
    }

    [Fact]
    public void NumericReferencesPreserveCapturesReplacementAndSupportedUnicodeProperties()
    {
        Assert.Equal("true", new JsEngine().Evaluate("""
            var match = /^(a)?(b)\1\2$/.exec('bb');
            match.length === 3 && match[1] === undefined && match[2] === 'b' &&
                'aabb'.replace(/(a)\1(b)\2/, '$2$1') === 'ba' &&
                /^(\p{L})\1$/u.test('aa') && /^(\p{L})\1$/v.test('aa') &&
                /(?<name>a)/.test('a');
            """).ToJsString());
    }

    [Fact]
    public void NonWhitespaceClassUsesJavaScriptWhitespaceAtEveryUtf16Boundary()
    {
        const string whitespace = "\u0009\u000A\u000B\u000C\u000D\u0020\u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";
        var boundaries = new SortedSet<char> { '\u0000', '\uFFFF', '\u0085', '\uD800', '\uDFFF' };
        foreach (var ch in whitespace)
        {
            boundaries.Add((char)(ch - 1));
            boundaries.Add(ch);
            boundaries.Add((char)(ch + 1));
        }
        var engine = new JsEngine();
        engine.SetGlobal("whitespace", JsValue.From(whitespace));
        engine.SetGlobal("boundaries", JsValue.From(new string(boundaries.ToArray())));
        Assert.Equal("true", engine.Evaluate("""
            var correct = true;
            for (var i = 0; i < boundaries.length; i++) {
                var ch = boundaries[i];
                var isWhitespace = whitespace.indexOf(ch) >= 0;
                correct = correct && /^[\S]$/.test(ch) === !isWhitespace &&
                    /^[^\S]$/.test(ch) === isWhitespace &&
                    /^[.\s\S]$/.test(ch) && /^[.\S\s]$/.test(ch) &&
                    /^[a\S]$/.test(ch) === (!isWhitespace || ch === 'a') &&
                    /^[^\S\u0020]$/.test(ch) === (isWhitespace && ch !== ' ');
            }
            correct;
            """).ToJsString());
    }
}

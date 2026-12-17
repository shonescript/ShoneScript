// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Tests;

public sealed class UriBuiltinTests
{
    [Theory]
    [InlineData("encodeURI(\";/?:@&=+$,#-_.!~*'()[] %\")", ";/?:@&=+$,#-_.!~*'()%5B%5D%20%25")]
    [InlineData("encodeURIComponent(\";/?:@&=+$,#-_.!~*'()\")", "%3B%2F%3F%3A%40%26%3D%2B%24%2C%23-_.!~*'()")]
    [InlineData("encodeURIComponent('你😀')", "%E4%BD%A0%F0%9F%98%80")]
    [InlineData("decodeURIComponent('%E4%BD%A0%F0%9F%98%80%20+%2f%3F%23')", "你😀 +/?#")]
    [InlineData("decodeURI('%3b%2f%3F%3a%40%26%3D%2B%24%2C%23%25%5B%5D%20')", "%3b%2f%3F%3a%40%26%3D%2B%24%2C%23%[] ")]
    [InlineData("let fn=globalThis.decodeURIComponent; fn('%2520%00')", "%20\0")]
    [InlineData("escape(\"@*_+-./!~'() é你😀\")", "@*_+-./%21%7E%27%28%29%20%E9%u4F60%uD83D%uDE00")]
    [InlineData("unescape('%u4f60%uD83D%uDE00%E9+%uZZZZ%U1234%0%')", "你😀é+%uZZZZ%U1234%0%")]
    [InlineData("escape(unescape('%uD800'))", "%uD800")]
    [InlineData("decodeURIComponent(escape('abc%'))", "abc%")]
    [InlineData("encodeURI() + ':' + decodeURIComponent(null) + ':' + escape(42)", "undefined:null:42")]
    [InlineData("encodeURIComponent({toString(){return 'a+b'}})", "a%2Bb")]
    [InlineData("decodeURIComponent.name + ':' + escape.length", "decodeURIComponent:1")]
    [InlineData("let result; try { unescape(Symbol()) } catch(e) { result = e.name; } result", "TypeError")]
    public void UsesJavaScriptEscapingAndCoercion(string source, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToJsString());

    [Theory]
    [InlineData("decodeURIComponent('%')")]
    [InlineData("decodeURIComponent('%0g')")]
    [InlineData("decodeURIComponent('% 1')")]
    [InlineData("decodeURIComponent('%u1234')")]
    [InlineData("decodeURI('%C0%80')")]
    [InlineData("decodeURI('%E0%A4')")]
    [InlineData("decodeURI('%E2%28%A1')")]
    [InlineData("decodeURIComponent('%ED%A0%80')")]
    [InlineData("decodeURIComponent('%F4%90%80%80')")]
    [InlineData("encodeURI(unescape('%uD800'))")]
    [InlineData("encodeURIComponent(unescape('%uDC00'))")]
    public void MalformedInputThrowsCatchableUriError(string expression)
    {
        var script = "let caught = false; try { " + expression + " } catch(e) { caught = e instanceof URIError && e.name === 'URIError'; } caught";
        Assert.True(new JsEngine().Evaluate(script).ToBoolean());
    }
}

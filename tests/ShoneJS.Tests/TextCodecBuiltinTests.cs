// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Tests;

public sealed class TextCodecBuiltinTests
{
    [Theory]
    [InlineData("let e=new TextEncoder(); e.encoding + ':' + e.encode('A你😀').join()", "utf-8:65,228,189,160,240,159,152,128")]
    [InlineData("new TextEncoder().encodeInto('A😀B', new Uint8Array(5)).read", "3")]
    [InlineData("let a=new TextEncoder().encodeInto('A😀B', new Uint8Array(5)); a.read + ':' + a.written", "3:5")]
    [InlineData("new TextDecoder().decode(new TextEncoder().encode('hé😀'))", "hé😀")]
    [InlineData("new TextDecoder().decode(new Uint8Array([88,240,159,152,128,89]).subarray(1,5))", "😀")]
    [InlineData("let d=new TextDecoder(); d.decode(new Uint8Array([240,159]),{stream:true}) + d.decode(new Uint8Array([152,128]))", "😀")]
    [InlineData("new TextDecoder().decode(new Uint8Array([239,187,191,65]))", "A")]
    [InlineData("let d=new TextDecoder(); d.decode(new Uint8Array([239,187]),{stream:true}) + d.decode(new Uint8Array([191,65]))", "A")]
    [InlineData("new TextDecoder('utf8',{ignoreBOM:true}).decode(new Uint8Array([239,187,191,65]))", "\uFEFFA")]
    [InlineData("new TextDecoder().decode(new Uint8Array([255]))", "�")]
    [InlineData("new TextDecoder().decode(new ArrayBuffer(0))", "")]
    public void SupportsUtf8EncodingAndDecoding(string script, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(script).ToJsString());

    [Theory]
    [InlineData("let ok=false; try { new TextDecoder('utf-16') } catch(e) { ok=e.name==='RangeError' } ok")]
    [InlineData("let ok=false; try { new TextDecoder('utf-8',{fatal:true}).decode(new Uint8Array([255])) } catch(e) { ok=e.name==='TypeError' } ok")]
    public void RejectsUnsupportedEncodingAndFatalMalformedUtf8(string script) =>
        Assert.True(new JsEngine().Evaluate(script).ToBoolean());
}

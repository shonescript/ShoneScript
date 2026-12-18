// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJS.Tests;

public class StructuredCloneAndDataViewTests
{
    private static ShoneJs.JsEngine CreateEngine() => new(new() { EnableStructuredClone = true });

    [Fact]
    public void BareEngineOmitsHtmlCloneButRetainsStackCapture()
    {
        var engine = new ShoneJs.JsEngine();
        Assert.True(engine.Evaluate("!('structuredClone' in globalThis) && typeof Error.captureStackTrace === 'function'").ToBoolean());
    }

    [Theory]
    [InlineData("let b=new ArrayBuffer(8); let u=new Uint8Array(b,2,4); let d=new DataView(b,2,4); d.setUint16(0,258,true); d.getUint16(0,true)===258 && u[0]===2 && u[1]===1 && u.byteOffset===2 && d.byteLength===4 && b.byteLength===8")]
    [InlineData("let b=new ArrayBuffer(4); let d=new DataView(b); d.setInt32(0,-123456); d.getInt32(0)===-123456 && new Uint8Array(b)[0]===255")]
    [InlineData("let d=new DataView(new ArrayBuffer(8)); d.setBigUint64(0,18446744073709551615n,true); d.getBigUint64(0,true)===18446744073709551615n")]
    [InlineData("let a={}; a.self=a; let b=structuredClone(a); b!==a && b.self===b")]
    [InlineData("let b=new ArrayBuffer(4); let a=new Uint8Array(b); a[0]=11; let copy=structuredClone({a:a,b:b}); copy.a.buffer===copy.b && copy.a[0]===11 && copy.a.buffer!==b")]
    [InlineData("let x={v:1}; let a=[x,x]; let b=structuredClone(a); b[0]===b[1] && b[0]!==x")]
    [InlineData("let m=new Map(); m.set('self',m); let c=structuredClone(m); c!==m && c.get('self')===c && c.size===1")]
    [InlineData("let s=new Set(); s.add(s); let c=structuredClone(s); c!==s && c.has(c) && c.size===1")]
    [InlineData("let d=new Date(123456); let c=structuredClone(d); c!==d && c.getTime()===123456")]
    [InlineData("let r=/ab/gi; r.lastIndex=2; let c=structuredClone(r); c!==r && c.source==='ab' && c.flags==='gi' && c.lastIndex===0")]
    [InlineData("let n=0; let o={get x(){n++;return 4}}; let c=structuredClone(o); c.x===4 && n===1 && Object.keys(c).join()==='x'")]
    [InlineData("function capture(){let e={}; Error.captureStackTrace(e); return e.stack} capture().includes('capture')")]
    public void SupportsSharedDataViewsAndStructuredClone(string script) =>
        Assert.True(CreateEngine().Evaluate(script).ToBoolean());

    [Theory]
    [InlineData("structuredClone(function(){})")]
    [InlineData("structuredClone(Symbol('x'))")]
    [InlineData("new DataView(new ArrayBuffer(4)).getUint32(1)")]
    [InlineData("new DataView(new ArrayBuffer(4),5)")]
    public void RejectsUncloneableAndOutOfBoundsInputs(string script) =>
        Assert.Throws<ShoneJs.Runtime.JsException>(() => CreateEngine().Evaluate(script));

    [Fact]
    public void StructuredCloneEnforcesDepthLimit()
    {
        var script = "let root={}, node=root; for(let i=0;i<513;i++){node.next={}; node=node.next;} structuredClone(root)";
        var error = Assert.Throws<ShoneJs.Runtime.JsException>(() => CreateEngine().Evaluate(script));
        Assert.Equal("RangeError", error.ErrorName);
    }
}

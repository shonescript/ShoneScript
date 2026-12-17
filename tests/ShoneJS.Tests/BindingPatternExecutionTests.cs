using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class BindingPatternExecutionTests
{
    [Theory]
    [InlineData("let [a, , {x:y=2}, ...tail] = [1,0,{},3,4]; a+y+tail[1]", 7)]
    [InlineData("const {x: [a=3, b=a+1] = [], ...r} = {z:5}; a+b+r.z", 12)]
    [InlineData("var x, {a:b=2, c}={c:4}; b+c", 6)]
    [InlineData("let n=0; const [a=++n,b=++n,c=++n] = [null, 0]; n+c", 2)]
    [InlineData("let n=0; const {[++n]:a,...r}={1:5,2:7}; a+n+r[2]+Object.keys(r).length", 14)]
    [InlineData("let a=1; { let []=[], {}={}, {a:x}={a:5}; a+=x; } a", 6)]
    [InlineData("function f(){ if(false){var [a,b]=[];} return b === undefined ? 1:0; } f()", 1)]
    [InlineData("function f({x},[a=x,b=2]=[]) { function nested(z){} return x+a+b; } f({x:3})", 8)]
    [InlineData("(function([a],{x:y=a}){return y;})([7],{})", 7)]
    [InlineData("const f=([x],{a=x}={},...tail)=>x+a+tail.length; f([3],{},8)", 7)]
    [InlineData("function f(...[a,b,...rest]){return a+b+rest.length;} f(1,2,3)", 4)]
    [InlineData("const obj={m({x}){function inner(a){} return x;}}; obj.m({x:8})", 8)]
    [InlineData("class C { m({x}) { function inner(a){} return x; } } new C().m({x:7})", 7)]
    [InlineData("let result=0; try{throw {items:[5]};}catch({items:[value]}){result=value;} result", 5)]
    [InlineData("let f=[]; for(let [i,j]=[0,2];i<2;i++){f[i]=()=>i+j;} f[0]()+f[1]()", 5)]
    [InlineData("let s=0; for(const [a,{x:b=3}] of [[1,{}],[2,{x:4}]])s+=a+b; s", 10)]
    [InlineData("let f=[]; for(let {x} of [{x:2},{x:4}])f.push(()=>x); f[0]()+f[1]()", 6)]
    [InlineData("for(var [x,y] of [[1,2],[3,4]]){} x+y", 7)]
    [InlineData("let s=0; for(const {length} in {xy:0,abc:0})s+=length; s", 5)]
    [InlineData("let count=0; let o={get x(){count++;return 5;},y:1}; const {x,...r}=o; x+r.y+count", 7)]
    [InlineData("let o=Object.create({x:2}); o.y=4; Object.defineProperty(o,'z',{value:1}); const {x,...r}=o; x+r.y+Object.keys(r).length", 7)]
    [InlineData("const [a,...r]='😀ab'; a.length+r.length", 4)]
    [InlineData("let closed=0; const it={ [Symbol.iterator](){return this;}, next(){return {value:3};}, return(){closed++;return {};} }; let [a]=it; a+closed", 4)]
    [InlineData("let o={x:3}; o.x", 3)]
    [InlineData("const x=10; const o={x:3, 'y': 4, inner: {z:x}}; x+o.x+o.y+o.inner.z", 27)]
    [InlineData("let x,y,r; ({x=3,b:[y=x],...r}={b:[],z:4}); x+y+r.z", 10)]
    [InlineData("let obj={},r; [obj.x=3,...r]=[undefined,5]; obj.x+r[0]", 8)]
    [InlineData("let x, y, sum=0; for ([x,{y=3}] of [[1,{}],[2,{y:4}]]) sum+=x+y; sum", 10)]
    [InlineData("let x,r; for ({x=3,...r} of [{y:2}]){} x+r.y", 5)]
    [InlineData("let x, y; [[x,y]=[2,3]]=[]; x+y", 5)]
    [InlineData("let n=0; const it={ [Symbol.iterator](){return this;}, next(){return {get value(){return ++n;}};} }; let [,x]=it; x+n", 2)]
    [InlineData("let n=0; const it={ [Symbol.iterator](){return this;}, next(){return {value:null};}, return(){n++;throw 7;} }; try{let [{x}]=it;}catch(e){if(e.name==='TypeError')n++;} n", 2)]
    [InlineData("let n=0; let x=2; try{for(const {x} of [x]){}}catch(e){n=1;} n", 1)]
    public void BindsEachNameInOrder(string source, int expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("let [a=b,b=2]=[]", "ReferenceError")]
    [InlineData("let x=2; function f([a=x],x){return a;} f([],3)", "ReferenceError")]
    [InlineData("const [a,b]=[1,2]; b=3;", "TypeError")]
    [InlineData("let [] = {}", "TypeError")]
    [InlineData("let {} = null", "TypeError")]
    [InlineData("let [a] = missing", "ReferenceError")]
    public void PropagatesJavascriptErrors(string source, string error) =>
        Assert.Equal(error, Assert.Throws<JsException>(() => new JsEngine().Evaluate(source)).ErrorName);

    [Theory]
    [InlineData("let [x,y]=[]; let y;")]
    [InlineData("let [x,y]=[]; {var y;}")]
    [InlineData("const [...r=1]=[]")]
    [InlineData("const {...{x}}={}")]
    [InlineData("const {[key]}={}")]
    [InlineData("'use strict'; let [eval]=[]")]
    [InlineData("function f({x}){'use strict';}")]
    [InlineData("function f({x}){let x;}")]
    [InlineData("for (let [x];false;) {}")]
    [InlineData("for (let [x,y] of []) {var y;}")]
    [InlineData("try {} catch ({x,x}) {}")]
    [InlineData("let x; [...x,]=[]")]
    [InlineData("let x; ({...x,}={})")]
    [InlineData("let x; ({...x,y}={})")]
    [InlineData("let x; [1,x]=[]")]
    public void RejectsInvalidBindings(string source) =>
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));

    [Fact]
    public void HandlesAsyncParametersAndAwaitedInitializers()
    {
        var engine = new JsEngine();
        engine.Evaluate("let result; async function f({x}){let [a=await Promise.resolve(x)] = await Promise.resolve([]);return a;} f({x:5}).then(v=>result=v)");
        engine.DrainJobs();
        Assert.Equal(5, engine.Evaluate("result").ToNumber());
    }

    [Fact]
    public void ChargesArrayRestAndForInToIterationLimit()
    {
        var engine = new JsEngine(new JsEngineOptions { MaximumLoopIterations = 2 });
        Assert.Throws<InvalidOperationException>(() => engine.Evaluate("try{let [...r]=[1,2,3]}catch(e){}"));
        Assert.Throws<InvalidOperationException>(() => engine.Evaluate("for (const {length} in {a:1,b:2,c:3}) {}"));
    }

    [Fact]
    public void ChargesObjectRestAndElisionsToStepLimit()
    {
        var engine = new JsEngine();
        engine.Evaluate("let o={};for(let i=0;i<100;i++)o[i]=i;");
        engine.Options.MaximumSteps = 40;
        Assert.Throws<InvalidOperationException>(() => engine.Evaluate("try { let {...r}=o; } catch(e) {}"));
        Assert.Throws<InvalidOperationException>(() => engine.Evaluate("let [" + new string(',', 100) + "]=[]"));
    }
}

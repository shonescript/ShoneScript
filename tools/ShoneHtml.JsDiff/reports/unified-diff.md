# ClearScriptV8 / ShoneJs JavaScript 解析支持差异报告

- 生成时间（UTC）：2026-12-17 05:42:08
- ClearScript V8：7.5.1.1
- ShoneJs：1.0.0.0
- 探针库：ECMAScript + HTML5 feature probe library for ClearScriptV8 / ShoneJs parity checks. mode=parse checks parser support only; mode=run compares the completion value. surface=dom prepends corpus/dom-shim.js.

## 总览

| 指标 | 数量 |
| --- | ---: |
| 探针总数 | 104 |
| 双引擎一致 | 70 |
| 双引擎均拒绝 | 6 |
| **引擎差异合计** | **28** |
| 与规范不符（双引擎一致但结果错误） | 0 |

- 解析差异：3
- 执行差异：24
- 结果差异：1
- 错误类型差异：0
- 与规范不符：0

## 差异清单

### 解析差异（3）

| ID | 分组 | 特性 | V8 | ShoneJs | 说明 |
| --- | --- | --- | --- | --- | --- |
| ES-P022 | ECMAScript · 静态语法 | static class fields / static block | parse:OK | parse:SyntaxError | V8 parses, ShoneJs rejects: Static initialization blocks are not supported |
| ES-P029 | ECMAScript · 静态语法 | new.target | parse:OK | parse:SyntaxError | V8 parses, ShoneJs rejects: Expected expression |
| ES-P036 | ECMAScript · 静态语法 | for await...of | parse:SyntaxError | parse:OK | ShoneJs parses, V8 rejects: SyntaxError: Unexpected reserved word |

### 执行差异（24）

| ID | 分组 | 特性 | V8 | ShoneJs | 说明 |
| --- | --- | --- | --- | --- | --- |
| ES-R001 | ECMAScript · 动态内建 | Array.from/of/includes/flat | result:[[0,1,2],[1,2],true,[1,2]] | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R002 | ECMAScript · 动态内建 | Array.find/findIndex/fill | result:3:0:77 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R004 | ECMAScript · 动态内建 | String.padStart/repeat/includes | result:00xababT | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R005 | ECMAScript · 动态内建 | Number statics | result:true,true,9007199254740991 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R006 | ECMAScript · 动态内建 | Math.trunc/sign/cbrt/hypot | result:1,-1,2,5 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R011 | ECMAScript · 动态内建 | Date UTC | result:1970 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R012 | ECMAScript · 动态内建 | RegExp named groups | result:b | throw:TypeError | ShoneJs throws at runtime: Cannot access property of null or undefined |
| ES-R014 | ECMAScript · 动态内建 | BigInt arithmetic | result:3 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R017 | ECMAScript · 动态内建 | String.matchAll | result:2 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R019 | ECMAScript · 动态内建 | Array.flatMap | result:12 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R022 | ECMAScript · 动态内建 | Array.sort comparator | result:123 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R023 | ECMAScript · 动态内建 | Intl.NumberFormat | result:1,234.5 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R030 | ECMAScript · 动态内建 | parseInt hex | result:16 | throw:ReferenceError | ShoneJs throws at runtime: 'parseInt' is not defined |
| ES-R031 | ECMAScript · 动态内建 | Function.prototype.call | result:3 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R032 | ECMAScript · 动态内建 | Function.prototype.apply | result:3 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R033 | ECMAScript · 动态内建 | Function.prototype.bind | result:3 | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R034 | ECMAScript · 动态内建 | String.prototype.toUpperCase | result:AB | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R035 | ECMAScript · 动态内建 | String.prototype.toLowerCase | result:ab | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R036 | ECMAScript · 动态内建 | String.prototype.trim | result:x | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R037 | ECMAScript · 动态内建 | String.prototype.startsWith/endsWith | result:true | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R038 | ECMAScript · 动态内建 | String.prototype.slice | result:bc | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R039 | ECMAScript · 动态内建 | String.split with RegExp | result:a-b- | throw:TypeError | ShoneJs throws at runtime: Splitting with RegExp is not supported |
| ES-R040 | ECMAScript · 动态内建 | String.prototype.charAt | result:b | throw:TypeError | ShoneJs throws at runtime: Value is not callable |
| ES-R041 | ECMAScript · 动态内建 | arguments object | result:7 | throw:ReferenceError | ShoneJs throws at runtime: 'arguments' is not defined |

### 结果差异（1）

| ID | 分组 | 特性 | V8 | ShoneJs | 说明 |
| --- | --- | --- | --- | --- | --- |
| ES-R013 | ECMAScript · 动态内建 | Symbol.iterator | result:symbol | result:undefined | result differs — V8 'symbol', ShoneJs 'undefined' |

## 差异详情

### ES-P022 — static class fields / static block

- 分组：ECMAScript · 静态语法
- 语法版本：ES2022
- 检查方式：仅解析 / 核心 JS
- 差异类型：解析差异
- V8：解析=OK；执行=n/a
- ShoneJs：解析=SyntaxError: Static initialization blocks are not supported；执行=n/a
- 说明：V8 parses, ShoneJs rejects: Static initialization blocks are not supported

```javascript
class A { static x = 1; static { A.y = 2; } }
```

### ES-P029 — new.target

- 分组：ECMAScript · 静态语法
- 语法版本：ES6
- 检查方式：仅解析 / 核心 JS
- 差异类型：解析差异
- V8：解析=OK；执行=n/a
- ShoneJs：解析=SyntaxError: Expected expression；执行=n/a
- 说明：V8 parses, ShoneJs rejects: Expected expression

```javascript
function f() { return new.target; }
```

### ES-P036 — for await...of

- 分组：ECMAScript · 静态语法
- 语法版本：ES2018
- 检查方式：仅解析 / 核心 JS
- 差异类型：解析差异
- V8：解析=SyntaxError: SyntaxError: Unexpected reserved word；执行=n/a
- ShoneJs：解析=OK；执行=n/a
- 说明：ShoneJs parses, V8 rejects: SyntaxError: Unexpected reserved word

```javascript
for await (var x of xs) {}
```

### ES-R001 — Array.from/of/includes/flat

- 分组：ECMAScript · 动态内建
- 语法版本：ES6/ES2019
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=[[0,1,2],[1,2],true,[1,2]]
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
JSON.stringify([Array.from({length:3},function(_,i){return i;}), Array.of(1,2), [1,2].includes(2), [[1],[2]].flat()])
```

### ES-R002 — Array.find/findIndex/fill

- 分组：ECMAScript · 动态内建
- 语法版本：ES6
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=3:0:77
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
var a=[3,1,2]; [a.find(function(x){return x>1;}), a.findIndex(function(x){return x>1;}), [0,0].fill(7).join('')].join(':')
```

### ES-R004 — String.padStart/repeat/includes

- 分组：ECMAScript · 动态内建
- 语法版本：ES6/ES2017
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=00xababT
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
'x'.padStart(3,'0') + 'ab'.repeat(2) + ('abc'.includes('b')?'T':'F')
```

### ES-R005 — Number statics

- 分组：ECMAScript · 动态内建
- 语法版本：ES6
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=true,true,9007199254740991
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
[Number.isInteger(1),Number.isNaN(0/0),Number.MAX_SAFE_INTEGER].join(',')
```

### ES-R006 — Math.trunc/sign/cbrt/hypot

- 分组：ECMAScript · 动态内建
- 语法版本：ES6
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=1,-1,2,5
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
[Math.trunc(1.9),Math.sign(-2),Math.cbrt(8),Math.hypot(3,4)].join(',')
```

### ES-R011 — Date UTC

- 分组：ECMAScript · 动态内建
- 语法版本：ES5
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=1970
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
new Date(0).getUTCFullYear()
```

### ES-R012 — RegExp named groups

- 分组：ECMAScript · 动态内建
- 语法版本：ES2018
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=b
- ShoneJs：解析=OK；执行=TypeError: Cannot access property of null or undefined
- 说明：ShoneJs throws at runtime: Cannot access property of null or undefined

```javascript
/a(?<x>b)/.exec('ab').groups.x
```

### ES-R013 — Symbol.iterator

- 分组：ECMAScript · 动态内建
- 语法版本：ES6
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：结果差异
- V8：解析=OK；执行=symbol
- ShoneJs：解析=OK；执行=undefined
- 说明：result differs — V8 'symbol', ShoneJs 'undefined'

```javascript
typeof Symbol.iterator
```

### ES-R014 — BigInt arithmetic

- 分组：ECMAScript · 动态内建
- 语法版本：ES2020
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=3
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
(1n+2n).toString()
```

### ES-R017 — String.matchAll

- 分组：ECMAScript · 动态内建
- 语法版本：ES2020
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=2
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
String(Array.from('a1a2'.matchAll(/a(\d)/g)).length)
```

### ES-R019 — Array.flatMap

- 分组：ECMAScript · 动态内建
- 语法版本：ES2019
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=12
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
[[1],[2]].flatMap(function(x){return x;}).join('')
```

### ES-R022 — Array.sort comparator

- 分组：ECMAScript · 动态内建
- 语法版本：ES5
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=123
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
[3,1,2].sort(function(a,b){return a-b;}).join('')
```

### ES-R023 — Intl.NumberFormat

- 分组：ECMAScript · 动态内建
- 语法版本：ES5/Intl
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=1,234.5
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
new Intl.NumberFormat('en-US').format(1234.5)
```

### ES-R030 — parseInt hex

- 分组：ECMAScript · 动态内建
- 语法版本：ES5
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=16
- ShoneJs：解析=OK；执行=ReferenceError: 'parseInt' is not defined
- 说明：ShoneJs throws at runtime: 'parseInt' is not defined

```javascript
parseInt('0x10')
```

### ES-R031 — Function.prototype.call

- 分组：ECMAScript · 动态内建
- 语法版本：ES3
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=3
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
function f(a,b){return a+b;} f.call(null,1,2)
```

### ES-R032 — Function.prototype.apply

- 分组：ECMAScript · 动态内建
- 语法版本：ES3
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=3
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
function f(a,b){return a+b;} f.apply(null,[1,2])
```

### ES-R033 — Function.prototype.bind

- 分组：ECMAScript · 动态内建
- 语法版本：ES5
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=3
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
function f(a,b){return a+b;} f.bind(null,1)(2)
```

### ES-R034 — String.prototype.toUpperCase

- 分组：ECMAScript · 动态内建
- 语法版本：ES3
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=AB
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
'ab'.toUpperCase()
```

### ES-R035 — String.prototype.toLowerCase

- 分组：ECMAScript · 动态内建
- 语法版本：ES3
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=ab
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
'AB'.toLowerCase()
```

### ES-R036 — String.prototype.trim

- 分组：ECMAScript · 动态内建
- 语法版本：ES5
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=x
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
'  x  '.trim()
```

### ES-R037 — String.prototype.startsWith/endsWith

- 分组：ECMAScript · 动态内建
- 语法版本：ES6
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=true
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
'abc'.startsWith('a')
```

### ES-R038 — String.prototype.slice

- 分组：ECMAScript · 动态内建
- 语法版本：ES3
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=bc
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
'abcdef'.slice(1,3)
```

### ES-R039 — String.split with RegExp

- 分组：ECMAScript · 动态内建
- 语法版本：ES5
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=a-b-
- ShoneJs：解析=OK；执行=TypeError: Splitting with RegExp is not supported
- 说明：ShoneJs throws at runtime: Splitting with RegExp is not supported

```javascript
'a1b2'.split(/\d/).join('-')
```

### ES-R040 — String.prototype.charAt

- 分组：ECMAScript · 动态内建
- 语法版本：ES3
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=b
- ShoneJs：解析=OK；执行=TypeError: Value is not callable
- 说明：ShoneJs throws at runtime: Value is not callable

```javascript
'abc'.charAt(1)
```

### ES-R041 — arguments object

- 分组：ECMAScript · 动态内建
- 语法版本：ES3
- 检查方式：解析 + 执行（比较完成值） / 核心 JS
- 差异类型：执行差异
- V8：解析=OK；执行=7
- ShoneJs：解析=OK；执行=ReferenceError: 'arguments' is not defined
- 说明：ShoneJs throws at runtime: 'arguments' is not defined

```javascript
function f(a){return arguments[0];} f(7)
```

## 全量矩阵

| ID | 分组 | 特性 | 模式 | V8 解析 | ShoneJs 解析 | V8 结果/错误 | ShoneJs 结果/错误 | 判定 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| ES-P001 | ECMAScript · 静态语法 | strict mode | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P002 | ECMAScript · 静态语法 | let / const block scope | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P003 | ECMAScript · 静态语法 | arrow functions | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P004 | ECMAScript · 静态语法 | template literals | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P005 | ECMAScript · 静态语法 | array destructuring | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P006 | ECMAScript · 静态语法 | object destructuring + rest | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P007 | ECMAScript · 静态语法 | spread call | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P008 | ECMAScript · 静态语法 | default parameters | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P009 | ECMAScript · 静态语法 | rest parameters | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P010 | ECMAScript · 静态语法 | class / extends / super | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P011 | ECMAScript · 静态语法 | computed properties + shorthand methods | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P012 | ECMAScript · 静态语法 | for...of / for...in | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P013 | ECMAScript · 静态语法 | generators / yield* | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P014 | ECMAScript · 静态语法 | async / await | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P015 | ECMAScript · 静态语法 | optional chaining | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P016 | ECMAScript · 静态语法 | nullish coalescing | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P017 | ECMAScript · 静态语法 | logical assignment | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P018 | ECMAScript · 静态语法 | exponentiation | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P019 | ECMAScript · 静态语法 | numeric separators | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P020 | ECMAScript · 静态语法 | BigInt literal | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P021 | ECMAScript · 静态语法 | private class fields | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P022 | ECMAScript · 静态语法 | static class fields / static block | parse | OK | FAIL | parse:OK | parse:SyntaxError | 解析差异 |
| ES-P023 | ECMAScript · 静态语法 | regex flags g/i/s/u/d/v | parse | FAIL | FAIL | parse:SyntaxError | parse:SyntaxError | 双引擎均拒绝 |
| ES-P024 | ECMAScript · 静态语法 | labeled statements | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P025 | ECMAScript · 静态语法 | try/catch/finally/throw | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P026 | ECMAScript · 静态语法 | optional catch binding | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P027 | ECMAScript · 静态语法 | comma / void / typeof / in / instanceof | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P028 | ECMAScript · 静态语法 | tagged templates | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P029 | ECMAScript · 静态语法 | new.target | parse | OK | FAIL | parse:OK | parse:SyntaxError | 解析差异 |
| ES-P030 | ECMAScript · 静态语法 | with statement | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P031 | ECMAScript · 静态语法 | unicode identifier / escape | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P032 | ECMAScript · 静态语法 | module import / export | parse | FAIL | FAIL | parse:SyntaxError | parse:SyntaxError | 双引擎均拒绝 |
| ES-P033 | ECMAScript · 静态语法 | dynamic import | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P034 | ECMAScript · 静态语法 | decorators | parse | FAIL | FAIL | parse:SyntaxError | parse:SyntaxError | 双引擎均拒绝 |
| ES-P035 | ECMAScript · 静态语法 | top-level await | parse | FAIL | FAIL | parse:SyntaxError | parse:SyntaxError | 双引擎均拒绝 |
| ES-P036 | ECMAScript · 静态语法 | for await...of | parse | FAIL | OK | parse:SyntaxError | parse:OK | 解析差异 |
| ES-P037 | ECMAScript · 静态语法 | Symbol + well-known symbols | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-P038 | ECMAScript · 静态语法 | getter/setter accessors | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| ES-R001 | ECMAScript · 动态内建 | Array.from/of/includes/flat | run | OK | OK | result:[[0,1,2],[1,2],true,[1,2]] | throw:TypeError | 执行差异 |
| ES-R002 | ECMAScript · 动态内建 | Array.find/findIndex/fill | run | OK | OK | result:3:0:77 | throw:TypeError | 执行差异 |
| ES-R003 | ECMAScript · 动态内建 | Object.entries/fromEntries | run | OK | OK | result:{"a":2,"b":3} | result:{"a":2,"b":3} | 双引擎一致 |
| ES-R004 | ECMAScript · 动态内建 | String.padStart/repeat/includes | run | OK | OK | result:00xababT | throw:TypeError | 执行差异 |
| ES-R005 | ECMAScript · 动态内建 | Number statics | run | OK | OK | result:true,true,9007199254740991 | throw:TypeError | 执行差异 |
| ES-R006 | ECMAScript · 动态内建 | Math.trunc/sign/cbrt/hypot | run | OK | OK | result:1,-1,2,5 | throw:TypeError | 执行差异 |
| ES-R007 | ECMAScript · 动态内建 | JSON parse/stringify | run | OK | OK | result:{"a":1} | result:{"a":1} | 双引擎一致 |
| ES-R008 | ECMAScript · 动态内建 | Map / Set | run | OK | OK | result:[1,2] | result:[1,2] | 双引擎一致 |
| ES-R009 | ECMAScript · 动态内建 | Proxy / Reflect | run | OK | OK | result:2 | result:2 | 双引擎一致 |
| ES-R010 | ECMAScript · 动态内建 | Uint8Array typed array | run | OK | OK | result:1,255,3 | result:1,255,3 | 双引擎一致 |
| ES-R011 | ECMAScript · 动态内建 | Date UTC | run | OK | OK | result:1970 | throw:TypeError | 执行差异 |
| ES-R012 | ECMAScript · 动态内建 | RegExp named groups | run | OK | OK | result:b | throw:TypeError | 执行差异 |
| ES-R013 | ECMAScript · 动态内建 | Symbol.iterator | run | OK | OK | result:symbol | result:undefined | 结果差异 |
| ES-R014 | ECMAScript · 动态内建 | BigInt arithmetic | run | OK | OK | result:3 | throw:TypeError | 执行差异 |
| ES-R015 | ECMAScript · 动态内建 | Error subclass name | run | OK | OK | result:TypeError | result:TypeError | 双引擎一致 |
| ES-R016 | ECMAScript · 动态内建 | globalThis | run | OK | OK | result:object | result:object | 双引擎一致 |
| ES-R017 | ECMAScript · 动态内建 | String.matchAll | run | OK | OK | result:2 | throw:TypeError | 执行差异 |
| ES-R018 | ECMAScript · 动态内建 | String.replaceAll | run | OK | OK | result:a+a | result:a+a | 双引擎一致 |
| ES-R019 | ECMAScript · 动态内建 | Array.flatMap | run | OK | OK | result:12 | throw:TypeError | 执行差异 |
| ES-R020 | ECMAScript · 动态内建 | Object.freeze / isFrozen | run | OK | OK | result:true | result:true | 双引擎一致 |
| ES-R021 | ECMAScript · 动态内建 | String.normalize | run | OK | OK | result:2 | result:2 | 双引擎一致 |
| ES-R022 | ECMAScript · 动态内建 | Array.sort comparator | run | OK | OK | result:123 | throw:TypeError | 执行差异 |
| ES-R023 | ECMAScript · 动态内建 | Intl.NumberFormat | run | OK | OK | result:1,234.5 | throw:TypeError | 执行差异 |
| ES-R024 | ECMAScript · 动态内建 | structuredClone | run | OK | OK | result:undefined | result:undefined | 双引擎一致 |
| ES-R025 | ECMAScript · 动态内建 | Object.getOwnPropertyDescriptors | run | OK | OK | result:1 | result:1 | 双引擎一致 |
| ES-R026 | ECMAScript · 动态内建 | accessor property | run | OK | OK | result:7 | result:7 | 双引擎一致 |
| ES-R027 | ECMAScript · 动态内建 | Reflect.ownKeys | run | OK | OK | result:true | result:true | 双引擎一致 |
| ES-R028 | ECMAScript · 动态内建 | Set.has | run | OK | OK | result:true | result:true | 双引擎一致 |
| ES-R029 | ECMAScript · 动态内建 | IEEE754 float semantics | run | OK | OK | result:false | result:false | 双引擎一致 |
| ES-R030 | ECMAScript · 动态内建 | parseInt hex | run | OK | OK | result:16 | throw:ReferenceError | 执行差异 |
| ES-R031 | ECMAScript · 动态内建 | Function.prototype.call | run | OK | OK | result:3 | throw:TypeError | 执行差异 |
| ES-R032 | ECMAScript · 动态内建 | Function.prototype.apply | run | OK | OK | result:3 | throw:TypeError | 执行差异 |
| ES-R033 | ECMAScript · 动态内建 | Function.prototype.bind | run | OK | OK | result:3 | throw:TypeError | 执行差异 |
| ES-R034 | ECMAScript · 动态内建 | String.prototype.toUpperCase | run | OK | OK | result:AB | throw:TypeError | 执行差异 |
| ES-R035 | ECMAScript · 动态内建 | String.prototype.toLowerCase | run | OK | OK | result:ab | throw:TypeError | 执行差异 |
| ES-R036 | ECMAScript · 动态内建 | String.prototype.trim | run | OK | OK | result:x | throw:TypeError | 执行差异 |
| ES-R037 | ECMAScript · 动态内建 | String.prototype.startsWith/endsWith | run | OK | OK | result:true | throw:TypeError | 执行差异 |
| ES-R038 | ECMAScript · 动态内建 | String.prototype.slice | run | OK | OK | result:bc | throw:TypeError | 执行差异 |
| ES-R039 | ECMAScript · 动态内建 | String.split with RegExp | run | OK | OK | result:a-b- | throw:TypeError | 执行差异 |
| ES-R040 | ECMAScript · 动态内建 | String.prototype.charAt | run | OK | OK | result:b | throw:TypeError | 执行差异 |
| ES-R041 | ECMAScript · 动态内建 | arguments object | run | OK | OK | result:7 | throw:ReferenceError | 执行差异 |
| HTML-D001 | HTML5 · DOM 静态结构 | createElement/getElementById/textContent | run | OK | OK | result:hi | result:hi | 双引擎一致 |
| HTML-D002 | HTML5 · DOM 静态结构 | classList / dataset / style | run | OK | OK | result:a b:true:9:red | result:a b:true:9:red | 双引擎一致 |
| HTML-D003 | HTML5 · DOM 静态结构 | appendChild / children / firstChild | run | OK | OK | result:1:true | result:1:true | 双引擎一致 |
| HTML-D004 | HTML5 · DOM 静态结构 | querySelector / setAttribute | run | OK | OK | result:ok | result:ok | 双引擎一致 |
| HTML-D005 | HTML5 · DOM 静态结构 | classList.toggle | run | OK | OK | result:true:true | result:true:true | 双引擎一致 |
| HTML-W001 | HTML5 · Web API 动态 | addEventListener / click | run | OK | OK | result:click | result:click | 双引擎一致 |
| HTML-W002 | HTML5 · Web API 动态 | once listener | run | OK | OK | result:1 | result:1 | 双引擎一致 |
| HTML-W003 | HTML5 · Web API 动态 | CustomEvent detail | run | OK | OK | result:D | result:D | 双引擎一致 |
| HTML-W004 | HTML5 · Web API 动态 | localStorage / sessionStorage | run | OK | OK | result:v:t | result:v:t | 双引擎一致 |
| HTML-W005 | HTML5 · Web API 动态 | URLSearchParams | run | OK | OK | result:hello-world:a=hello&a=world | result:hello-world:a=hello&a=world | 双引擎一致 |
| HTML-W006 | HTML5 · Web API 动态 | URL parsing | run | OK | OK | result:/p:?a=1:#f:1 | result:/p:?a=1:#f:1 | 双引擎一致 |
| HTML-W007 | HTML5 · Web API 动态 | Headers | run | OK | OK | result:ok | result:ok | 双引擎一致 |
| HTML-W008 | HTML5 · Web API 动态 | AbortController.abort | run | OK | OK | result:aborted:true | result:aborted:true | 双引擎一致 |
| HTML-W009 | HTML5 · Web API 动态 | form checkValidity | run | OK | OK | result:false:true | result:false:true | 双引擎一致 |
| HTML-W010 | HTML5 · Web API 动态 | canvas getContext / typed array | run | OK | OK | result:true:true:255 | result:true:true:255 | 双引擎一致 |
| HTML-W011 | HTML5 · Web API 动态 | customElements.define | run | OK | OK | result:ok | result:ok | 双引擎一致 |
| HTML-W012 | HTML5 · Web API 动态 | MutationObserver | run | OK | OK | result:true | result:true | 双引擎一致 |
| HTML-W013 | HTML5 · Web API 动态 | history.pushState | run | OK | OK | result:2:/next | result:2:/next | 双引擎一致 |
| HTML-W014 | HTML5 · Web API 动态 | console.log capture | run | OK | OK | result:a b | result:a b | 双引擎一致 |
| HTML-W015 | HTML5 · Web API 动态 | window === globalThis | run | OK | OK | result:true | result:true | 双引擎一致 |
| HTML-W016 | HTML5 · Web API 动态 | fetch + Promise.json (parse) | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| HTML-W017 | HTML5 · Web API 动态 | queueMicrotask ordering (parse) | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| HTML-W018 | HTML5 · Web API 动态 | requestAnimationFrame (parse) | parse | OK | OK | parse:OK | parse:OK | 双引擎一致 |
| NEG-001 | 负向对照 | invalid syntax (must fail both) | parse | FAIL | FAIL | parse:SyntaxError | parse:SyntaxError | 双引擎均拒绝 |
| NEG-002 | 负向对照 | unterminated string (must fail both) | parse | FAIL | FAIL | parse:SyntaxError | parse:SyntaxError | 双引擎均拒绝 |

## 解读说明

- `解析差异`：一个引擎接受、另一个拒绝，属于解析器层面最需要优先修复的问题。
- `执行差异 / 结果差异 / 错误类型差异`：双方都能解析，但运行时行为不一致。
- `双引擎均拒绝`：负向对照探针，双方都正确拒绝非法语法，非缺陷。
- `与规范不符`：双方一致但结果与探针声明的期望值不符，需要核对规范要求与引擎实现。
- HTML5 探针在执行前为两个引擎注入同一份 `corpus/dom-shim.js`，因此差异来自引擎本身，而非宿主绑定。
- 真正的 DOM/宿主绑定一致性仍应通过 `ShoneHtml.AwAUI.Tests` 中的页面级奇偶测试验证。


# ShoneScript（一站式脚本）

ShoneScript 是基于 .NET 11 和 C# 编写的脚本解释器，支持 ShoneJs（面向AI、数据、文档节点的JavaScript/JSON/JSON5超集扩展语言，同时默认接受支持范围内的 TypeScript 语法）、Python (3.15)、Scheme 风格 Lisp、Lua 5.4 风格脚本和 Prolog 核心子集。可通过命令行运行，也可以嵌入 .NET 应用。TypeScript 类型语法只参与解析，不做静态类型检查，运行时按 JavaScript 语义执行。

## ShoneHtml
随着本项目脚本功能与性能的增强，项目尝试为脚本提供宿主，从而实现了纯托管的轻量化Html解析运行组件，兼容常用的html5标准（除了webgl、重媒体等高级特性）。
[ShoneHtml](src/ShoneHtml)，可在 .NET 应用中解析 HTML/MD/ShoneJs文档、执行页面脚本并读写 DOM。需要显示网页时，可使用共享布局引擎和 AwAUI 控件。参见 [桌面示例](#运行-shonehtml-桌面示例) 和 [宿主 API](#shonehtml-宿主-api)。

## ShoneBrowser
为了验证ShoneHtml能力，本项目增加了ShoneBrowser示例，支持切换WebView与轻量化两大模式，同时在轻量化模式中还支持切换 ClearScriptV8、Jaunt、ShoneJs三种javascript引擎，用于验证轻量化浏览器的开发。
<img width="1381" height="857" alt="image" src="https://github.com/user-attachments/assets/4b2d0b2d-f442-4163-9968-d0dba0a84a3f" />

## 快速开始 JavaScript

在仓库根目录使用 [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) 运行以下命令。ShoneJS 是 JavaScript、JSON 和 JSON5 的严格超集，默认也接受支持范围内的 TypeScript 语法。

```bash
dotnet run --project samples/ShoneScript.Cli -- -e "const n = 6; n * 7"
```

输出 `42`。直接运行 `dotnet run --project samples/ShoneScript.Cli` 默认进入 ShoneJS 交互模式。每行提交一段脚本，同一会话共享全局绑定，输入 `.exit` 退出。

在 Bash 中可通过标准输入运行完整的多行脚本：

```bash
dotnet run --project samples/ShoneScript.Cli < script.js
```

单次执行成功时退出码为 `0`，脚本出错时为 `1`，命令用法错误时为 `2`。错误诊断写入标准错误流。运行 `dotnet run --project samples/ShoneScript.Cli -- --help` 可查看参数。

## ShoneJs 与 Jaunt.X 语言
ShoneJs 是最早开发的面向AI和数据的动态可计算语言，也是面向声明式文档节点的JavaScript/JSON/JSON5超集扩展。ShoneJs 保持为 JavaScript、JSON 和 JSON5 的严格超集：这些格式的输入都可以直接解析运行；ShoneJS 的扩展语法不保证能被它们反向解析。JavaScript 的对象字段使用 `:`，对象简写和解构默认值遵循 JavaScript 规则，语句分号遵循 JavaScript 的自动插入规则。
随着功能的增加，发现 ShoneJs 的解析运行性能，远远落后于支持 AOT 的 Jaunt 引擎。为此在 Jaunt 项目分支的基础上，扩展了 ShoneJs 已验证内容，形成了 Jaunt.X (详见独立项目 https://github.com/shonescript/Jaunt.X)。在本项目中使用 git submodule 进行集成。
ShoneJs 与 Jaunt.X 都符合javascript标准，扩展范围也保持一致，最大差异在内部实现方式和性能。今后维护的重点将转向 Jaunt.X 。

### JSON 对象与数组

可以把 JSON 数据直接放在表达式中。下面两个对象的字段和值相同。

```js
const a = { "x": 1, "y": 2 };
const b = { x: 1, y: 2 };
```

`JsEngine.Evaluate`、`EvaluateTypeScript`、`eval` 和 CLI 支持直接读取带花括号的根对象及根数组。根对象中的字段遵循 JSON/JSON5 及 JavaScript 对象字面量语法。独立的花括号根对象会作为对象解析；其他位置的花括号仍遵循 JavaScript 的语句块和表达式语法。

| 根输入 | 结果 |
|---|---|
| `{"x":3}` | 对象 `{ x: 3 }` |
| `{x:3}` | 对象 `{ x: 3 }` |
| `{}` | 空对象 |
| `[1, 2]` | 数组 `[1, 2]` |

```js
{ "x": 1, "items": [2, 3] }
```

完整 JSON/JSON5 根对象可直接传给 `Evaluate`，无需额外括号。

读取 JSON 字符串请用 `JSON.parse`。它严格遵循 JSON 语法，并将 `"__proto__"` 保留为普通数据字段。JavaScript 对象字面量中的 `"__proto__": null` 会设置对象原型。

### JSON5 常用语法

ShoneJS 表达式支持单行和块注释、裸键、单引号字符串、反斜杠续行、对象和数组尾逗号、十六进制数、显式正号、`.5`、`1.`、`Infinity` 和 `NaN`。

```js
const config = {
    // 直接使用 JSON5 风格的数据
    name: 'demo',
    values: [0x2a, +.5, 1.,],
};
config.values[0] // 42
```

JSON5 风格的对象和数组可直接传给 `Evaluate`。`JSON.parse` 仍严格遵循 JSON 语法，会拒绝 JSON5 扩展。`Evaluate` 会执行代码，只应用于可信脚本。

### 声明式文档节点

节点是可求值的 ShoneJs 表达式。`panel {}` 生成 `{ type: 'panel' }`，`button.save {}` 生成 `{ type: 'button', name: 'save' }`。类型名、实例名和字段名都可以用标识符或引号字符串，节点最多有一个用点号引入的实例名。

| 写法 | 含义 |
|---|---|
| `panel { width: base * 2 }` | 字段值可以是 ShoneJs 表达式 |
| `panel { title'概览' }` | 字符串属性，等价于 `title: '概览'` |
| `h1.'标题'` | 无名节点，等价于 `h1 { value: '标题' }` |
| `item { 1 }` | 单个表达式简写为 `item { value: 1 }` |
| `item { '保存' }` | 单个字符串简写为 `item { value: '保存' }` |
| `button.save'保存'` | 具名节点的字符串简写，等价于 `button.save { value: '保存' }` |

属性和子节点用逗号分隔，允许尾逗号。子节点按源码顺序生成 `children` 数组，叶节点省略 `children`，显式书写 `children` 字段会报语法错误。`type` 和 `name` 字段遵循普通对象的覆盖规则。如果一个节点同时有 `value` 和其他字段或子节点，请显式写出 `value:`。如果想把另一个节点对象作为 `value`，可以写成 `item { value: child {} }`。

```js
panel {
    title'概览',
    button.save'保存',
    button.cancel'取消',
    group {
        item { 1 },
        item { 2 },
    },
}
```

求值后的对象可用 `JSON.stringify` 序列化。

```json
{
  "type": "panel",
  "title": "概览",
  "children": [
    { "type": "button", "name": "save", "value": "保存" },
    { "type": "button", "name": "cancel", "value": "取消" },
    {
      "type": "group",
      "children": [
        { "type": "item", "value": 1 },
        { "type": "item", "value": 2 }
      ]
    }
  ]
}
```

在普通表达式位置，节点头末尾与 `{` 必须在同一行。文档体中的子节点可以在 `{` 前换行。节点使用字符串简写时，字符串与前面的点号（无名）或实例名（具名）须在同一行。点号后只有一个字符串时，它是无名节点的正文。带引号的实例名后面还有正文或花括号，例如 `button.'save as' '保存'`。使用 `JsEngine.Evaluate` 或 CLI 执行这类文档时，字段表达式会随节点一起求值。

### TypeScript 默认启用

`JsEngine.Evaluate` 和 CLI 默认接受已支持的 TypeScript 语法，包括类型注解、接口、类型别名和泛型。解释器直接执行解析得到的语法树，省略静态类型检查。`--ts` 参数保留兼容性。

```bash
dotnet run --project samples/ShoneScript.Cli -- -e 'const twice = (n: number): number => n * 2; twice(21)'
```

输出 `42`。

## 运行 Python

ShoneScript 还支持解析执行 Python 源码，运行时无需安装 CPython，兼容系统主要标准库，但不支持 CPython 扩展。以下命令输出 `42`。

```bash
dotnet run --project src/ShoneCli -- --py -e 'sum(range(7)) * 2'
```

在 Bash 中可通过 `dotnet run --project src/ShoneCli -- --py < script.py` 执行多行脚本。宿主可引用 `src/ShonePy/ShonePy.csproj`，通过 `ShonePy.PythonEngine` 解析和执行脚本。`PythonOptions.Output` 接收 `print` 的输出。`ShonePy.Interop.JsValueBridge` 显式转换 Python 与 JavaScript 的基础值，Python `int` 转换为 JavaScript `BigInt` 并保留精度。

宿主可通过 `PythonOptions.SearchPaths` 指定纯 Python 模块搜索目录。支持 `.py` 模块、带 `__init__.py` 的包以及相对导入。搜索目录默认为空。

## 运行 Lisp 和 Lua

以下命令各输出 `42`。两种模式都接受 `-e` 或重定向的标准输入。

```bash
dotnet run --project src/ShoneCli -- --lisp -e '(let ((x 6)) (* x 7))'
dotnet run --project src/ShoneCli -- --lua -e 'local t = { n = 6 }; return t.n * 7'
```

在 Bash 中，使用下列命令执行多行文件。

```bash
dotnet run --project src/ShoneCli -- --lisp < script.scm
dotnet run --project src/ShoneCli -- --lua < script.lua
```

Lisp 将最后一个表达式的有值结果写到 stdout，空列表 `()` 也是一个值。Lua 将带表达式的 `return` 结果写到 stdout，包括 `return nil`。`print` 和 Lisp 的 `display` 等函数也写到 stdout。诊断写到 stderr，包含行列位置。

## 运行 Prolog

Prolog 程序由事实和规则组成。事实和规则以 `.` 结束，规则使用 `:-` 分隔谓词头和条件，多个条件以 `,` 连接。变量以大写字母开头，`_` 是匿名变量。查询可直接用 `-e` 执行：

```bash
dotnet run --project src/ShoneCli -- --prolog -e 'X = 42.'
```

输出 `X = 42.`。把带查询的程序保存为 `family.pl`：

```prolog
parent(alice, bob).
parent(alice, carol).
child_of_alice(Child) :- parent(alice, Child).
?- child_of_alice(X).
```

命令行可读取文件，也可从标准输入读取（第二条为 Bash 写法）：

```bash
dotnet run --project src/ShoneCli -- --prolog family.pl
dotnet run --project src/ShoneCli -- --prolog < family.pl
```

在同一份输入中同时提供程序和查询时，把唯一一条查询放在最后，用 `?-` 与前面的事实和规则分隔。只有查询时可省略 `?-`；查询末尾的 `.` 也可省略。Prolog 模式没有交互提示符。

引擎按目标从左到右、子句按声明顺序进行深度优先搜索，通过回溯查找后续解。命令行每个解输出一行，默认最多返回 1,000 个解。上面的示例输出：

```text
X = bob.
X = carol.
```

没有变量绑定的成功解输出 `true.`；没有解时输出 `false.` 并返回退出码 `1`。有解时退出码为 `0`；语法、运行时或文件读取错误写入 stderr，退出码为 `1`，用法错误为 `2`。

## 运行 ShoneHtml 桌面示例

在仓库根目录运行 [AwAUI 浏览器示例](samples/ShoneHtml.AwAUI.Demo)，使用 ShoneHtml 渲染页面，并指定 ShoneJs 执行脚本：

```bash
dotnet run --project samples/ShoneHtml.AwAUI.Demo -c Release -- --engine shone
```

`--engine` 可选 `shone`、`jaunt` 或 `v8`（示例默认值）。用 `--url` 指定启动地址。在 Windows 上，还可用 `--system` 切换到系统 WebView 进行对比。

**仅用此示例打开可信页面。** 示例的 ShoneHtml 模式在宿主进程中执行脚本，并允许跨域请求。这与 `HtmlBrowser` 的默认策略不同。

## 嵌入 .NET 应用

### JavaScript 和 TypeScript 宿主 API

给宿主项目添加对 [ShoneJs 项目](src/ShoneJS/ShoneJS.csproj) 的引用，再创建 `ShoneJs.JsEngine` 实例。

```csharp
using ShoneJs;
using ShoneJs.Runtime;

var engine = new JsEngine();
engine.SetGlobal("baseValue", JsValue.From(40d));
var script = engine.ParseScript("baseValue + 2");
Console.WriteLine(engine.Execute(script)); // 42
```

一次性求值可用 `JsEngine.Evaluate`。宿主可在作业检查点调用 `JsEngine.DrainJobs()` 执行待处理的 Promise 作业，CLI 会在每次成功求值后调用它。需要独立的全局环境时，创建单独的 `JsEngine` 实例。

`JsEngine.Evaluate`、`ParseScript` 和 `eval` 默认接受标准 JavaScript 与支持的 TypeScript 语法。`EvaluateTypeScript`、`ParseTypeScript` 和 `ExecuteTypeScript` 保留为显式 API；它们同样不运行静态类型检查。

### ShoneHtml 宿主 API

给宿主项目添加对 [ShoneHtml 项目](src/ShoneHtml/ShoneHtml.csproj) 的引用。以下示例无需创建窗口：页面脚本计算结果，C# 再从 DOM 中读取它。

```csharp
using ShoneHtml;

using var page = HtmlPage.Parse("""
    <output id="result"></output>
    <script>document.getElementById('result').textContent = String(6 * 7);</script>
    """);

Console.WriteLine(page.Document.QuerySelector("#result")?.TextContent); // 42
```

`HtmlPage.Parse` 先用 AngleSharp 构建完整的 DOM，再按文档顺序执行内联经典脚本，不加载外部脚本，也不执行模块脚本。默认引擎为 ShoneJs；可通过 `HtmlPageOptions.ScriptEngine` 选择 `JsEngineEnum.Jaunt` 或 `JsEngineEnum.ClearScriptV8`，后者需要对应平台的 ClearScript V8 原生包。只需提取内容或输入不可信时，请传入 `new HtmlPageOptions { EnableScripts = false }` 作为第二个参数。

需要加载外部资源或管理浏览历史时，使用 `HtmlBrowser.NavigateAsync` 打开网址，或用 `LoadHtmlAsync` 加载 HTML 字符串。当前版本尚未启用隔离渲染器，因此默认配置（`Auto`）和 `Isolated` 模式只渲染页面，不执行脚本。仅对可信内容使用 `TrustedInProcess`。请在页面所属线程上访问 `page.Document`，并在使用完毕后释放页面或浏览器。

在 AwAUI 中显示页面时，引用 [ShoneHtml.AwAUI](src/ShoneHtml.AwAUI/ShoneHtml.AwAUI.csproj)。`HtmlBrowserView` 可以直接接收可信 HTML 字符串，也可以显示已有的 `HtmlPage` 或 `HtmlBrowser`。

### Lisp 和 Lua 宿主 API

添加对 `src/ShoneLisp/ShoneLisp.csproj` 或 `src/ShoneLua/ShoneLua.csproj` 的项目引用。每个引擎实例有独立的全局环境，同一实例的多次执行共享全局绑定。引擎支持 `ParseScript`、`Execute` 和 `Evaluate`。`TextWriter` 接收脚本的显式输出，执行结果通过 API 返回。`LispOptions` 和 `LuaOptions` 均提供 `MaximumSteps`、`MaximumParseDepth` 和 `MaximumEvaluationDepth`。每次执行重新计算步数。

```csharp
using ShoneLisp;
using ShoneLua;

var lisp = new LispEngine(output: Console.Out);
var script = lisp.ParseScript("(define x 40) (+ x 2)");
Console.WriteLine(lisp.Execute(script)); // 42

var lua = new LuaEngine(output: Console.Out);
var result = lua.Execute("local x = 40; return x + 2");
if (result.HasReturnValue) Console.WriteLine(result.Value); // 42
```

### Prolog 宿主 API

给宿主项目添加对 [ShoneProlog 项目](src/ShoneProlog/ShoneProlog.csproj) 的引用。用 `Load` 加载程序，用 `Query` 执行查询；`ParseQuery` 接受带或不带 `?-` 前缀的查询。也可以用 `ParseScript`、`Execute` 或 `Evaluate` 处理包含程序和末尾 `?-` 查询的完整脚本。

```csharp
using ShoneProlog;

var prolog = new PrologEngine();
prolog.Load("parent(alice, bob). parent(alice, carol).");

var result = prolog.Query("parent(alice, X).");
foreach (var solution in result.Solutions)
    Console.WriteLine(solution.Bindings["X"]); // 依次输出 bob、carol
```

`Load` 替换当前程序，后续查询使用该程序并独立搜索。查询返回已收集的 `Solutions`；每个解的 `Bindings` 将查询中的变量名映射到格式化后的项文本，不含匿名变量 `_`。`Succeeded` 表示至少找到一个解。支持字符串、引号原子、开放列表、算术优先级、`is`、数值比较和谓词内的 `!` 剪枝。可通过 `PrologOptions` 设置 `MaximumParseDepth`、`MaximumSearchDepth` 和 `MaximumSolutions`。

## 兼容范围

| 范围 | 当前实现 |
| --- | --- |
| JavaScript | 覆盖常见脚本语法、闭包、属性描述符、稀疏数组、BigInt、BigFloat(扩展)、部分 Promise、Proxy 和 TypedArray 行为，以及 `findLast`、`toSorted` 等 ES2023 数组方法。 |
| TypeScript | 支持单文件脚本，以及变量、参数、返回值类型注解、接口、类型别名、常见泛型、带类型的箭头函数、类型断言、`satisfies`、非空断言和普通枚举。 |
| Python | 面向 Python 3.15 的子集，支持条件表达式、缩进代码块、循环、函数默认参数、仅限位置和仅限关键字参数、`*args`、`**kwargs`、调用参数展开、闭包、`global` 与 `nonlocal` 的基本绑定，以及列表、字典和集合推导式、带星号的解包、Python 3.15 的推导式与生成器表达式展开（PEP 798）、序列切片读取、列表切片赋值、惰性 `range`、可变 `set`（集合运算及常用方法）和不可变 `bytes`（字面量、构造、索引、切片及基本序列运算）。支持内置异常类型的 `raise`、异常链（含 `raise … from`）和 `try` / `except` / `else` / `finally`，以及同步 `with`。支持 Python 类、实例属性、`__init__`、绑定方法、基于 C3 的多重继承、`super()`，以及函数和类装饰器、`staticmethod`、`classmethod` 和 `property`。`match` / `case` 支持字面量、捕获、通配符、序列、映射、用户自定义类、备选模式和守卫条件。同步生成器支持常见控制流中的 `yield`、`yield from` 和 `return`，也支持惰性生成器表达式。类、字典或宿主可以提供 `__enter__` 和 `__exit__`，异常退出时的 traceback 参数为 `None`。托管标准库覆盖部分 `math`、`json`、`re`、`sys`、`functools`、`itertools`、`collections.Counter` 和 `datetime`（日期、无时区的时间和日期时间、时间差）和 `typing`（`cast`、`assert_type`、`assert_never`）。完整语言和核心标准库兼容性仍在开发。支持托管协程的 `async def`、`await`、`async for`、`async with`、`aiter()` 和 `anext()`。支持异步列表、集合和字典推导式，包括混合 `for` 与 `async for` 子句。宿主使用 `PythonEngine.RunCoroutine` 同步驱动协程。事件循环、自定义 awaitable、异步生成器函数及表达式、同步生成器的 `send` / `throw` / `close` 以及通用描述符协议仍待实现。 |
| Lisp | Scheme 风格核心子集，支持引用、列表、`define`、`lambda`、`if`、`begin`、`let`、`set!`、固定参数个数的词法闭包及递归。只有 `#f` 为假。数值采用有限的 IEEE 754 双精度浮点数。Scheme 的精确整数、有理数、复数、宏及常量栈空间的尾调用暂未实现。 |
| Lua | Lua 5.4 风格核心子集，支持局部及全局绑定、函数、闭包、`if`、`while`、数值 `for`、表、短路逻辑与 `print`。只有 `nil` 和 `false` 为假。数值统一采用 IEEE 754 双精度浮点数，省略 Lua 5.4 的独立 64 位整数类型和整数溢出语义。字符串采用 .NET UTF-16，`#` 计算代码单元数。对表使用 `#` 时，长度为从索引 1 开始的连续非 `nil` 项数。模块、协程、元表、位运算、可变参数和多返回值暂未纳入。 |
| Prolog | 核心子集，支持事实、规则、逗号连接的目标、原子、复合项、字符串、引号原子、列表和开放列表、变量统一与回溯，以及 `true`、`fail`、否定即失败（`\+`）、`is`、数值比较和谓词内的 `!` 剪枝。暂不支持 `;` 析取、模块或完整的 ISO Prolog 内置谓词。 |
| ShoneHtml | 支持 DOM 查询与修改、事件、表单、部分 CSS 布局与动画、Canvas 2D，以及部分 `fetch` 和 `XMLHttpRequest` 接口。尚不支持 WebGL，页面请求 WebGL 时可通过 `HtmlPage.WebGlRequested` 判断是否提示用户改用系统浏览器。 |
| 待实现或验证 | 完整 ECMAScript 和 TypeScript 7.0 一致性，以及类、模块链接、命名空间、`const enum`、装饰器和 TSX 等能力。 |

### Python 核心标准库覆盖

| 模块 | 已实现的 API | 兼容边界 |
| --- | --- | --- |
| `math` | `pi`、`e`、`tau`、`inf`、`nan`，`sqrt`、`sin`、`cos`、`tan`、`floor`、`ceil`、`trunc`、`fabs`、`log`、`exp`、`pow`、`isfinite`、`isnan`、`gcd`、`lcm`、`isqrt`、`factorial`、`comb`、`perm` | `log` 仅接受单参数。整数运算使用 `Sdcb.Arithmetic.BigInt`。`lcm`、`factorial`、`comb` 和 `perm` 的每轮结果上限为 800 万二进制位。 |
| `json` | `loads`、`dumps` | 支持内置 JSON 值和大整数，调用仅接受一个参数。 |
| `re` | `compile`、`match`、`search`、`fullmatch`、`findall`、`sub` | 支持部分 Python 正则语法和标志，底层使用 .NET 正则并设有超时。 |
| `sys` | `version`、`platform`、`maxsize` | 这些值由 ShonePy 宿主提供。 |
| `functools` | `reduce` | 支持位置或关键字形式的 `initial`。 |
| `itertools` | `chain`、`islice`、`repeat`、`accumulate`、`count` | 托管实现按需读取输入，迭代计入执行预算。 |
| `collections` | `Counter` | 支持常用方法和缺失键返回零。 |
| `datetime` | `date`、`time`、`datetime`、`timedelta`、`MINYEAR`、`MAXYEAR` | 时间和日期时间限于无时区值。 |
| `typing` | `cast`、`assert_type`、`assert_never` | 提供运行时辅助函数。 |

具体行为可查看单元测试和对照用例。JavaScript 的覆盖范围另见固定的 Test262 smoke 清单。

### BigFloat 支持
ShoneJs、TypeScript 和 ShonePy 均接入 Sdcb.Arithmetic.BigFloat，使用项目已有的 Sdcb.Arithmetic 2.0.0 依赖。精度以二进制位计，默认 128 位，可指定 2 至 65,536 位。双目运算采用两个操作数中较高的精度。需要保留原始十进制输入时，请传入字符串，以免输入先经普通浮点数舍入。运算结果超出指数上限时，脚本会收到可捕获的异常。

ShoneJs / TypeScript 默认关闭 BigFloat 支持，宿主可设置 EngineOptions.EnableBigFloat = true，命令行可加 --bigfloat，并可与 --ts 一起使用。

ShonePy 通过 bigfloat 模块按需导入，支持算术运算符、数值比较、平方根和指定精度的 π。

## 构建与验证

```bash
dotnet build ShoneScript.slnx -c Release
dotnet test ShoneScript.slnx -c Release
dotnet run --project tests/ShoneJS.Test262 -c Release
```

Test262 runner 验证随仓库提交的上游测试和 harness 的 SHA-256，并在独立进程中运行每个变体。当前 smoke 清单包含 111 个变体。

```bash
dotnet run --project tests/ShoneJS.Test262 -c Release -- --list
dotnet run --project tests/ShoneJS.Test262 -c Release -- \
  test/built-ins/Array/prototype/toSorted/immutable.js --mode strict
```

ShonePy 的可选对照测试比较结果表示、标准输出和异常类型。当前对照基准为 CPython `v3.15.0rc3`（构建提交 `8a8eb0b`），对照用例收录在 `tests/ShonePy.Tests/CPythonDifferentialTests.cs`。通用语法也使用 CPython 3.11.11 辅助验证。将 `SHONEPY_CPYTHON` 设为 CPython 可执行文件的绝对路径即可运行。

```bash
SHONEPY_CPYTHON=/absolute/path/to/python dotnet test tests/ShonePy.Tests -c Release --filter FullyQualifiedName~CPythonDifferentialTests
```

Release 构建和测试命令应以各自的命令结果为准；Prolog 的 `-e`、文件和标准输入示例可按上面的命令验证。

可单独运行 Prolog 测试，验证多解绑定、无解、语法诊断，以及文件和标准输入模式：

```bash
dotnet test tests/ShoneProlog.Tests -c Release
```

可分别运行 ShoneHtml 核心测试和 AwAUI 控件测试：

```bash
dotnet test tests/ShoneHtml.Tests -c Release
dotnet test tests/ShoneHtml.AwAUI.Tests -c Release
```

## 项目结构

| 路径 | 用途 |
| --- | --- |
| [ShoneJs](src/ShoneJS) | JavaScript 和 TypeScript 宿主 API、语法前端、解释器及内建对象。 |
| [`samples/ShoneScript.Cli`](samples/ShoneScript.Cli) | ShoneJS 交互模式和多语言单次执行入口。 |
| [`src/ShoneHtml`](src/ShoneHtml) | HTML 解析、DOM 与脚本交互、样式计算、资源加载和页面导航。 |
| [`src/ShoneHtml.Layout`](src/ShoneHtml.Layout) | 共享布局引擎，负责文本排版、分栏和表格布局等。 |
| [`src/ShoneHtml.AwAUI`](src/ShoneHtml.AwAUI) | AwAUI 页面绘制与输入交互。 |
| [`src/ShoneHtml.Worker`](src/ShoneHtml.Worker) | Windows 隔离渲染子进程入口，由宿主调用。 |
| [`samples/ShoneHtml.AwAUI.Demo`](samples/ShoneHtml.AwAUI.Demo) | 可切换脚本引擎和系统 WebView 的桌面浏览器示例。 |
| [`src/ShonePy`](src/ShonePy) | Python 前端、解释器、宿主 API 和基础值转换。 |
| [`src/ShoneLisp`](src/ShoneLisp) | Scheme 风格读取器、解释器及宿主 API。 |
| [`src/ShoneLua`](src/ShoneLua) | Lua 风格语法前端、解释器及宿主 API。 |
| [`src/ShoneProlog`](src/ShoneProlog) | Prolog 语法前端、统一与回溯搜索、宿主 API。 |
| [`tests/ShoneHtml.Tests`](tests/ShoneHtml.Tests) | DOM、脚本、资源加载、样式和布局测试。 |
| [`tests/ShoneHtml.AwAUI.Tests`](tests/ShoneHtml.AwAUI.Tests) | AwAUI 渲染与交互测试。 |
| [`tests/ShonePy.Tests`](tests/ShonePy.Tests) | Python 解释执行及跨语言值转换测试。 |
| [`tests/ShoneLisp.Tests`](tests/ShoneLisp.Tests) | Lisp 语法、运行时和宿主 API 测试。 |
| [`tests/ShoneLua.Tests`](tests/ShoneLua.Tests) | Lua 语法、运行时、宿主 API 和 Lisp/Lua CLI 集成测试。 |
| [`tests/ShoneProlog.Tests`](tests/ShoneProlog.Tests) | Prolog 查询与 CLI 集成测试。 |
| [ShoneJs 单元测试](tests/ShoneJS.Tests) | xUnit 语法、运行时和宿主集成测试。 |
| [ShoneJs Test262 runner](tests/ShoneJS.Test262) | 固定版本的 Test262 smoke 清单、上游语料及 runner。 |
| [`tools/ShoneHtml.SiteSmoke`](tools/ShoneHtml.SiteSmoke) | 禁用脚本，联网检查预设站点的导航和资源加载。 |
| [`tools/ShoneHtml.SiteCompare`](tools/ShoneHtml.SiteCompare) | 对比 V8 与 ShoneJs 加载站点后的 DOM、布局和脚本错误。仅用于可信站点。 |
| [`tools/ShoneHtml.HtmlDiff`](tools/ShoneHtml.HtmlDiff) | 对比 ShoneHtml 与本机无头 Edge 或 Chrome 的测试页面指标和截图。 |

## 许可

ShoneJs 和 ShonePy 均利用 gpt-sol-6.2 生成，再手工微调和修改，采用 MIT 许可证。见 [LICENSE](LICENSE)。

随仓库分发的 Test262 文件遵循其上游许可。见 [Test262 LICENSE](tests/ShoneJS.Test262/upstream/LICENSE)。

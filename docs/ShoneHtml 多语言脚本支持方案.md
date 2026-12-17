# ShoneHtml 多语言脚本支持

## Context

ShoneHtml 目前只发现并执行 `<script>`，JavaScript 引擎由页面/浏览器选项决定。ShoneLua、ShonePy、ShoneLisp、ShoneProlog、ShoneCs 已在解决方案内，但没有接入 HTML 页面。完成后，标准 `<script>` 保持现有调度和引擎选择；`<js>` 固定使用 ShoneJs；`<lua>`、`<py>`、`<lisp>`、`<prolog>`、`<cs>` 分别执行对应语言。每个页面按语言持有持久的独立运行时，同语言标签共享状态，不同语言不共享变量。

## Approach

在 ShoneHtml 的统一脚本发现与调度路径中加入专用标签；不改变 `<script>` 的经典脚本、外部引擎、module、async/defer 等原有规则。浏览器加载和 `HtmlPage.Parse` 都按文档顺序调度内联专用标签；专用语言标签只执行标签文本，不把 `src`、module 等 JavaScript 属性解释成该语言的加载语义。`EnableScripts`、browser 脚本策略、错误报告和现有脚本数量/时间上限继续覆盖新标签。

给各运行时补充最小宿主互操作入口，并以适配器提供共同的基础页面能力：`console.log/info/warn/error`，`window.document.title` 读写和 `window.location.href` 只读。Lua/Python/C# 使用各自可表达的对象/成员语法；Lisp 和 Prolog 暴露对应的过程/谓词形式。console 输出经页面选项回调交给宿主。每种语言继续使用其解释器的求值预算；为当前缺少总步数预算的 Prolog 搜索增加预算，并把取消检查接入长循环。

`<cs>` 使用 ShoneCs 的 Roslyn 公式脚本路径，增加独立受限模式：允许列表语法检查、最小 imports/references、窄类型的 globals，以及执行超时/取消。禁止单文件程序执行入口。此方案按用户选择实现，但受限 Roslyn 仍不构成强安全沙箱；只适用于受信任或受控输入。

## Changes

- `src/ShoneHtml/ShoneHtml.csproj`：引用 ShoneLua、ShonePy、ShoneLisp、ShoneProlog、ShoneSharp 项目。
- `src/ShoneHtml/HtmlPage.cs`、`HtmlScriptHost.cs`、`HtmlScriptLoading.cs`、`IHtmlScriptHost.cs`：统一专用标签发现、顺序执行、专用 ShoneJs 路由、页面级语言运行时生命周期、错误与取消/预算处理；保留标准 `<script>` 原路径。`HtmlPageOptions` 增加 console 输出回调。
- 新建 `src/ShoneHtml/HtmlLanguageScriptHost.cs`：集中管理页面级语言引擎实例和各语言的有限 window/document/console 桥接，完成跨语言值转换和宿主异常映射。
- `src/ShoneLua/LuaValue.cs`、`LuaEngine.cs`、`Runtime/LuaState.cs`、`Runtime/LuaInterpreter.cs`：增加受限表/原生函数宿主注册和成员读写支持。
- `src/ShonePy/Runtime/PyValue.cs`、`Runtime/PyInterpreter.cs`：增加显式宿主代理值与安全属性读写/调用分派。
- `src/ShoneLisp/Runtime/LispValue.cs`、`Runtime/LispInterpreter.cs`、`LispEngine.cs`：增加可注册宿主过程及受预算约束的 window/console 过程。
- `src/ShoneProlog/PrologEngine.cs` 及其搜索实现：增加注册/调用受限宿主谓词、搜索步数与取消检查；用确定性谓词表示 title/location/console 能力，避免 Prolog 回溯重复页面副作用。
- `src/ShoneSharp/CSharpEngine.cs`：新增受限公式执行入口与 Roslyn 语法/符号允许列表检查，避免默认通用 imports、全量程序集引用和单文件入口用于 `<cs>`。
## Edge cases and risks

- 自定义标签在 `HtmlPage.Parse` 与浏览器加载必须采用同一发现规则；只扩展一个入口会造成行为不一致。
- 未知标签中的源码不执行；专用语言标签有 `src` 时报告该语言的脚本错误并跳过，不能意外落入 JavaScript 路由。
- `<script>` 仍按现有 `ScriptEngine` 选择 ShoneJs/V8/Jaunt；`<js>` 始终使用 ShoneJs，即使页面标准脚本使用外部引擎。
- Lisp/Prolog 没有对象属性语法，使用相应语言惯用的受限过程/谓词名；宿主桥接不暴露任意 CLR 反射、文件、网络或服务定位能力。
- Roslyn 语法与符号限制可降低暴露面，但不能保证抵抗所有资源耗尽或运行时漏洞；强隔离需独立进程，本任务不实现进程沙箱。
- Prolog 的搜索预算、同步宿主回调以及页面取消必须在执行循环中检查，避免页面关闭后搜索继续运行。

## Verification

- `dotnet build src/ShoneHtml/ShoneHtml.csproj` 与 `dotnet build ShoneScript.slnx`，检查新增项目引用、语言桥接和现有标准脚本路径均可编译。
- 检查工作区差异，确保不覆盖当前已有的用户文档和结果文件。

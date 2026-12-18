# ShoneHtml.JsDiff

对照 **Microsoft.ClearScript.V8**、**ShoneJs** 与 **Jaunt** 的 JavaScript 解析/运行支持，以 V8 为参照输出统一差异报告，供开发团队定位需要修复的引擎能力缺口。

## 目录

- `ShoneHtml.JsDiff.csproj` — .NET 11 控制台项目，引用 `Microsoft.ClearScript.V8`、本地 `ShoneJs.dll` 与 Jaunt 工程。
- `corpus/features.json` — 探针库（ECMAScript 静态语法、动态内建、HTML5 DOM/Web API、负向对照）。每个探针声明 `mode`（`parse` / `run`）、`surface`（`core` / `dom`）、`source` 与可选 `expected`。
- `corpus/dom-shim.js` — 注入到 `surface=dom` 探针的引擎中立 DOM/Web API shim，保证三个引擎看到相同宿主表面；刻意规避 `call/apply/bind`、`arguments`、RegExp split、大小写转换等被测能力，避免噪声。
- `lib/ShoneJs.dll` — 本地 ShoneJs 程序集副本；可通过 MSBuild 属性 `-p:ShoneJsAssembly=<path>` 覆盖。
- `reports/unified-diff.md` / `reports/unified-diff.json` — 生成的统一报告。

## 运行

```bash
cd tools/ShoneHtml.JsDiff
dotnet run -c Release
```

可选项：

```bash
dotnet run -c Release -- --filter ES-P     # 只跑 ES-P 系列
dotnet run -c Release -- --md out/report.md --json out/report.json
dotnet run -c Release -- --corpus path/features.json --shim path/dom-shim.js
```

每个探针使用全新的引擎实例：V8 用 `Compile()` 判定解析、`Evaluate()` 判定运行；ShoneJs 用 `ParseScript()` 判定解析、`Execute()` 判定运行；Jaunt 用 `JsCompiler.CompileScript()` 判定解析、`JsEngine.Evaluate(JsScript)` 判定运行。ShoneJs/Jaunt 的结果均与 V8 对照；错误被归一化错误类别与单行消息后再比较。

## 差异分类

| 分类 | 含义 |
| --- | --- |
| 解析差异 | 一个引擎接受、另一个拒绝（解析器层面，优先修复） |
| 执行差异 | 双方均能解析，但仅一方运行时抛错 |
| 结果差异 | 双方均执行成功但完成值不同 |
| 错误类型差异 | 双方均抛错但错误类别不同 |
| 三引擎均拒绝 | 非法语法负向对照，非缺陷 |
| 与规范不符 | 引擎一致但与探针声明的期望值不符 |

报告另含 `Jaunt 待修正问题清单` 一节，只列出 Jaunt 与 V8 不一致的探针。HTML5 探针的差异来自引擎本身而非宿主绑定；真实 DOM 绑定一致性仍需通过 `ShoneHtml.AwAUI.Tests` 的页面级奇偶测试验证。

## 当前结果摘要（104 个探针，V8 为参照）

默认 `lib/ShoneJs.dll`（SHA256 `f9f55fed…`）为历史冻结版本：

- 三引擎一致 70，均拒绝 5，任一引擎差异 **29**；其中 ShoneJs 相对 V8 差异 **28**，Jaunt 相对 V8 差异 **2**。

换用当前 `src/ShoneJs` 构建（SHA256 `26c24c34…`）后：

- 三引擎一致 95，均拒绝 6，差异 **3**；ShoneJs 仅 ES-R024 `typeof structuredClone` 一项（暴露策略差异），Jaunt 仍为下列 2 项。
- Jaunt 的 2 项差异：ES-P034 装饰器语法（Stage-3 提案，V8 拒绝而 Jaunt 接受，报告标注为提示性）；ES-R023 `Intl.NumberFormat`（Jaunt 抛 `ReferenceError: Intl is not defined`，属于确实缺失的内建）。

页面级探针（`ShoneHtml.SiteCompare probe`）结果：V8 85/86、ShoneJs 85/86、Jaunt 84/86；三者唯一共同失败为 `canvas.webgl`（无 WebGL 环境），Jaunt 额外失败 `es.intl`。

详细逐条证据见 `reports/three-engine-diff.md`（默认 DLL）与 `reports/three-engine-diff-fresh-shone.json`（当前源码构建）；机器可读结果见对应 `.json`。合并说明见 `docs/shonejs-site-script-report-2026-12-17.md` 第 8 节。

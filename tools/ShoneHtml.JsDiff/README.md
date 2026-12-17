# ShoneHtml.JsDiff

对照 **Microsoft.ClearScript.V8** 与 **ShoneJs** 的 JavaScript 解析/运行支持，输出统一差异报告，供开发团队定位需要修复的引擎能力缺口。

## 目录

- `ShoneHtml.JsDiff.csproj` — .NET 11 控制台项目，引用 `Microsoft.ClearScript.V8` 与 `ShoneJs`。
- `corpus/features.json` — 探针库（ECMAScript 静态语法、动态内建、HTML5 DOM/Web API、负向对照）。每个探针声明 `mode`（`parse` / `run`）、`surface`（`core` / `dom`）、`source` 与可选 `expected`。
- `corpus/dom-shim.js` — 注入到 `surface=dom` 探针的引擎中立 DOM/Web API shim，保证两个引擎看到相同宿主表面；刻意规避 `call/apply/bind`、`arguments`、RegExp split、大小写转换等被测能力，避免噪声。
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

每个探针使用全新的引擎实例：V8 用 `Compile()` 判定解析、`Evaluate()` 判定运行；ShoneJs 用 `ParseScript()` 判定解析、`Execute()` 判定运行。错误被归一化错误类别与单行消息后再比较。

## 差异分类

| 分类 | 含义 |
| --- | --- |
| 解析差异 | 一个引擎接受、另一个拒绝（解析器层面，优先修复） |
| 执行差异 | 双方均能解析，但仅一方运行时抛错 |
| 结果差异 | 双方均执行成功但完成值不同 |
| 错误类型差异 | 双方均抛错但错误类别不同 |
| 双引擎均拒绝 | 非法语法负向对照，非缺陷 |
| 与规范不符 | 双方一致但与探针声明的期望值不符 |

HTML5 探针的差异来自引擎本身而非宿主绑定；真实 DOM 绑定一致性仍需通过 `ShoneHtml.AwAUI.Tests` 的页面级奇偶测试验证。

## 当前结果摘要（104 个探针）

- 双引擎一致 70，双引擎均拒绝 6，引擎差异 28。
- 解析差异 3：`static {}` 初始化块、`new.target`、`for await...of` 在 script 目标下的接受范围。
- 结果差异 1：`typeof Symbol.iterator`（V8 `symbol` / ShoneJs `undefined`）。
- 执行差异 24：集中在 ShoneJs 缺失或仅部分实现的能力，包括 `parseInt`、`arguments`、`Function.prototype.call/apply/bind`、大量 `String.prototype` 方法、`RegExp` 命名组与正则 split、`Number/Math/Date/Intl` 部分成员、`Array` 部分成员。

详细逐条证据见 `reports/unified-diff.md`；机器可读结果见 `reports/unified-diff.json`。

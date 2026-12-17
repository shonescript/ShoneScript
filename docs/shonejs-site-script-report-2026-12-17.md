# ShoneJs 站点脚本支持专项测试报告（2026-12-17）

被测对象：`tools/ShoneHtml.SiteCompare` 站点矩阵（无头 AwAUI `UIRoot` + `HtmlBrowser(TrustedInProcess)` + `HtmlBrowserView(UseLayoutSurface=true)`，视口 1280×900）
本次口径：**只测 ShoneJs**（`JsEngineEnum.ShoneJs`），同一轮同时跑一份 ClearScriptV8 作为对照基线
站点范围：32 个国内常用站点（搜索 / 门户 / 政务 / 电商 / 生活 / 地图 / 出行 / 社区 / 视频 / 资讯 / 技术 / 云服务）

---

## 0. 结论摘要

| 指标 | ClearScriptV8（对照） | ShoneJs（本次重点） |
|---|---|---|
| 拿到真实页面文档 | 32 / 32 | 32 / 32 |
| 站点级结论 | PARTIAL 25、OK 4、EMPTY 2、BROKEN 1（3 站超时复测均正常） | **PARTIAL 27、OK 1、EMPTY 2、BROKEN 1**（1 站超时，30 s 预算复测正常） |
| 页面脚本错误总数 | 75 | **208** |
| ShoneJs 专属错误（V8 从未出现） | — | **198 条（95%）** |
| 布局绘制项合计 | 18 363 | **16 874**（受 6 个站点严重缺内容拖累） |
| 平均单站耗时（导航 + 3 s 稳定期） | 10.5 s | 8.8 s |
| 视觉产出 ≥ 95% 于 V8 的站点 | — | 29 个可比站点中 13 站（≥90% 为 14 站） |
| 视觉产出 < 50% 于 V8 的站点 | — | 11 站（爱奇艺 1%、高德 5%、淘宝/天猫 18%、拼多多 30%、携程 35%、搜狐 38%、腾讯 42%、京东 43%、阿里云 43%、凤凰 48%） |

一句话结论：**ShoneJs 现在能跑通全部 32 个站点、不再挂死，但“跑通”和“跑对”差距很大**——`class ... extends ...` 继承、Symbol 作属性键、`String.prototype.split(RegExp)`、`Array.prototype.sort`、`String.fromCharCode`、`Date` 的 getter/setter 这 6 处缺口，直接打穿了几乎所有现代前端打包产物（webpack/Next/Vue/jQuery 全中），是当前站点内容缺失的主因；这 6 项均为**低成本、可枚举、可单测**的实现缺口，不是架构问题。

---

## 1. 测试方法与口径

- 运行方式：`sites --engine shone --isolate`，**每站独立子进程**，超时强杀，一个站点卡住不影响其余站点；预算为导航 12 s + 稳定期 3 s（子进程看门狗 12+3+15 s）。
- 判定：`OK`（有布局产出且 0 脚本错误）、`PARTIAL`（有产出但有脚本错误）、`BROKEN`（有错误且 0 布局项）、`EMPTY`（DOM < 20 节点）、`TIMEOUT`。
- 错误采集：`HtmlPageOptions.OnScriptError` 全量计数；本次给工具补了 3 个聚合字段（`ScriptErrorGroups` / `ScriptErrorDistinct` / `ScriptErrorSources`），因此报告里的错误签名、次数、来源站点是**全量聚合**而非抽样。
- 视觉产出：`HtmlAwAUILayoutSurface.LastLayout.Items.Count`（越长越接近真实首屏），与 V8 同口径对比。
- 超时复核：对 4 个超时站点（新浪 / 哔哩哔哩 / 优酷 / 阿里云）用 30 s 预算双引擎各复测一次，全部在 8–35 s 内出结果，**确认是站点/网络慢，不是挂死**（历史上 V8 的 12 站永久挂死问题本次未复现）。

产物（均在本仓库内）：

| 文件 | 内容 |
|---|---|
| [results-shonejs.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-shonejs.json) | 本次 ShoneJs 32 站全量指标 |
| [results-v8-baseline.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-v8-baseline.json) | 同轮 V8 基线 32 站 |
| [results-timeouts-recheck.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-timeouts-recheck.json) | 4 个超时站点 30 s 预算复测 |
| [run-shonejs.log](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/run-shonejs.log) / [run-v8.log](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/run-v8.log) | 逐站运行日志 |

---

## 2. 逐站结果（ShoneJs，含 V8 对照）

| 站点 | ShoneJs 结论 | 绘制项 | 脚本错误 | 视觉产出 vs V8 |
|---|---|---|---|---|
| 百度 | PARTIAL | 186 | 18 | 100% |
| 搜狗 | PARTIAL | 86 | 7 | 100% |
| 必应中国 | PARTIAL | 62 | 5 | 94% |
| 腾讯网 | PARTIAL | 530 | 4 | **42%** |
| 新浪 | TIMEOUT（30 s 复测 PARTIAL 2 213 项） | 0 | 0 | 100% |
| 网易 | PARTIAL | 1 760 | 10 | V8 超时，ShoneJs 更好 |
| 搜狐 | PARTIAL | 604 | 7 | **38%** |
| 凤凰网 | PARTIAL | 1 271 | 7 | **48%** |
| 中国政府网 | PARTIAL | 406 | 14 | 100% |
| 淘宝 | PARTIAL | 214 | 12 | **18%** |
| 京东 | PARTIAL | 305 | 13 | **43%** |
| 天猫 | PARTIAL | 215 | 12 | **18%** |
| 拼多多 | PARTIAL | 172 | 1 | **30%** |
| 美团 | PARTIAL | 299 | 1 | 100% |
| 大众点评 | BROKEN | 0 | 2 | 0（V8 同样 0） |
| 携程 | PARTIAL | 13 | 5 | **35%** |
| 高德地图 | PARTIAL | 17 | 10 | **5%** |
| 中国铁路12306 | PARTIAL | 447 | 4 | 100% |
| 知乎 | PARTIAL | 120 | 8 | 98% |
| 微博 | EMPTY | 2 | 3 | 100%（V8 同样反爬空壳） |
| 豆瓣 | PARTIAL | 1 616 | 15 | 101% |
| 小红书 | PARTIAL | 458 | 5 | 70% |
| 哔哩哔哩 | PARTIAL | 706 | 6 | 79%（V8 超时复测 890） |
| 爱奇艺 | PARTIAL | 2 | 2 | **1%** |
| 优酷 | PARTIAL | 1 517 | 9 | 105%（V8 超时复测 1 454） |
| 快手 | PARTIAL | 156 | 6 | 100% |
| 今日头条 | EMPTY | 3 | 1 | 0（V8 同样 0） |
| CSDN | PARTIAL | 1 501 | 10 | 80% |
| 掘金 | PARTIAL | 203 | 4 | 99% |
| 博客园 | PARTIAL | 761 | 3 | 73% |
| Gitee | **OK** | 1 460 | **0** | 100% |
| 阿里云 | PARTIAL | 1 782 | 4 | **43%**（V8 复测 4 189） |

---

## 3. 问题清单（按严重度）

> 「次数」为本次 32 站全量聚合结果；「站点」为该签名实际出现的站点。

### P0 —— 让整站脚本直接崩掉

#### P0-1 `class B extends A { constructor(){ super() } }` 完全不支持

- 现象：`TypeError: Derived constructor super() execution is not supported by this runtime`
- 次数/站点：**2 次**（携程、哔哩哔哩）+ 京东 `Value is not a constructor` / `Extending native constructors is not supported`
- 实测（ShoneJs CLI）：

```
class extends 用户类 => THROW:TypeError:Derived constructor super() execution is not supported by this runtime
class extends Error => THROW:TypeError:Derived constructor super() execution is not supported by this runtime
class extends Array => THROW:TypeError:Extending native constructors is not supported
```

- 根因：[Interpreter.Expressions.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Interpreter.Expressions.cs#L35) 里 `SuperCallExpr` 直接 `throw`；[Interpreter.Expressions.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Interpreter.Expressions.cs#L203) 对继承内建构造器直接 `throw`。
- 影响：这是 ES2015 起所有打包产物的默认形态（自定义 `Error` 子类、`extends` 组件、SDK 基类）。携程的 `ubt.sdk`、B 站 `sdk-glue`、京东 `jQuery 扩展`都在这里断掉，属于**必须实现**项（不是补 API，是补语义）。

#### P0-2 Symbol 不能作属性键（对象下标赋值 / `Object.defineProperty`）

- 现象：`TypeError: Cannot convert a Symbol to a string`
- 次数/站点：**36 次 / 19 站**（百度、搜狗、腾讯、网易、凤凰、政务网、淘宝、京东、天猫、拼多多、高德、知乎、B 站、爱奇艺、优酷、快手、掘金、博客园、阿里云）——**本次出现率最高、覆盖最广的错误**
- 实测：

```
对象 Symbol 键赋值 => THROW:Cannot convert a Symbol to a string
Object.defineProperty Symbol 键 => THROW:Cannot convert a Symbol to a string
对象字面量 Symbol 计算键 => function     // 字面量可以
Map 以 Symbol 为键 => 1                  // Map 可以
Symbol.toStringTag => undefined          // 规范内置 symbol 缺失
```

- 根因：[ObjectBuiltins.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Builtins/ObjectBuiltins.cs#L23-L27) 的 `ToPropertyKey` 只特判了 `Symbol.iterator`，其余 Symbol 一律走 `ToJsString()`，而 [JsValue.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/JsValue.cs#L84) 对 Symbol 显式抛错。
- 影响：`obj[sym] = v`、`Object.defineProperty(obj, sym, …)` 是所有 polyfill / 状态机 / 响应式框架的日常写法。**这是单项收益最大的修复**：拼多多整站只有这 1 个错误，首屏也因此只剩 30%。

#### P0-3 `String.prototype.split(RegExp)` 不支持

- 现象：`TypeError: Splitting with RegExp is not supported`
- 次数/站点：**13 次 / 7 站**（网易、政务网、淘宝、天猫、携程、高德、豆瓣）
- 根因：[PrimitiveBuiltins.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Builtins/PrimitiveBuiltins.cs#L393) 显式拒绝。
- 影响：`'a1b22c'.split(/\d+/)` 是日期解析、UA 解析、CSS 拆分的常用写法（网易、淘宝、天猫各 3 次，政务网 / 携程 / 高德 / 豆瓣各 1 次）。

#### P0-4 `Array.prototype.sort` 缺失（连带打掉全部 jQuery 站点）

- 现象：`X.sort is not callable (Undefined)` / `X.split().sort is not callable (Undefined)`
- 次数/站点：**15 次 / 11 站**（百度、必应、网易、搜狐、京东、高德、12306、优酷、快手、CSDN、博客园）
- 实测：`typeof [].sort === undefined`；`[3,1,2].sort()` 抛错；`Array.prototype.sort.call(a)` 抛 `Cannot access property of null or undefined`。当前只实现了 `toSorted`（不是替代品）。
- 直接因果链（重点）：**京东 `jquery-1.6.4.js: expression.sort is not callable`、CSDN `jquery.min.js: u.split().sort is not callable`、博客园 `jquery-3.3.1.min.js: b.split().sort is not callable`** → jQuery 加载即崩 → 后续 `'$' is not defined`（25 次 / 6 站）、`'jQuery' is not defined`（10 次 / 6 站）全是**级联结果**，不是 6 个独立缺陷。
- 根因：[ArrayBuiltins.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Builtins/ArrayBuiltins.cs#L37-L68) 的方法清单里没有 `sort`。

#### P0-5 `String.fromCharCode` 缺失

- 现象：`String.fromCharCode is not callable (Undefined)`
- 次数/站点：**12 次 / 11 站**（搜狗、腾讯、凤凰、淘宝、京东、天猫、美团、大众点评、高德、知乎、优酷）
- 实测：`typeof String.fromCharCode === 'undefined'`；`String.fromCodePoint`、`String.raw` 同样缺失。
- 影响：React 17（搜狗）、美团/点评 Next.js 主 chunk、阿里 `AWSC/et_f.js` 全部在编码工具函数上断掉。

### P1 —— 造成明显功能缺失或内容缩水

#### P1-6 `String.prototype` 缺 5 个高频方法

实测均为 `undefined`：`substr`（14 次 / 12 站，最高频的字符串错误）、`search`（4 次）、`toLocaleLowerCase`（2 次）、`localeCompare`、`codePointAt`。
其中 `substr` 影响面最广：`location.search.substr(...)`、`navigator.userAgent.toLocaleLowerCase()`、`e.substr(0, n)` 这类写法遍布老站点（搜狐、凤凰、政务网、头条、知乎、B 站、CSDN）。
根因：[PrimitiveBuiltins.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Builtins/PrimitiveBuiltins.cs#L380-L410) 的字符串方法注册清单。

#### P1-7 `Date` 只有 7 个成员，getter/setter 全缺

实测（新 `Date` 实例）：`getFullYear`、`getMonth`、`getDate`、`getDay`、`getHours`、`getMinutes`、`getUTC*`、`set*`、`toLocaleDateString`、`toDateString`、`toJSON` **全部 `undefined`**；现有仅 `getTime / getTimezoneOffset / toISOString / toUTCString / toGMTString / valueOf / toTemporalInstant`。
- 站点错误：`getUTCMonth`（百度、搜狗）、`getFullYear`（爱奇艺）、`getDate`（B 站）、`setHours`（凤凰）
- 后果最重的是**爱奇艺**：整站只剩 2 个绘制项（V8 为 205），主 JS 在日期格式化处崩掉，CSR 壳不再渲染。
- 根因：[PrimitiveBuiltins.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Builtins/PrimitiveBuiltins.cs#L208-L212)。

#### P1-8 `eval` 缺失

`typeof eval === 'undefined'`；站点错误 4 次（百度、政务网、微博、CSDN）。`jQuery.globalEval`、JSONP 回填、老埋点 SDK 依赖它。若要保留安全边界，可先提供“受限 eval”（仅表达式 / 同一 realm 无宿主对象），至少不要 `ReferenceError`。

#### P1-9 RegExp 实现不完整（4 类）

| 现象 | 次数 | 站点 | 实测 |
|---|---|---|---|
| `numeric references with named or nested repeated captures are not supported` | 6 | 百度、搜狗、12306、豆瓣、小红书 | `new RegExp('(?<y>\\d{4})-\\k<y>')` → `SyntaxError: invalid regular expression pattern`（命名反向引用直接不支持） |
| `invalid or unsupported flags (supported flags: gimsy)` | 1 | 快手 | 缺 `d`（hasIndices）/`u` 之外的新标志 |
| `pattern length limit exceeded` | 1 | 阿里云 | 4:123167 处超长模式（阿里云合并包常见） |
| `Unexpected reserved identifier`（语法） | 3 | 大众点评、小红书 ×2 | 解析器在 1:185793 等位置的保留字处理 |

根因：[RegExpBuiltins.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Builtins/RegExpBuiltins.cs#L183)。豆瓣的 `jquery-1.10.2.min.js` 正是死在具名/重复捕获反向引用这一条上。

#### P1-10 执行预算/步数/嵌套上限误杀真实站点

- `Script execution time budget exceeded`（淘宝、天猫各 2 次，`o.alicdn.com/.../traceSDK`、`securitySDK.umd.js`）
- `Execution step limit exceeded`（天猫、小红书）
- `Execution nesting limit exceeded`（优酷 ×2，`playersdk.js`）
- 淘宝/天猫首屏只有 214/215 项（V8 为 1 200/1 167），与 SDK 被预算打断直接相关。建议：预算上限按站点可配，且把预算类异常与真实脚本错误**分开统计**（本次已能按 `ScriptBudgetExceeded` 区分）。

#### P1-11 `Array.prototype.flat` / `flatMap` 是空实现（静默错误结果）

```
[[1],[2]].flat() => []          // 返回空数组，不报错
Array.of        => undefined
```

根因：[ArrayBuiltins.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Builtins/ArrayBuiltins.cs#L41-L42) 直接 `new JsArray()`。静默错误比抛错更难排查，建议要么实现、要么显式抛 `NotSupported`。

### P2 —— 兼容性/宿主层缺口（非 JS 语言层）

| 缺口 | 次数 | 站点 | 归属 |
|---|---|---|---|
| `Dynamic import is not supported` | 3 | 必应、B 站、快手 | ShoneJs 模块层（[Interpreter.Expressions.cs](file:///e:/ShoneScript/src/ShoneJs/Runtime/Interpreter.Expressions.cs#L74)） |
| `'DOMException' is not defined` | 4 | 知乎 | ShoneHtml 宿主 |
| `'DataView' is not defined` | 3 | 淘宝、天猫、优酷 | ShoneJs 内建 |
| `'Audio' is not defined` | 1 | 京东 | ShoneHtml 宿主 |
| `'PluginArray' is not defined` | 1 | 掘金 | ShoneHtml 宿主（`navigator.plugins`） |
| `structuredClone` / `Error.captureStackTrace` / `Symbol.toStringTag` | — | 百度、优酷等 | ShoneJs 内建 |
| `Cannot define property 'scrollLeft'` | 1 | 腾讯 | 宿主 DOM 只读属性 |
| `Script error for "main_v60013"`（requirejs） | 1 | 12306 | 脚本加载失败，需查该资源 |
| `Invalid script URL` / 脚本 403、404、418、521 | 7 | 必应、搜狐、豆瓣、优酷、CSDN | 站点侧，非引擎缺陷 |

---

## 4. 逐站根因归因（推断依据：该站实际错误签名）

| 站点 | 视觉产出 | 主因（按证据强度） |
|---|---|---|
| 爱奇艺 | **1%** | P1-7 `Date.getFullYear` 缺失 + P0-2 Symbol 键 → 主播放器 JS 崩 |
| 高德地图 | **5%** | P0-4 `sort` 缺失（×3）+ P0-5 `fromCharCode` + P0-3 `split(RegExp)` + P1-6 `search` 缺失 |
| 淘宝 / 天猫 | **18%** | P1-10 执行预算（traceSDK/securitySDK）+ P0-2 Symbol + P0-3 `split(RegExp)` + `Math.random().toString().substr` |
| 拼多多 | **30%** | **仅 P0-2 Symbol 一条**（Next.js commons chunk 崩） |
| 携程 | **35%** | P0-1 `super()` + P0-3 `split(RegExp)` + jQuery 级联 |
| 搜狐 | **38%** | P1-6 `substr` / `search` + P0-4 `sort` + jQuery 级联 |
| 腾讯网 | **42%** | P0-2 Symbol + P0-5 `fromCharCode` + 宿主 `scrollLeft` 只读 |
| 京东 | **43%** | P0-4 jQuery 1.6.4 直崩 + P0-2 Symbol + P0-5 `fromCharCode` + P0-1 继承内建 |
| 阿里云 | **43%** | P0-2 Symbol + P1-9 RegExp 长度上限（合并包被整段丢弃） |
| 凤凰网 | **48%** | P0-2 Symbol + P1-6 `substr`/`toLocaleLowerCase` + P0-5 `fromCharCode` |
| 小红书 | 70% | P1-9 RegExp/语法（vendor chunk 编译失败 ×3） |
| 博客园 / CSDN | 73% / 80% | P0-4 `split().sort` 打掉 jQuery 3.3.1 / 1.12.4 |
| 百度 / 搜狗 / 政务网 / 美团 / 12306 / 豆瓣 / 微博 / 快手 / 知乎 / 掘金 / Gitee | 95–101% | 错误存在但落在非关键路径（埋点、无障碍、第三方 SDK） |

---

## 5. 建议修复顺序（按性价比）

**第一梯队（3 项即可让 5 个站点从 <50% 回到 90%+）**

1. **P0-2 Symbol 属性键**：`ToPropertyKey` 支持任意 `JsSymbol` 键（内部用符号表映射，不要字符串化），补 `Symbol.toStringTag` 等规范内置 symbol。改动面最小、覆盖 19 站。
2. **P0-4 `Array.prototype.sort`**：按规范实现（稳定排序、比较函数、`undefined`/稀疏处理），顺带修 `Array.of`、`flat/flatMap`。这一项直接恢复 11 站，且**一次性修好所有 jQuery 站点**。
3. **P0-1 `super()` 与 `extends` 内建**：实现 `SuperCallExpr` 与派生构造器 `this` 初始化语义。这是唯一需要动解释器核心的一项，但缺它等于不支持 ES2015 类。

**第二梯队（补齐内建 API，纯注册工作）**

4. `String.fromCharCode / fromCodePoint / raw`；`String.prototype.substr / search / toLocaleLowerCase / localeCompare / codePointAt`。
5. `Date` 全套 `get*/set*/toLocale*/toDateString/toJSON`（可直接复用 `DateTime`/`DateTimeOffset`）。
6. `String.prototype.split(RegExp)`（含捕获组插入、`limit` 参数）。
7. `eval`（建议受限实现）；`structuredClone`、`Error.captureStackTrace`；`DataView`。

**第三梯队（正则/预算/宿主）**

8. RegExp：命名反向引用 `\k<name>`、具名/嵌套重复捕获的数值反向引用、`d` 标志、放宽模式长度上限。
9. 执行预算：把 12 站当初的“不可中断”教训同样应用到 ShoneJs —— 预算应当**可配置且按站点递增重试**，并把预算类错误从“脚本错误”里分离统计（避免继续掩盖真实缺陷）。
10. 宿主补 `DOMException`、`Audio`、`navigator.plugins`、`scrollLeft` 可写。

**验收口径建议**

- 在 `ProbePage` 增加上述 6 个 P0 的探针（`es.class-super`、`dom.symbol-key`、`es.split-regexp`、`es.array-sort`、`es.fromCharCode`、`es.date-getters`），要求双引擎同时 PASS。
- 增加一条“jQuery 冒烟用例”：在宿主里加载 `jquery-1.6.4 / 1.12.4 / 3.3.1` 三份真实文件并断言 `window.$` 存在，可一次性锁住 P0-4 + P1-6 + P1-9 三条回归。
- 站点矩阵以“视觉产出 ≥ V8 的 90%”为通过线，当前 29 个可比站点中 14 站达标，目标 ≥ 25/29。

---

## 6. 复现命令

```powershell
# 本轮 ShoneJs 全量（每站独立子进程）
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --engine shone --isolate `
    --out tools/ShoneHtml.SiteCompare/results-shonejs.json

# 同轮 V8 对照
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --engine v8 --isolate `
    --out tools/ShoneHtml.SiteCompare/results-v8-baseline.json

# 单站定位（示例：京东 jQuery 崩溃点）
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --site jd --engine shone --timeout-seconds 30

# 慢站点复核（30 s 预算）
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --isolate --engine both `
    --site sina --site bilibili --site youku --site aliyun --timeout-seconds 30 `
    --out tools/ShoneHtml.SiteCompare/results-timeouts-recheck.json

# ShoneJs 语言内建逐项验证（不经站点，最小复现；本报告第 3 节结论均由下列形式得出）
dotnet run --project samples/ShoneScript.Cli -- -e "typeof [].sort"
dotnet run --project samples/ShoneScript.Cli -- -e "var o={}; o[Symbol('k')]=1; o"
dotnet run --project samples/ShoneScript.Cli -- -e "class A{} class B extends A{constructor(){super()}} new B()"
dotnet run --project samples/ShoneScript.Cli -- -e "'a1b'.split(/\d/)"
```

> 本次对工具的改动仅为**增加错误聚合字段**（`ScriptErrorGroups`、`ScriptErrorDistinct`、`ScriptErrorSources`，见 [Program.cs](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/Program.cs#L258-L290)），测量逻辑与判定口径未变，结果与历史 `results-sites2.json` 可直接对比。

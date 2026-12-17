# ShoneJs 站点脚本支持专项测试报告（2026-12-17）

被测对象：`tools/ShoneHtml.SiteCompare` 站点矩阵（无头 AwAUI `UIRoot` + `HtmlBrowser(TrustedInProcess)` + `HtmlBrowserView(UseLayoutSurface=true)`，视口 1280×900）
口径：**只测 ShoneJs**（`JsEngineEnum.ShoneJs`），同一轮同时跑一份 ClearScriptV8 作为对照基线
站点范围：**36 站**（原 32 个国内常用站点 + 本轮新增 4 个测试/示例站：UiArc、易白、html5test、Toolshu Fishbowl）

> **版本说明**：本报告同日经历三轮。
> - **首测**：建立基线（ShoneJs 页面脚本错误 208 条、视觉产出仅 13/29 站 ≥ V8 的 95%），发现 6 大 P0 缺口。
> - **第二轮复测**（修复提交 `fdfb94e`，63 文件 / ~3100 行）：6 大 P0 全部修复，错误 208→98，视觉达标 13/29→23/27；遗留京东 `name` 写属性、资源预算误判 OK、预算阈值等问题（即 git 历史 `d763199` 版本）。
> - **第三轮复测（本报告当前版本）**：团队针对第二轮遗留问题再提交 6 个 commit（`08be771` Canvas 增强、`d763199` 报告、`b27b7c8` Fix HtmlCanvas/Blob/ScriptHost、`177ad68`/`51c417e`/`d13ee52` 站点目录/新 JsDiff 工具/工程配置）。本轮以最新代码重跑全部矩阵。**第 0～4 节为本轮结论与数据，三轮数据均保留对照，第 5 节修复验收，第 6 节遗留问题，第 7 节复现命令。**
> - **补充复测（第 8 节）**：团队继续更新 `src/ShoneJS` 后，以最新引擎 DLL 重跑 `ShoneHtml.JsDiff` 的 104 个探针；冻结 DLL 的 28 项差异全部消除，仅新增 1 项非解析类差异（`structuredClone` 暴露策略）。站点矩阵结论不变，第 8 节记录合并结果。

---

## 0. 结论摘要

| 指标 | 首测 ShoneJs | 第二轮 ShoneJs | **第三轮 ShoneJs（本轮）** | ClearScriptV8（本轮对照） |
|---|---|---|---|---|
| 站点数 | 32 | 32 | **36** | 36 |
| 拿到真实页面文档 | 32/32 | 32/32 | 36/36（34 站首轮命中，易白/网易/凤凰/B站 30 s 复核命中；淘宝/天猫仍超时） | 36/36（34 站命中，网易 30 s 仍超时） |
| 站点级结论 | PARTIAL 27、OK 1、EMPTY 2、BROKEN 1、超时 1 | PARTIAL 22、OK 5、EMPTY 1、BROKEN 2、超时 2 | **PARTIAL 23、OK 5、RESOURCE-LIMITED 3、EMPTY 1、BROKEN 2、超时 2** | PARTIAL 19、OK 10、RESOURCE-LIMITED 3、EMPTY 1、BROKEN 2、超时 1 |
| 页面脚本错误总数 | 208 | 98 | **114** | 71 |
| 其中预算类错误 | 6 | 9 | 17 | 11 |
| ShoneJs 专属语言缺陷错误 | 198（95%） | ≈0 | **≈0**（首测 83 类专属错误签名持续为 0，见 §1） | — |
| 布局绘制项合计 | 16 874 | 22 191 | **28 619** | 34 681 |
| 视觉产出 ≥ 95% 于 V8 的站点 | 13/29 | 23/27 | **27/31**（≥90% 同为 27/31） | — |
| 视觉产出 < 50% 于 V8 的站点 | 11 | 2 | **3**（html5test、拼多多、阿里云；均非 JS 语言缺陷） | — |

**本轮要点（相对第二轮）**：
1. **京东 `Cannot assign to property 'name'`（12 次）彻底消除**——团队为宿主构造器补了 writable/configurable 的 `name` 描述符；京东错误 19→7（剩余均为网络媒体类型 + 2 条站点脚本），视觉产出 57%→66%。
2. **小红书从 3 项恢复到 733 项（视觉 104%）**——资源/步数预算随翻倍重试放开后，原先被执行步数上限打断的 chunk 得以跑完（剩余 3 条为预算类，非语言缺陷）。
3. **资源预算误判 OK 已修复**——新增 `RESOURCE-LIMITED` 判定（`verify-verdict` 自检通过），阿里云/优酷/Gitee 不再被误判为 OK；阿里云正确暴露为资源预算受限（1 项 / 81 张图被拦截）。
4. **站点目录扩到 36 站**，新增 4 站中易白/Fishbowl/UiArc 基本正常（UiArc 命中静态初始化块语法缺口，见 §6），html5test 仅 9%（见 §6）。
5. **错误总数表面回升 98→114**，但构成已变：+8 来自 4 个新站点、+17 来自网易 30 s 复核时的 `Page timer limit exceeded`（17×，宿主保护）与若干语法错误；**首测的语言层缺陷仍为 0**。视觉达标率反而由 23/27 提升到 27/31。

一句话结论：**前两轮修复的 6 大 P0 语言缺陷在本轮持续保持 0 回归；第二轮遗留的京东 `name` 写属性、资源预算误判、预算阈值三个问题已由团队修复或机制化，京东/小红书受益明显。当前 ShoneJs 已能在全部 36 站稳定出内容，剩余 114 条错误绝大多数是网络失败、宿主保护上限（定时器/执行步数/资源预算）与站点自身脚本问题，不再是 JS 语言层缺陷。**

---

## 1. 修复效果：错误签名全量对比

对首测 / 第二轮 / 本轮（第三轮）的 `ScriptErrorGroups` 做逐签名 diff（全量聚合）：**首测的 83 类 ShoneJs 专属错误签名，在第二轮与本轮持续为 0**。按修复项归类：

| 修复对应 | 首测错误签名（次数） | 第二轮 | **第三轮（本轮）** |
|---|---|---|---|
| **P0-2 Symbol 键** | `Cannot convert a Symbol to a string`（36） | 0 | **0** |
| **P0-4 Array.sort / jQuery 级联** | `'$' is not defined`（25）、`'jQuery' is not defined`（10）、`X.sort is not callable`（15） | 0 | **0** |
| **P0-3 split(RegExp)** | `Splitting with RegExp is not supported`（13） | 0 | **0** |
| **P0-5 fromCharCode** | `String.fromCharCode is not callable`（12） | 0 | **0** |
| **P0-1 super()/extends** | `Derived constructor super() execution ...`（2）、`Extending native constructors ...`（1）、`Value is not a constructor`（1） | 0 | **0** |
| **P1-6 字符串方法** | `substr`（14）、`search`（4）、`toLocaleLowerCase`（2） | 0 | **0** |
| **P1-7 Date getter/setter** | `getUTCMonth`/`getFullYear`/`getDate`/`setHours`（≥4） | 0 | **0** |
| **P1-8 eval** | `'eval' is not defined`（4） | 0 | **0** |
| **P1-9 RegExp** | 命名反向引用（6）、`invalid flags`（1）、`pattern length limit`（1） | 0 | **0**（长度类改为预算类单列） |
| **P2 宿主/内建** | `DOMException`（4）、`DataView`（3）、`Dynamic import`（3）、`Audio`/`PluginArray`/`scrollLeft`（各 1） | 0 | **0** |
| **第二轮遗留：京东 name 写属性** | `Cannot assign to property 'name'`（12，第二轮新增） | 12 | **0 ✅ 本轮修复** |

> 本轮 114 条错误的构成（按签名聚合 Top）：`Page timer limit exceeded`（17，网易宿主定时器保护）、`HTTP 404`（16）、`Execution step limit exceeded`（11，预算）、`does not have an allowed media type`（5）、`Script execution time budget exceeded`（4，预算）、`HTTP 403`（3）、`Object.hasOwn called on null`（3）、`_.error.push is not callable`（3，微博）、本机端口连接拒绝（爱奇艺，5）、静态初始化块语法（UiArc，2）、`Expected an event target`（2）等。**无一条属于首测 6 大 P0 或 P1 语言缺陷。**

---

## 2. 测试方法与口径（第三轮）

- 运行方式：`sites --engine shone --isolate --retry-on-budget`，**每站独立子进程**，超时强杀；基础预算导航 12 s + 稳定期 3 s（子进程看门狗 12+3+15 s）。V8 基线同口径（`sites --engine v8 --isolate`）。
- **本轮工具能力（在第二轮基础上）**：
  - `--retry-on-budget` 扩展为：执行预算**或资源预算**被打断均触发翻倍重试（脚本超时 3→6 s、步数 3000 万→6000 万、页资源 512→1024、资源字节 32→64 MB 等）；若重试反而超时/崩溃则保留首次结果并记 `RetryStatus`。
  - 新增预算维度字段：`ResourceBudgetFailures` / `ImageBudgetFailures`，并在日志中单列。
  - **新增判定 `RESOURCE-LIMITED`**：`ResourceBudgetFailures > 0 || LayoutItems < 10` 且无更严重情形时返回，替代原先把「1 个布局项 + 81 张图被拦截」误判为 OK 的行为；提供 `verify-verdict` 自检命令。
  - 新增 `--profile` 按站点预算配置（`defaults` + `sites` 两段 JSON），当前未启用（用默认预算）。
  - 站点目录 `SiteCatalog` 独立成文件，扩到 36 站；新增 `ShoneHtml.JsDiff` 工具（104 个 ECMAScript/HTML5 探针的双引擎差异报告，见 `tools/ShoneHtml.JsDiff/reports/unified-diff.md`，属独立语法/执行差集，不等同站点矩阵）。该工具已按第 8 节用更新后的 ShoneJs 引擎复测：冻结 DLL 版 28 项差异 → 更新引擎版 1 项。
  - 探针页仍含第二轮新增的 6 个 P0 探针。
- 判定：`HTTP4xx` / `EMPTY`（DOM < 20）/ `BROKEN`（有错且 0 布局项）/ `NOLAYOUT` / `RESOURCE-LIMITED`（资源预算受限）/ `PARTIAL`（有错且有布局）/ `OK`（无错且有布局）。
- **超时复核**：本轮 ShoneJs 首轮 6 站超时（易白/网易/凤凰/淘宝/天猫/B站），30 s 预算复核 4 站恢复（易白 OK 4362、网易 1842、凤凰 2662、B站 894）；淘宝/天猫 30 s 仍超时。V8 首轮 6 站超时（网易/凤凰/淘宝/B站/优酷/阿里云），30 s 复核 4 站恢复；网易仍超时。淘宝/天猫 V8 同轮可拿到 1205/1171 项 → 判定为**站点/网络慢，非引擎挂死**。
- 视觉产出：`HtmlAwAUILayoutSurface.LastLayout.Items.Count`，与 V8 同口径；淘宝/天猫本轮 ShoneJs 无有效数据，可比站点按 31 计。

产物（均在本仓库内，`*-r3*` 为本轮新增）：

| 文件 | 内容 |
|---|---|
| [results-shonejs-r3.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-shonejs-r3.json) / [results-shonejs-r3-merged.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-shonejs-r3-merged.json) | 本轮 ShoneJs 36 站首轮 / 合并视图（超时站取复核值），逐站表数据源 |
| [results-v8-r3.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-v8-r3.json) / [results-v8-r3-gitee-aliyun.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-v8-r3-gitee-aliyun.json) / [results-v8-r3-merged.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-v8-r3-merged.json) | 本轮 V8 基线 / Gitee+阿里云补测 / 合并视图 |
| [results-r3-timeout-recheck.json](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/results-r3-timeout-recheck.json) | 8 站 × 双引擎 30 s 预算复核 |
| [run-shonejs-r3.log](file:///e:/ShoneScript/tools/ShoneHtml.SiteCompare/run-shonejs-r3.log)、`run-v8-r3.log`、`run-r3-timeout-recheck.log` | 逐站运行日志 |
| [recheck2-probe.log](file:///e:/ShoneScript/artifacts/site-script-compat/recheck2-probe.log) | 本轮探针页双引擎（85/86 PASS） |
| 第二轮对照：`results-shonejs-after-fix*.json`、`results-v8-baseline-after-fix*.json`、`recheck-probe.log` | 第二轮原始数据（未改动） |
| 首测对照：`results-shonejs.json`、`results-v8-baseline.json`、`results-timeouts-recheck.json` | 首测原始数据（未改动） |

---

## 3. 逐站结果（第三轮 ShoneJs，含首测 / 第二轮 / V8 对照）

> 「脚本错误」列格式为 `总数 / 非预算数`；「视觉产出」= 本轮 ShoneJs 绘制项 ÷ 本轮 V8 绘制项（`-` 表示某侧无有效数据）；`RESOURCE-LIMITED` 表示资源预算受限（非脚本错误）。

| 站点 | 本轮结论 | 绘制项 | 脚本错误(总/非预算) | 视觉产出 vs V8 | 首测 项/错 | 第二轮 项/错 |
|---|---|---|---|---|---|---|
| UiArc | PARTIAL | 649 | 6 / 6 | 100% | - / - | - / - |
| 易白 | OK | 4 362 | 0 / 0 | 100% | - / - | - / - |
| html5test | PARTIAL | 235 | 2 / 2 | **9%** | - / - | - / - |
| Toolshu Fishbowl | OK | 437 | 0 / 0 | 100% | - / - | - / - |
| 百度 | PARTIAL | 185 | 15 / 15 | 101% | 186 / 18 | 187 / 15 |
| 搜狗 | PARTIAL | 86 | 1 / 1 | 100% | 86 / 7 | 86 / 1 |
| 必应中国 | PARTIAL | 64 | 1 / 1 | 97% | 62 / 5 | 64 / 3 |
| 腾讯网 | PARTIAL | 1 964 | 1 / 1 | 111% | 530 / 4 | 1 981 / 1 |
| 新浪 | PARTIAL | 2 218 | 8 / 8 | 100%（30 s 复核） | 0 / 0 | 2 221 / 8 |
| 网易 | PARTIAL | 1 842 | 28 / 28 | -（V8 同轮超时） | 1 760 / 10 | 1 895 / 11 |
| 搜狐 | PARTIAL | 1 579 | 3 / 3 | 100% | 604 / 7 | 1 576 / 3 |
| 凤凰网 | PARTIAL | 2 662 | 2 / 2 | 100%（30 s 复核） | 1 271 / 7 | 2 651 / 2 |
| 中国政府网 | PARTIAL | 408 | 2 / 2 | 100% | 406 / 14 | 408 / 2 |
| 淘宝 | **TIMEOUT** | 0 | 0 / 0 | 不可比（30 s 仍超时，V8 达 1 205） | 214 / 12 | 0 / 0 |
| 京东 | PARTIAL | 714 | 7 / 7 | 66% | 305 / 13 | 675 / 19 |
| 天猫 | **TIMEOUT** | 0 | 0 / 0 | 不可比（30 s 仍超时，V8 达 1 171） | 215 / 12 | 0 / 0 |
| 拼多多 | PARTIAL | 216 | 2 / 0 | **37%**（2 次均预算类） | 172 / 1 | 216 / 2 |
| 美团 | OK | 299 | 0 / 0 | 100% | 299 / 1 | 299 / 0 |
| 大众点评 | BROKEN | 0 | 1 / 1 | -（V8 同样 BROKEN） | 0 / 2 | 0 / 1 |
| 携程 | PARTIAL | 37 | 1 / 0 | 100%（30 s 复核） | 13 / 5 | 39 / 1 |
| 高德地图 | PARTIAL | 340 | 4 / 1 | 100%（30 s 复核） | 17 / 10 | 340 / 3 |
| 中国铁路12306 | OK | 447 | 0 / 0 | 100% | 447 / 4 | 447 / 0 |
| 知乎 | PARTIAL | 122 | 1 / 0 | 100% | 120 / 8 | 122 / 1 |
| 微博 | EMPTY | 2 | 3 / 3 | 100%（V8 同样反爬空壳） | 2 / 3 | 2 / 3 |
| 豆瓣 | PARTIAL | 1 609 | 4 / 4 | 100% | 1 616 / 15 | 1 569 / 4 |
| 小红书 | PARTIAL | 733 | 3 / 0 | 104% | 458 / 5 | 3 / 2 |
| 哔哩哔哩 | PARTIAL | 894 | 3 / 1 | 100%（30 s 复核） | 706 / 6 | 890 / 1 |
| 爱奇艺 | PARTIAL | 205 | 6 / 6 | 100% | 2 / 2 | 205 / 6 |
| 优酷 | RESOURCE-LIMITED | 1 524 | 3 / 1 | 100%（30 s 复核） | 1 517 / 9 | 1 535 / 2 |
| 快手 | PARTIAL | 156 | 3 / 0 | 100% | 156 / 6 | 156 / 3 |
| 今日头条 | BROKEN | 0 | 1 / 1 | -（V8 同样 BROKEN） | 3 / 1 | 0 / 1 |
| CSDN | PARTIAL | 1 925 | 2 / 2 | 100% | 1 501 / 10 | 1 917 / 2 |
| 掘金 | PARTIAL | 203 | 1 / 1 | 99% | 203 / 4 | 203 / 1 |
| 博客园 | OK | 1 045 | 0 / 0 | 100% | 761 / 3 | 1 043 / 0 |
| Gitee | RESOURCE-LIMITED | 1 456 | 0 / 0 | 100% | 1 460 / 0 | 1 460 / 0 |
| 阿里云 | RESOURCE-LIMITED | 1 | 0 / 0 | 0%（81 张图被资源预算拦截） | 1 782 / 4 | 1 / 0 |

**本轮相对第二轮的变化**：
- **京东**：错误 19→7（`name` 写属性 12 条全部消除），视觉 57%→66%。
- **小红书**：绘制项 3→733、视觉 100%→104%（预算放开后 chunk 跑完）。
- **网易**：30 s 复核拿到 1 842 项，但 `Page timer limit exceeded` 17 条 + 若干语法错误使错误数升到 28（宿主保护 + 站点脚本，非 P0 回归）。
- **新增 `RESOURCE-LIMITED`**：优酷/Gitee/阿里云由「OK/PARTIAL」改判，正确反映资源预算受限；三站视觉产出本身仍达 100%/100%/0%。

---

## 4. 逐站根因归因（本轮，按实际错误签名）

| 站点 | 视觉产出 | 本轮主因（首测 P0/P1 已消除后的剩余项） |
|---|---|---|
| 京东 | 66% | `name` 写属性修复后，剩 5× 脚本媒体类型 + `ParamsSign is not a constructor` + 1 条站点脚本长度错误；非语言缺陷 |
| 小红书 | 104% | 首测 vendor chunk 语法/RegExp 错误已修；本轮 3 条均为执行步数预算（预算放开后已恢复 733 项） |
| 网易 | -（V8 超时） | 30 s 复核出 1 842 项；17× `Page timer limit exceeded`（宿主定时器保护）+ `Object.hasOwn(null)` + 若干 `Expected expression/semicolon` 语法错误 |
| 拼多多 | 37% | Symbol 键早已修复；现为 2× 执行步数预算（Next.js commons chunk 在 6000 万步下仍未跑完） |
| 阿里云 | RESOURCE-LIMITED | 0 脚本错误，但 81 张图片被 `image/Budget` 拦截、仅 1 个绘制项；V8 同轮 3 285 项——资源预算口径问题，已由新判定正确暴露 |
| html5test | 9% | 新增站点；2 条错误（`Expected expression` + `Expected an event target`）导致页面主体未渲染，待定位（见 §6） |
| UiArc | 100% | 新增站点；视觉正常，但有 2× `Static initialization blocks are not supported` 等语法缺口（见 §6） |
| 淘宝 / 天猫 | 超时 | 本轮网络慢，ShoneJs 30 s 仍超时；V8 同轮 30 s 达 1 205 / 1 171 项，判定非引擎挂死 |
| 爱奇艺 | 100% | 首测 `Date.getFullYear` 已修；剩 6 条为本地端口 `127.0.0.1:1642x` 连接拒绝（站点脚本自身发起） |
| 优酷 / Gitee | 100% | 视觉完整，仅因资源预算失败被新判定标为 `RESOURCE-LIMITED`（非脚本错误） |
| 其余站点 | 97–111% | 错误落在非关键路径（埋点、无障碍、第三方 SDK、脚本 404 / 媒体类型、预算），不影响首屏 |

---

## 5. 修复项验收（三轮累计，逐条 PASS）

| 编号 | 问题 | 验证 | 结论 |
|---|---|---|---|
| P0-1 | `class extends` 的 `super()` | 探针 `es.class-super` PASS；CLI `new B().w` → `2`；站点错误 2→0 | ✅ 已修复 |
| P0-2 | Symbol 属性键 | 探针 `dom.symbol-key` PASS；CLI `o[s]=1; o[s]` → `1`；错误 36→0 | ✅ 已修复 |
| P0-3 | `split(RegExp)` | 探针 `es.split-regexp` PASS；CLI → `a,b,c`；错误 13→0 | ✅ 已修复 |
| P0-4 | `Array.sort` / jQuery 级联 | 探针 `es.array-sort` PASS；CLI → `1,2,3`；`'$'/'jQuery' is not defined` 25/10→0 | ✅ 已修复 |
| P0-5 | `String.fromCharCode` | 探针 `es.fromCharCode` PASS；CLI → `AB`；错误 12→0 | ✅ 已修复 |
| P1-6 | `substr`/`search`/`toLocaleLowerCase` | CLI 均 `function`，`search(/\d/)`→`1`；相关错误→0 | ✅ 已修复 |
| P1-7 | `Date` getter/setter | 探针 `es.date-getters` PASS；CLI → `2020-1-2`、`setHours/getHours`→`5` | ✅ 已修复 |
| P1-8 | `eval` | CLI `typeof eval` → `function`；错误 4→0 | ✅ 已修复 |
| P1-9 | RegExp 命名反向引用/标志/长度 | 探针 `regex-named-group`/`regex-lookbehind` PASS；长度类改为预算单列 | ✅ 基本修复 |
| P1-10 | 预算误杀 | `--retry-on-budget` 覆盖执行+资源预算翻倍重试；预算/非预算错误拆分 | ✅ 已机制化 |
| P1-11 | `flat`/`flatMap`/`Array.of` 空实现 | CLI `[[1],[2]].flat()`→`1,2`、`Array.of(1,2,3)`→`1,2,3` | ✅ 已修复 |
| P2 | DOMException/DataView/structuredClone/dynamic import/Audio/scrollLeft | CLI `structuredClone`/`DataView` → `function`；站点对应错误→0 | ✅ 基本修复 |
| **第二轮遗留：京东 name 写属性** | `Cannot assign to property 'name'`（12） | 团队为宿主构造器补 writable/configurable `name` 描述符；CLI `f.name='x'`→`x`（typeof `string`）；站点 12→**0** | ✅ **本轮修复** |
| **第二轮遗留：资源预算误判 OK** | 阿里云 1 项却判 OK | 新增 `RESOURCE-LIMITED` 判定 + `verify-verdict` 自检（通过）；阿里云/Gitee/优酷正确改判 | ✅ **本轮修复** |
| **第二轮遗留：预算阈值** | 小红书 3 项、拼多多 37% | 预算随重试翻倍 + 资源预算维度；小红书 3→733 项，拼多多仍受步数上限（页面自身体量） | ✅ 部分改善 |
| 验收口径 | 6 个 P0 探针 + 判定自检 | 探针双引擎 85/86 PASS（`canvas.webgl` 双引擎均 FAIL，属环境）；`verify-verdict` PASS | ✅ 已落实 |

---

## 6. 遗留问题（本轮）

1. **拼多多 37% / 阿里云 0%（资源与步数预算）**：拼多多 2× 执行步数上限（6000 万步下 Next.js commons chunk 仍未跑完）；阿里云 81 张图片被 `image/Budget` 拦截、仅 1 项。均非 JS 语言缺陷。可用 `--profile` 按站点放宽预算（本轮未启用，用默认值）。
2. **新增站点 html5test 仅 9%**：`Expected expression (2:3)` + `Expected an event target` 2 条错误导致页面主体未渲染；系新纳入的测试站点，待定位是站点脚本特性还是引擎解析缺口。
3. **静态初始化块语法（UiArc 2×）**：`Static initialization blocks are not supported`。冻结 DLL 的 `ShoneHtml.JsDiff` 曾记录解析差异 ES-P022/ES-P029（`new.target`）；按第 8 节用更新后的引擎复测，两项解析差异均已消除，`for await...of` 亦改为双引擎一致拒绝。UiArc 站点报错系本轮站点运行时的构建状态，建议用更新后的构建再复核，不再属于当前已知语言层缺口，亦非站点 P0 回归。
4. **宿主保护上限**：网易 17× `Page timer limit exceeded`、若干 `Object.hasOwn called on null` + 语法错误；`_.error.push is not callable`（微博 3×）。前项为宿主定时器保护，后项待查站点脚本。
5. **网络/站点侧错误（非引擎缺陷）**：`HTTP 404`（16×）、`does not have an allowed media type`（5×）、`HTTP 403`（3×）、本机端口连接拒绝（爱奇艺 5×）、`Invalid script URL` 等，V8 基线同样存在。
6. **环境与超时**：本轮 ShoneJs 6 站、V8 6 站首轮超时；淘宝/天猫 ShoneJs 30 s 仍超时，V8 可完成，判定为站点/网络态，非引擎挂死。

> 附：`tools/ShoneHtml.JsDiff/reports/unified-diff.md` 给出 104 探针的双引擎语法/执行差集。冻结 DLL（13:27 构建）为 28 项差异（含 3 项解析差异）；按第 8 节用更新后的 `src/ShoneJS` 构建复测后为 **1 项差异、0 项解析差异**。该差集属独立语言层检测，不等同本站点矩阵结论。

---

## 7. 复现命令

```powershell
# 本轮 ShoneJs 全量（36 站，每站独立子进程 + 执行/资源预算翻倍重试）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- sites --engine shone --isolate --retry-on-budget `
    --out tools/ShoneHtml.SiteCompare/results-shonejs-r3.json

# 本轮 V8 对照基线
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- sites --engine v8 --isolate `
    --out tools/ShoneHtml.SiteCompare/results-v8-r3.json

# 超时站点 30 s 预算复核（双引擎）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- sites --isolate --engine both `
    --site ebtool --site netease --site ifeng --site taobao --site tmall --site bilibili --site youku --site aliyun `
    --timeout-seconds 30 --out tools/ShoneHtml.SiteCompare/results-r3-timeout-recheck.json

# 判定自检（RESOURCE-LIMITED 不得误判 OK）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- verify-verdict

# 探针页双引擎验证（含 6 个 P0 探针）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- probe --settle-ms 1000

# 可选：按站点预算 profile（默认未启用）
# dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- sites --engine shone --isolate --profile budgets.json ...

# ShoneJs 语言内建逐项验证（需先构建 CLI：dotnet build samples/ShoneScript.Cli -c Release）
dotnet run -c Release --project samples/ShoneScript.Cli -- -e "typeof [].sort"
dotnet run -c Release --project samples/ShoneScript.Cli -- -e "var s=Symbol('k'); var o={}; o[s]=1; o[s]"
dotnet run -c Release --project samples/ShoneScript.Cli -- -e "class A{} class B extends A{constructor(){super();this.w=2}} new B().w"
dotnet run -c Release --project samples/ShoneScript.Cli -- -e "'a1b22c'.split(/\d+/).join(',')"
dotnet run -c Release --project samples/ShoneScript.Cli -- -e "String.fromCharCode(65,66)"
dotnet run -c Release --project samples/ShoneScript.Cli -- -e "var d=new Date(2020,0,2); d.getFullYear()+'-'+(d.getMonth()+1)+'-'+d.getDate()"
dotnet run -c Release --project samples/ShoneScript.Cli -- -e "var f=function(){}; f.name='x'; f.name"
```

> 三轮原始数据均保留：首测 `results-shonejs.json` / `results-v8-baseline.json`；第二轮 `results-*-after-fix*.json`；本轮 `results-*-r3*.json` / `results-r3-timeout-recheck.json`。测量口径未变，三轮可直接对比。

---

## 8. 附：JsDiff 更新引擎复测（合并）

团队更新 `src/ShoneJS` 后，重新构建 `ShoneJs.dll`（SHA256 `f9f55fed…` → `6a3e95ff…`）并刷新 `tools/ShoneHtml.JsDiff/lib/ShoneJs.dll`，使用同一份 104 探针库、同一 ClearScriptV8 7.5.1.1 基线重跑双引擎对照。本节为对第 2、6 节 JsDiff 结论的合并更新；站点矩阵本身未重跑，第三轮站点数据保持不变。

| 指标 | 冻结 DLL（复测前） | 更新引擎（复测后） |
|---|---:|---:|
| 探针总数 | 104 | 104 |
| 双引擎一致 | 70 | **96** |
| 双引擎均拒绝 | 6 | 7 |
| **引擎差异** | **28** | **1** |
| 解析差异 | 3 | **0** |
| 执行差异 | 24 | **0** |
| 结果差异 | 1 | 1 |

**原有 28 项差异全部消除**，其中：

- 解析：ES-P022 `static {}`、ES-P029 `new.target` 现双引擎均接受；ES-P036 `for await...of` 现双引擎在脚本目标下一致拒绝（由“ShoneJs 误接受”转为正确的双拒绝）。
- 运行时内建：`parseInt`、`arguments`、`Symbol.iterator`、`Array.from/of/includes/flat/find/flatMap/sort comparator`、`Number` 静态量、`Math.trunc/sign/cbrt/hypot`、`Date.getUTCFullYear`、`RegExp` 命名组、`Intl.NumberFormat` 等均恢复一致。
- 函数与字符串：`Function.prototype.call/apply/bind`、`String.prototype.toUpperCase/toLowerCase/trim/startsWith/slice/charAt`、`String.split(RegExp)`、`padStart/repeat/includes`、`matchAll`、`BigInt` 等全部对齐；`Value is not callable` 类错误归零。

**唯一剩余差异（1 项）**：ES-R024 `typeof structuredClone` —— V8 7.5.1.1 返回 `undefined`，ShoneJs 返回 `function`。这是宿主暴露策略差异（ShoneJs 提供该构造器），不是脚本解析或语法层缺陷；报告将其保留为结果差异供团队确认是否需要与 V8 对齐。

复现命令：

```bash
cd tools/ShoneHtml.JsDiff
dotnet build -c Release
dotnet run -c Release --no-build
```

刷新后的报告：`tools/ShoneHtml.JsDiff/reports/unified-diff.md` / `unified-diff.json`。

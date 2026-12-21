# ShoneHtml Jaunt 引擎「修复后」复测 —— 遗留问题排查（R2，2026-12-21）

- **被测**：最新代码（HEAD `1ab150b Fix lazy, media, css, svg, host bugs` 及此前 6 个针对性提交）的 `ShoneHtml` + `Jaunt`
- **对照基准**：系统 WebView（Edge 159 / Chromium），复用同日 WebView 采集数据（外部站点，与 ShoneHtml 代码无关）
- **站点**：`SiteCatalog.AllSites` 全部 37 站
- **方法**：`sites --engine jaunt --isolate --retry-on-budget`，TIMEOUT 站 30 s 复核；与 R1（修复前）逐项对比
- **新指标**：团队本轮为 `SiteMetrics` 增加了 `ImgDeferred / SvgInlineVisible / SvgInlineAnimated / SvgUnresolvedUses / CssAnimations / WaapiAnimations / RafCallbacks / CanvasFramesChanged / PostersDecoded / PostersPainted`，使动画/媒体可量化

> 对比 R1 报告 `shonehtml-jaunt-vs-webview-site-report-2026-12-21.md`。本文只聚焦**修复后仍遗漏、需继续修复**的问题。

---

## 0. 结论摘要

本轮针对性修复**确有成效**，但**未完全闭环**。总体判定（30 s 复核后）：

| 判定 | R1（修复前） | R2（修复后） |
|---|---|---|
| OK | 18 | **20** |
| PARTIAL | 13 | 13 |
| RESOURCE-LIMITED | 3 | **0**（判定消失，资源层修复生效） |
| RESTRICTED | 1 | 3 |
| EMPTY | 1 | 0 |
| TIMEOUT | 1 | 1（爱奇艺，30 s 仍超时） |

**已修复/改善**：
- 资源预算误伤消除：`RESOURCE-LIMITED` 归零，Gitee/阿里云/优酷不再因预算误判；文本产出普遍上升（网易 7836→16627、京东 3224→4859、腾讯 5866→6039）。
- 懒加载机制已落地：大量站出现 `deferred` 计数（阿里云 227、Gitee 209、UiArc 15）。
- CSS 动画已能识别：淘宝/天猫各 120、UiArc 31、阿里云 12、Gitee 11。
- WAAPI 动画开始落地：UiArc 3、Gitee 1（R1 为 0）。

**仍遗漏、需修复（按优先级，详见 §3）**：
| 优先级 | 问题 | 状态 |
|---|---|---|
| **P1** | 懒加载过度延迟：视口内图片被 deferred 后不加载（UiArc 15/15→0/15，稳定复现） | **新引入回归** |
| **P1** | `postMessage` 仍未覆盖知乎调用对象，3× `object.postMessage is not a function` 与 R1 完全相同 | **未修复** |
| **P1** | CSR/反爬/验证站首屏仍空壳：携程、微博、小红书 RESTRICTED；知乎 16 字符；爱奇艺 TIMEOUT | 未闭环 |
| **P2** | 动画"识别到但未真正绘制"：SVG 动画=0、Canvas 帧变=0、Video 海报绘制=0 | 部分落地 |
| **P2** | `<video>` 元素在 Jaunt DOM 中缺失（UiArc 0 vs WebView 15、阿里 0 vs 9） | 未修复 |
| **P2** | 图片解码率仍低于 WebView（淘宝 0/159、天猫 2/165、京东 22/351、搜狐 0/87） | 部分改善 |

---

## 1. 逐站对照（R2 修复后）

### 1.1 文字布局排版

| 站点 | R2判定 | 绘制项 | R2文本 | R1文本 | WV文本 | 覆盖率 |
|---|---|---:|---:|---:|---:|---:|
| UiArc | OK | 698 | 4627 | 3521 | 2579 | 179% |
| 易白 | OK | 4131 | 15299 | 15299 | 14475 | 106% |
| html5test | PARTIAL | 2503 | 8975 | 8975 | 7953 | 113% |
| Fishbowl | OK | 438 | 1737 | 1736 | 1677 | 104% |
| 百度 | OK | 188 | 341 | 316 | 328 | 104% |
| 搜狗 | OK | 86 | 213 | 213 | 193 | 110% |
| 必应中国 | OK | 501 | 1014 | 1242 | 330 | 307%※ |
| 腾讯网 | OK | 2300 | 6039 | 5866 | 6688 | 90% |
| 新浪 | PARTIAL | 2383 | 8145 | 8288 | 9084 | 90% |
| 网易 | PARTIAL | 2399 | 16627 | 7836 | 7501 | 222% |
| 搜狐 | PARTIAL | 2155 | 6466 | 5674 | 5070 | 128% |
| 凤凰网 | OK | 2636 | 10056 | 10195 | 8669 | 116% |
| 中国政府网 | OK | 432 | 1200 | 1204 | 1209 | 99% |
| 淘宝 | PARTIAL | 1059 | 1051 | 1050 | 1831 | 57% |
| 京东 | PARTIAL | 3410 | 4859 | 3224 | 91 | 5340%※ |
| 天猫 | PARTIAL | 1228 | 1630 | 1634 | 1896 | 86% |
| 拼多多 | OK | 578 | 1984 | 2012 | 534 | 372%※ |
| 美团 | OK | 425 | 1220 | 1210 | 1171 | 104% |
| 大众点评 | OK | 19 | 96 | 299 | 309 | 31%（网络波动，复跑 295/24 图） |
| **携程** | **RESTRICTED** | 37 | 35 | 35 | 2817 | **1%** |
| 高德地图 | OK | 342 | 379 | 379 | 724 | 52% |
| 12306 | OK | 448 | 526 | 526 | 603 | 87% |
| **知乎** | PARTIAL | 16 | 16 | 16 | 446 | **4%** |
| **微博** | **RESTRICTED** | 2 | 0 | 0 | 1137 | **0%** |
| 豆瓣 | PARTIAL | 1608 | 3901 | 3633 | 3020 | 129% |
| **小红书** | **RESTRICTED** | 18 | 28 | 161 | 37 | 76% |
| B站 | PARTIAL | 927 | 780 | 722 | 537 | 145% |
| **爱奇艺** | **TIMEOUT** | 0 | 0 | 0 | 1585 | **0%** |
| 优酷 | PARTIAL | 1512 | 1612 | 1604 | 1721 | 94% |
| 快手 | OK | 164 | 398 | 398 | 63 | 632%※ |
| 今日头条 | OK | 527 | 1589 | 1915 | 1495 | 106% |
| CSDN | PARTIAL | 1757 | 6965 | 6935 | 6894 | 101% |
| **掘金** | OK | 198 | 200 | 200 | 2953 | **7%** |
| 博客园 | OK | 1022 | 5733 | 5789 | 5447 | 105% |
| Gitee | PARTIAL | 2055 | 3552 | 3009 | 2901 | 122% |
| 阿里云 | OK | 4155 | 12807 | 14920 | 8805 | 145% |
| AwAUI | OK | 471 | 1583 | 1581 | 1300 | 122% |

> ※ 覆盖率畸高为 WebView `innerText` 时序/CSR 未就绪导致（京东 WV=91、必应 330），非 Jaunt 缺陷。

### 1.2 JavaScript 错误签名（R2 全量 32 条 / 10 类）

| 次数 | 签名 | 站点 | 与 R1 对比 |
|---:|---|---|---|
| 8 | `TimeoutException: execution budget` | 新浪、网易、淘宝、天猫、B站、优酷、CSDN、Gitee | 11→8 改善 |
| 8 | `HttpRequestException: HTTP 403` | 新浪、京东、优酷 | 6→8 持平 |
| 4 | `media type not allowed` | 京东 | 3→4 |
| 3 | `Invalid script URL` | html5test、搜狐 | 3 持平 |
| **3** | **`TypeError: object.postMessage is not a function`** | **知乎** | **3→3 未修复** |
| 2 | `TypeError: undefined is not a function` | 微博 | 3→2 |
| 1 | `TypeError: nodeType of null` | 知乎 | 1 持平 |
| 1+1+1 | HTTP 404 / 418 / 发送失败 | 豆瓣、搜狐 | 持平 |

**无 Jaunt 语言层缺陷**（探针仍 85/86，仅 webgl 环境项）；错误仍全为预算/HTTP/宿主 API/站点脚本。

### 1.3 多媒体动画（R2 新指标）

| 站点 | img解码/总数 | deferred | SVG绘制/可见/动画/unresolved-use | CSS动画 | WAAPI | Raf回调 | Canvas帧变 | Video/海报 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| UiArc | **0/15** | **15** | 6/6/0/0 | 31 | 3 | 9 | 0 | **0/0**（WV 15 video） |
| 易白 | 2/2 | 0 | 0/0/0/0 | 0 | 0 | 0 | 0 | 0/0 |
| Fishbowl | 118/121 | 0 | 0/0/0/0 | 3 | 0 | 0 | 0 | 0/0 |
| 百度 | 18/18 | 0 | 4/4/0/0 | 0 | 0 | 1 | 0 | 1/0 |
| 必应 | 3/4 | 0 | 10/10/0/0 | 1 | 0 | 9 | 0 | 0/0 |
| 腾讯网 | 55/122 | 0 | 6/7/0/0 | 3 | 0 | 18 | 0 | 0/2（WV 2） |
| 网易 | 23/47 | 0 | 0/0/0/0 | 2 | 0 | 0 | 0 | 0/0 |
| **搜狐** | **0/87** | 1 | 0/0/0/0 | 0 | 0 | 10 | 0 | 0/0 |
| 淘宝 | 0/159 | 0 | 1/1/0/0 | 120 | 0 | 0 | 0 | 0/0 |
| 京东 | 22/351 | 0 | 0/0/0/0 | 2 | 0 | 1 | 0 | 0/0 |
| 天猫 | 2/165 | 0 | 3/3/0/0 | 120 | 0 | 0 | 0 | 0/0 |
| 美团 | 10/16 | 6 | 8/8/0/0 | 0 | 0 | 4 | 0 | 0/0 |
| 高德地图 | 94/94 | 0 | 3/5/0/0 | 1 | 0 | 98 | 0 | 0/0 |
| 今日头条 | 8/16 | 8 | 1/1/0/0 | 0 | 0 | 0 | 0 | 1/0 |
| 掘金 | 4/4 | 0 | 12/12/0/0 | 4 | 0 | 62 | 0 | 0/0 |
| Gitee | 229/545 | 209 | 3/3/0/0 | 11 | 1 | 1 | 0 | 0/0 |
| 阿里云 | 103/395 | 227 | 4/4/0/0 | 12 | 0 | 2 | 0 | 0/9（WV 9） |
| AwAUI | 3/4 | 1 | 17/17/0/0 | 6 | 0 | 2 | 0 | 0/0 |

**关键读数**：
- `SvgInlineAnimated` 全站为 0、`CanvasFramesChanged` 全站为 0、`PostersPainted` 全站为 0 —— 动画/视频修复尚未产生实际绘制。
- `RafCallbacks` 在多数站为 0 或极小（高德 98、掘金 62 例外），说明 rAF 驱动不稳定。
- `VideoCount`：Jaunt 侧几乎全 0，WebView 侧 UiArc 15 / 阿里 9 / 微博 3 / 腾讯 2 / 优酷 1 / 爱奇艺 1 —— **video 元素未被解析/生成**。

---

## 2. 修复项验收（本轮实测）

| 上轮问题 | 修复动作 | 本轮结论 |
|---|---|---|
| M-1 图片预算拦截 | 放宽资源预算 | ✅ `RESOURCE-LIMITED` 归零，文本产出上升 |
| M-1 懒加载 | `HtmlImage` 增加 `loading=lazy`/视口判断 | ⚠️ **机制落地但有回归**：UiArc 15 图全 deferred 不加载 |
| M-2 SVG `<use>` | Svg 绘制增强 | ✅ `SvgUnresolvedUses` 全站 0；SVG 绘制覆盖保持 |
| M-3 CSS/WAAPI 动画 | `HtmlAnimationTimeline` 等 | ⚠️ CSS 动画**识别**成功（淘宝/天猫 120），WAAPI 部分（UiArc 3/Gitee 1），但**未真正逐帧绘制** |
| M-4 Video/海报 | `HtmlMediaHost`/Video 覆盖层 | ❌ `VideoCount` 仍近 0，`PostersPainted` 全 0 |
| J-2 postMessage | `HtmlMessaging` 增加 global/port/frame 的 postMessage | ❌ 知乎 3× 仍报错，未覆盖调用对象 |
| J-1 执行预算 | 翻倍重试 | ✅ 部分改善（错误 38→32） |

---

## 3. 遗留问题清单（需继续修复）

### P1-1　懒加载过度延迟，视口内图片不加载【新引入回归】
- **证据**：UiArc 主矩阵 img `0/15`、`deferred=15`；单站 `once --settle-ms 3000` 复跑仍 `0/15`（稳定复现，非抖动）。R1 为 `15/15`。
- **对照**：WebView UiArc `9/15` 解码、DOM 结构与 Jaunt 相当（766 vs 764）。
- **推断**：`IsNearViewport()` 判断或 lazy 图片的 `UpdateImageSource` 触发条件不成立；图片被标记为 deferred 后，`QueueGeometryObservation` 未能推进其进入加载队列。搜狐 `0/87` 同类。
- **建议**：① lazy 图片若位于首屏可视区内应即时加载（`loading` 检查前先看几何位置）；② 稳定期每帧强制 flush 一次 near-viewport deferred 队列；③ 保留兜底：超时后无条件加载所有 deferred 图片。

### P1-2　`postMessage` 仍未覆盖知乎调用对象【未修复】
- **证据**：知乎 `setTimeout` 回调 3× `TypeError: object.postMessage is not a function`，与 R1 完全一致；WebView 知乎 0 pageerror。
- **源码**：`HtmlMessaging.cs` 已在 global、`MessagePort`、`BroadcastChannel`、`FrameWindowObject` 上注册 postMessage，但报错对象显然不属于这些类型（很可能是 `event.source`、`window.opener`、`parent` 等 WindowProxy，或跨域 frame 对象），其原型链上缺 `postMessage`。
- **建议**：定位知乎 `postMessage` 调用方（打印 `error.Source` 周边脚本/对象类型），为所有 WindowProxy 变体（parent/opener/top/frames[]/event.source）统一挂 postMessage；或用通用 `WindowProxy` JS 包装类兜底。

### P1-3　CSR / 反爬 / 验证站首屏仍空壳【未闭环】
- **证据**：携程 `RESTRICTED`（37 项、文本 35 vs WV 2817）；微博 `RESTRICTED`（2 项）；小红书 `RESTRICTED`（18 项）；知乎 16 字符/层高 1px；爱奇艺 30 s TIMEOUT。
- **对照**：WebView 上述站均正常（携程 2817 文本、微博 1137、小红书 37、爱奇艺 1585、知乎 446）。
- **建议**：① 验证页识别与绕过（携程/小红书跳 `verify.*`、`安全限制`）；② 反爬访客系统脚本执行（微博 `undefined is not a function`、知乎依赖 postMessage，见 P1-2）；③ 爱奇艺挂死定位（此前历史报告已指出纯 JS 长循环，建议打印当前脚本 URL 二分）。

### P2-1　动画"识别到但未真正绘制/播放"【部分落地】
- **证据**：`CssAnimations` 已非零（淘宝/天猫 120、UiArc 31），但 `CanvasFramesChanged=0`、`SvgInlineAnimated=0`、`PostersPainted=0`、`RafCallbacks` 多数为 0。
- **推断**：动画时间线已建立并能计数，但稳定期（约 3 s）内帧推进不足或未把动画结果合成到 `LayoutSurface`；rAF 队列未被持续 pump。
- **建议**：① 稳定期强制推进 N 帧并触发绘制（`UIRoot.RunFrame` 与 `page.PumpTasks` 联动）；② SVG SMIL/WAAPI 动画结果接入 `DisplayList` 重绘；③ 增加"动画帧变化"回归断言（团队已有 `HtmlAnimationSurfaceTests`，可扩展到站点级）。

### P2-2　`<video>` 元素缺失【未修复】
- **证据**：Jaunt 侧 UiArc `VideoCount=0`（WV 15）、阿里云 0（WV 9）、微博 0（WV 3）、腾讯 0（WV 2）、优酷/爱奇艺 0（WV 各 1）；仅百度/头条各 1。
- **推断**：这些 video 多由站点脚本动态插入，Jaunt 脚本未执行到该逻辑（与 P1-3 同源）；也可能是 `<video>` 元素解析未进入 DOM。
- **建议**：先确认是 DOM 解析缺失还是脚本未生成（对比 DOM 中 video 节点数与资源请求）；再决定补 DOM 解析或修脚本执行。

### P2-3　图片解码率仍低于 WebView【部分改善】
- **证据**（Jaunt vs WV 解码数）：淘宝 `0/159 vs 205`、天猫 `2/165 vs 209`、京东 `22/351 vs 59`、搜狐 `0/87 vs 63`、凤凰 `85/264 vs 94`。
- **说明**：电商商品图多为滚动懒加载，3.5 s 稳定期内未进入视口；部分是资源体量大。
- **建议**：与 P1-1 一并解决（视口预测 + 稳定期 flush + 兜底加载）；必要时按站点放宽预算 profile。

---

## 4. 总体判断

本轮修复**方向正确、部分生效**：资源预算、图片预算误判、SVG `<use>`、CSS 动画**识别**均已改善；但存在 **1 个新引入回归（懒加载饿死图片）** 和 **3 个未闭环 P1**（postMessage、CSR/反爬空壳、爱奇艺挂死），以及多媒体动画"能识别不能绘制"的系统性缺口。

**优先级建议**：先修 P1-1（回归，影响面广）→ P1-2（明确且可定位）→ P1-3（拆分逐个攻）→ P2-1/P2-2（动画与 video，需把帧推进真正接入绘制）→ P2-3（随 P1-1 一起缓解）。

**正面结论**：Jaunt 引擎语言层依旧 0 缺陷；常规静态/门户/政务/博客站（20 站 OK）的文字与布局已达到 WebView 同等水平。

---

## 5. 复现命令

```powershell
# 全站（最新代码）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-r2-2026-12-21.json
# TIMEOUT 复核
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget --timeout-seconds 30 `
  --site netease --site tmall --site bilibili --site iqiyi `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-r2-recheck.json
# 单站核验（UiArc 懒加载回归）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  once --site arc --engine jaunt --settle-ms 3000
# 分析
cd tools/ShoneHtml.SiteCompare
node analyze-r2.mjs
```

**产物**：`results-jaunt-r2-2026-12-21.json`、`results-jaunt-r2-recheck.json`、`analysis-r2.json`、`analysis-r2-output.txt`、`analyze-r2.mjs`（均在 `tools/ShoneHtml.SiteCompare/`）。WebView 基准沿用 `results-webview-2026-12-21.json`。

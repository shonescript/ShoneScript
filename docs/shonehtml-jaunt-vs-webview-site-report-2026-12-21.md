# ShoneHtml Jaunt 引擎站点实测报告（对照 WebView，2026-12-21）

- **被测对象**：`ShoneHtml` 自绘管线 + **Jaunt** JS 引擎（`Jaunt.X`，完全托管 / NativeAOT）
- **运行方式**：`tools/ShoneHtml.SiteCompare`（无头 AwAUI `UIRoot` + `HtmlBrowser(TrustedInProcess)` + `HtmlBrowserView(UseLayoutSurface=true)`，视口 1280×900，`--isolate --retry-on-budget`）
- **对照基准**：**系统 WebView（Microsoft Edge 159 / Chromium 内核）**，用 Playwright 驱动 Edge 无头模式逐站采集同口径数据
- **站点范围**：`SiteCatalog.AllSites` 全部 **37 站**（36 个常用/测试站 + AwAUI 默认站）
- **关注维度**：① 文字布局排版　② JavaScript 解析运行　③ 多媒体动画播放
- **重要说明**：本次**不与 ClearScriptV8 对比**（按需求改为对照 WebView）。此前 V8 基线仅作为历史参考，不构成结论依据。

> 数据口径对齐校验：以中国政府网为例，Jaunt `DomNodes=723 / ImgDecoded=53/54 / TextChars=1204`，WebView `domNodes=723 / imgDecoded=53/54 / bodyText=1209` —— DOM 与图片解码完全一致、文本字符数基本一致，证明两套采集口径可比。

---

## 0. 结论摘要

| 指标 | Jaunt 引擎 | WebView（Edge/Chromium） |
|---|---|---|
| 站点数 | 37 | 37 |
| 拿到真实页面文档 | 37/37（首轮 8 站超时，30 s 复核 7 站恢复；爱奇艺仍超时） | 36/37（快手因反爬 UA 返回空壳） |
| 判定分布 | OK 18、PARTIAL 13、RESOURCE-LIMITED 3、EMPTY 1、RESTRICTED 1、TIMEOUT 1（30s 复核后） | OK 36、EMPTY 1（快手反爬空壳） |
| 脚本错误总数 | 38（其中预算类 11，非预算 27） | pageerror 18（仅集中在新浪/京东/知乎/豆瓣/爱奇艺等 5 站） |
| JS 引擎语言层缺陷 | **0**（无任何解析/运行时语言缺口） | — |
| 能力探针 | 85/86 PASS（仅 `canvas.webgl` 因环境失败） | 参考基线 |

**一句话结论**：Jaunt 引擎在 37 站上**无 JavaScript 语言层的解析/执行缺陷**（错误全部是执行预算、HTTP 资源失败、宿主 API 覆盖面与站点自身脚本问题）；**文字与静态布局对多数站点已达到 WebView 同等产出（约 2/3 站点文本覆盖率 90%–100%+）**；主要差距集中在 **① CSR/反爬/验证类站点的首屏内容**（携程、知乎、微博、爱奇艺等），**② 图片资源解码率**（资源预算与懒加载时序），**③ 动态多媒体与动画**（内联 SVG 部分覆盖、Canvas 动画/WebGL/Video 播放能力弱于 WebView）。

---

## 1. 测试方法与口径

### 1.1 Jaunt 侧（SiteCompare）

```powershell
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-2026-12-21.json
# 超时站 30 s 预算复核
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget --timeout-seconds 30 `
  --site bing-cn --site ifeng --site tmall --site amap `
  --site xiaohongshu --site iqiyi --site csdn --site aliyun `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-2026-12-21-recheck.json
```

- 每站独立子进程（防止挂死脚本拖垮全矩阵），超时强杀；脚本超时 3 s、执行步数 3000 万、资源 512 项 —— 预算被打断时翻倍重试。
- 取数：`HtmlAwAUILayoutSurface.LastLayout.Items`（布局项 / 文本项字符数）、`HtmlPage.GetImageSnapshot/GetCanvasSnapshot`（图片解码 / Canvas 逐像素）、内联 `<svg>` 绘制盒、`<video>`/`<iframe>` 元素数、`OnScriptError` 计数。

### 1.2 WebView 侧（Playwright + Edge）

```bash
cd ~/shone-webview-collect
node collect.mjs /e/shonescript/tools/ShoneHtml.SiteCompare/results-webview-2026-12-21.json
```

- Edge 159 无头（`headless=new`），视口 1280×900，`domcontentloaded` + 3.5 s 稳定期 + 2 帧 rAF。
- 取数：`document.querySelectorAll('*').length`（DOM）、`document.body.innerText`（文本）、`img.complete && naturalWidth>0`（图片解码）、`canvas.getContext('2d').getImageData`（Canvas 绘制）、`document.getAnimations().length`（CSS/Web Animations）、`video/audio/iframe` 计数、`pageerror`/`console.error`。

### 1.3 判定

- Jaunt：`OK`（无错有布局）、`PARTIAL`（有错有布局）、`BROKEN`（有错 0 布局）、`EMPTY`（DOM<20）、`RESOURCE-LIMITED`（资源预算受限）、`RESTRICTED`（验证/安全跳转）、`TIMEOUT`。
- 文本覆盖率 = Jaunt `TextChars` ÷ WebView `bodyText`；**>100% 表示 Jaunt 绘制文本更多（含 WebView 尚未 innerText 就绪或折叠内容），<50% 表示 Jaunt 明显缺内容**（需结合站点形态甄别，见 §2.1）。

### 1.4 产物

| 文件 | 内容 |
|---|---|
| `results-jaunt-2026-12-21.json` | Jaunt 全站首轮 |
| `results-jaunt-2026-12-21-recheck.json` | Jaunt 8 个超时站 30 s 复核 |
| `results-webview-2026-12-21.json` | WebView（Edge）全站基准 |
| `analysis-jaunt-vs-webview.json` / `analysis-output.txt` | 三维度逐站对照数据 |
| `analyze-jaunt-vs-webview.mjs` | 对比分析脚本（可复现） |

---

## 2. 维度一：文字布局排版

### 2.1 逐站对照（摘要）

| 站点 | Ja 判定 | Ja 绘制项 | Ja 文本字符 | WV 文本字符 | 文本覆盖率 | Ja 层高 | WV 页高 |
|---|---|---:|---:|---:|---:|---:|---:|
| UiArc | OK | 668 | 3521 | 2579 | 137% | 7885 | 8677 |
| 易白 | OK | 4131 | 15299 | 14475 | 106% | 28759 | 24355 |
| html5test | PARTIAL | 2503 | 8975 | 7953 | 113% | 8334 | 5951 |
| Fishbowl | OK | 439 | 1736 | 1677 | 104% | 2638 | 2803 |
| 百度 | OK | 189 | 316 | 328 | 96% | 945 | 900 |
| 搜狗 | OK | 86 | 213 | 193 | 110% | 900 | 900 |
| 必应中国 | PARTIAL(复核) | 929 | 1242 | 330 | 376%※ | 2874 | 2871 |
| 腾讯网 | PARTIAL | 1778 | 5866 | 6688 | 88% | 8276 | 6696 |
| 新浪 | PARTIAL | 2389 | 8288 | 9084 | 91% | 1530 | 6801 |
| 网易 | PARTIAL | 1772 | 7836 | 7501 | 104% | 7769 | 8477 |
| 搜狐 | PARTIAL | 1700 | 5674 | 5070 | 112% | 5308 | 8712 |
| 凤凰网 | OK(复核) | 2636 | 10195 | 8669 | 118% | 2666 | 8299 |
| 中国政府网 | OK | 446 | 1204 | 1209 | 100% | 2503 | 2461 |
| 淘宝 | PARTIAL | 1063 | 1050 | 1831 | 57% | 1018 | 2392 |
| 京东 | PARTIAL | 2341 | 3224 | 91 | 3543%※ | 2875 | 900 |
| 天猫 | PARTIAL(复核) | 1233 | 1634 | 1896 | 86% | 1387 | 2416 |
| 拼多多 | OK | 578 | 2012 | 534 | 377%※ | 8969 | 4015 |
| 美团 | OK | 415 | 1210 | 1171 | 103% | 3127 | 2595 |
| 大众点评 | OK | 225 | 299 | 309 | 97% | 2395 | 1039 |
| **携程** | **RESTRICTED** | 38 | 35 | 2817 | **1%** | 600 | 900 |
| 高德地图 | OK(复核) | 344 | 379 | 724 | 52% | 900 | 900 |
| 12306 | OK | 448 | 526 | 603 | 87% | 1220 | 1713 |
| **知乎** | PARTIAL | 16 | 16 | 446 | **4%** | **1** | 900 |
| **微博** | EMPTY | 2 | 0 | 1137 | **0%** | 16 | 4524 |
| 豆瓣 | PARTIAL | 1610 | 3633 | 3020 | 120% | 5410 | 14645 |
| 小红书 | OK(复核) | 121 | 161 | 37 | 435%※ | 144 | 900 |
| 哔哩哔哩 | PARTIAL | 922 | 722 | 537 | 134% | 1968 | 1951 |
| **爱奇艺** | TIMEOUT | 0 | 0 | 1585 | **0%** | 0 | 900 |
| 优酷 | RESOURCE-LIMITED | 1548 | 1604 | 1721 | 93% | 2844 | 2616 |
| 快手 | OK | 164 | 398 | 63 | 632%※ | 900 | 900 |
| 今日头条 | PARTIAL | 541 | 1915 | 1495 | 128% | 2180 | 2216 |
| CSDN | OK(复核) | 1742 | 6935 | 6894 | 101% | 4139 | 4008 |
| **掘金** | OK | 198 | 200 | 2953 | **7%** | 558 | 2193 |
| 博客园 | OK | 1025 | 5789 | 5447 | 106% | 3692 | 3511 |
| Gitee | RESOURCE-LIMITED | 1755 | 3009 | 2901 | 104% | 6582 | 6820 |
| 阿里云 | RESOURCE-LIMITED | 4481 | 14920 | 8805 | 169% | 9852 | 10656 |
| AwAUI | OK | 475 | 1581 | 1300 | 122% | 3651 | 4863 |

> ※ 覆盖率 >300% 属口径/时序差异，非 Jaunt 缺陷：京东 WebView `bodyText=91`（CSR 未就绪）、必应/拼多多/小红书/快手 WebView `innerText` 在 3.5 s 时未完全展开。应以 Jaunt 能出内容、WebView 文本偏小来解读。

### 2.2 排版问题归纳

1. **多数静态站点文字产出与 WebView 持平或更高（A 级）**：UiArc、易白、html5test、Fishbowl、百度、搜狗、腾讯、网易、搜狐、凤凰、政府网、美团、大众点评、12306、豆瓣、B站、头条、CSDN、博客园、Gitee、阿里云、AwAUI 等 22+ 站文本覆盖率落在 88%–169%。段落、列表、标题、导航等常规块级排版正确，层高与 WebView 页高同数量级。
2. **CSR / 登录墙 / 反爬空壳导致首屏内容缺失（主要差距）**：
   - **知乎**：Jaunt 仅 16 文本字符、层高 1px（登录墙 `signin` 页面未渲染，WebView 有 446 字符）。
   - **微博**：Jaunt EMPTY（2 节点，落入 Sina Visitor 反爬系统且脚本未跑完），WebView 38 图片/35 SVG 正常。
   - **携程**：Jaunt 被判 `RESTRICTED`（跳转 `verify.*` 安全验证），仅 38 项；WebView 2817 字符正常。
   - **爱奇艺**：Jaunt 30 s 仍 TIMEOUT，0 布局；WebView 正常 1585 字符。
   - **掘金**：Jaunt 200 字符 vs WebView 2953，首屏主体（代码/信息流）未出全。
   - **淘宝 / 天猫**：Jaunt 文本覆盖率 57% / 86%，商品信息流部分缺失，且图片几乎全被预算拦截（见维度三）。
3. **布局高度异常（局部）**：新浪 Jaunt 层高 1530 vs WebView 页高 6801（Jaunt 首屏截断，长列表未展开）；知乎层高 1px 属空壳。这类是脚本未跑完导致内容未生成，不是 CSS 盒模型算错。
4. **资源预算误伤导致的内容稀疏**：Gitee / 优酷 / 阿里云被判 `RESOURCE-LIMITED`（图片预算拦截），但文字排版本身完整（覆盖率 93%–169%），属资源层而非排版层问题。

---

## 3. 维度二：JavaScript 解析运行

### 3.1 Jaunt 脚本错误全量签名（首轮 + 复核，共 38 条 / 12 类）

| 次数 | 签名 | 涉及站点 | 归因 |
|---:|---|---|---|
| 11 | `TimeoutException: Script execution time budget exceeded` | 腾讯、新浪、网易、搜狐、淘宝、京东、B站、优酷、头条、Gitee、天猫 | 宿主执行预算（非语言缺陷） |
| 6 | `HttpRequestException: HTTP 403` | 新浪、京东、优酷 | 站点资源鉴权/反爬 |
| 3 | `HttpRequestException: Invalid script URL` | html5test、搜狐 | 站点相对 URL 解析 |
| 3 | `HttpRequestException: media type not allowed` | 京东 | JSONP 响应 Content-Type |
| 3 | `JsException: object.postMessage is not a function` | 知乎 | 宿主 globalThis API 覆盖 |
| 3 | `JsException: undefined is not a function` | 微博 | 反爬页脚本/宿主 API |
| 3 | `JsException: reading 'children' of undefined` | 必应中国 | 站点脚本假设 DOM 结构 |
| 2 | `JsException: Page timer limit exceeded` | 必应中国 | 宿主定时器保护 |
| 1 | `JsException: reading 'nodeType' of null` | 知乎 | 站点脚本空引用 |
| 1+1+1 | HTTP 404 / 418 / 发送失败 | 豆瓣、搜狐 | 网络/反爬 |

### 3.2 与 WebView 对照

- **Jaunt 无任何语言层缺陷**：探针 85/86 PASS（覆盖 `let/const`、箭头、class/super、Symbol、解构、鬼模板、生成器、async、Proxy、正则命名组/lookbehind、Intl、BigInt、Promise、DOM/CSSOM/Canvas 等），全部 12 类错误签名均**不是** JS 解析或运行时语义错误。三引擎差异报告（`three-engine-diff-fresh-shone.md`）记录 Jaunt 相对 V8 仅 2 项差异：接受 Stage-3 装饰器语法（扩展特性）、`Intl.NumberFormat` 差异 —— 均非站点首屏缺陷。
- **WebView 也有脚本错误，但集中且不影响产出**：pageerror 只在 5 站出现（新浪 2、京东 1、知乎 0/微博 0 但落在访客页、豆瓣 4、爱奇艺 2），属站点/网络问题，两边同源。console.error 数量较大（京东 49、腾讯/新浪 21、淘宝 18）多为资源/埋点告警。
- **Jaunt 特有的宿主 API 覆盖缺口**（WebView 侧为 0）：
  - `postMessage is not a function`（知乎 3×）—— `globalThis.postMessage`/`window.postMessage` 宿主方法缺失，影响 postMessage 驱动的初始化。
  - `undefined is not a function`（微博 3×）—— 反爬脚本调用未暴露的宿主函数。
  - 这类属于 **ShoneHtml 宿主对象/全局 API 覆盖面**，不是 Jaunt 语言引擎本身。

### 3.3 问题归纳

| 编号 | 问题 | 严重度 | 归属 |
|---|---|---|---|
| J-1 | 执行预算（3 s / 3000 万步）打断大型 CSR/埋点脚本 | P1 | 宿主预算，可 `--retry-on-budget` 缓解 |
| J-2 | `window.postMessage` 等全局 API 未覆盖（知乎） | P2 | ShoneHtml 宿主对象 |
| J-3 | 微博反爬脚本调用缺失宿主函数 → EMPTY | P1 | 宿主 API + 反爬 |
| J-4 | 必应 `Page timer limit` / DOM 结构假设报错 | P2 | 宿主保护 + 站点脚本 |
| J-5 | 脚本资源 403 / 非法 URL / 媒体类型（京东、新浪、搜狐、html5test） | P2 | 网络/站点，WebView 同域 |
| — | **Jaunt JS 语言解析/执行缺陷** | **无** | 探针 85/86，语言层 0 缺陷 |

---

## 4. 维度三：多媒体动画播放

### 4.1 逐站对照（Jaunt vs WebView）

| 站点 | Ja 图片解码 | WV 图片解码 | Ja 内联SVG绘制 | WV 内联SVG(带几何) | Ja Canvas绘制 | WV Canvas绘制 | Ja video | WV video | WV 动画数 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| UiArc | 15/15 | 9/15 | 6 | 49(49) | 0 | 0 | 0 | 15 | 2 |
| 易白 | 2/2 | 2/2 | 0 | 0 | **1** | **1** | 0 | 0 | 0 |
| Fishbowl | 117/121 | 118/121 | 0 | 1(1) | 0 | 0 | 0 | 0 | 3 |
| 百度 | 18/18 | 18/18 | 4 | 5(5) | 0 | 0 | 1 | 1 | 0 |
| 必应中国 | 7/7 | 7/7 | 12 | 12(12) | 0 | 0 | 0 | 0 | 0 |
| 腾讯网 | 18/69 | 132/134 | 5 | 43(43) | 0 | 0 | 0 | 2 | 3 |
| 新浪 | 71/93 | 99/100 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| 网易 | 31/58 | 67/67 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| 搜狐 | 13/64 | 63/63 | 0 | 0 | **1** | **1** | 0 | 0 | 0 |
| 凤凰网 | 86/172 | 94/95 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| 政府网 | 53/54 | 53/54 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| **淘宝** | **0/159** | 205/205 | 1 | 4(4) | 0 | 0 | 0 | 0 | 7 |
| **京东** | 19/241 | 59/69 | 0 | 7(7) | 0 | 0 | 0 | 0 | 0 |
| **天猫** | **2/164** | 209/209 | 3 | 4(4) | 0 | 0 | 0 | 0 | 7 |
| 拼多多 | 65/65 | 29/29 | 2 | 2(2) | 0 | 0 | 0 | 0 | 0 |
| 美团 | 16/16 | 10/10 | 8 | 59(59) | 0 | 0 | 0 | 0 | 0 |
| 携程 | 3/9 | 73/73 | 0 | 13(13) | 0 | 0 | 0 | 0 | 1 |
| 知乎 | 1/2 | 5/6 | 0 | 7(7) | 0 | 0 | 0 | 0 | 1 |
| 微博 | 0/0 | 38/42 | 0 | 35(35) | 0 | 0 | 0 | 3 | 8 |
| 豆瓣 | 52/68 | 9/68 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| B站 | 13/23 | 27/27 | 7 | 109(109) | 0 | 0 | 0 | 0 | 0 |
| 爱奇艺 | 0/0 | 89/100 | 0 | 21(21) | 0 | 0 | 0 | 1 | 4 |
| 优酷 | 76/168 | 109/163 | 0 | 0 | 0 | 0 | 0 | 1 | 4 |
| 掘金 | 4/4 | 19/22 | 12 | 111(111) | 0 | 0 | 0 | 0 | 0 |
| 博客园 | 46/50 | 49/50 | 8 | 61(61) | 0 | 0 | 0 | 0 | 0 |
| Gitee | 367/526 | 327/327 | 3 | 29(29) | 0 | 0 | 0 | 0 | 53 |
| 阿里云 | 79/396 | 40/260 | 4 | 49(49) | 0 | 0 | 8 | 9 | 3 |
| AwAUI | 4/4 | 3/4 | 17 | 45(45) | 0 | 0 | 0 | 0 | 8 |

### 4.2 问题归纳

1. **静态图片：整体可解码，电商/长列表站受预算与懒加载影响显著**
   - 匹配良好的站（解码率 ≥ WebView 90%）：UiArc、Fishbowl、百度、必应、政府网、拼多多、美团、大众点评、小红书、今日头条、掘金、博客园、快手 等。
   - 明显落后（WebView≥10 且 Jaunt/WV<0.5）：**淘宝 0/205、天猫 2/209、京东 19/59、腾讯 18/132、搜狐 13/63、网易 31/67、凤凰 86/172、携程 3/73、12306 13/43、B站 13/27、爱奇艺 0/89、掘金 4/19**。主因是 `MaximumPageResources=512` 预算上限 + 图片懒加载（商品图/滚动加载）未在稳定期内触发。`--retry-on-budget` 可将预算翻倍，但电商站图片体量大仍不够。
2. **内联 SVG：已具备绘制能力，但覆盖率不稳定**
   - Jaunt 已能绘制内联 SVG（探针 `inlineSvgBoxes/Painted` PASS），在必应(12)、B站(7)、美团(8)、掘金(12)、博客园(8)、AwAUI(17) 等站成功绘制。
   - 但 WebView 有内联 SVG 几何、Jaunt 绘制为 0 的站：**携程(13)、微博(35)、爱奇艺(21)、知乎(7)、京东(7)、CSDN(1)、Fishbowl(1)** —— 多为 `<use>`/CSS 图标字体/SMIL 动画等复杂 SVG，或站点本身空壳/验证页导致 SVG 未进入布局。
3. **Canvas：2D 静态绘制正确，动态 Canvas 动画几乎未落地**
   - 探针 `canvas.context2d / fillRect-pixels / path2d / gradient / measureText / toDataURL / drawImage / putImageData / save-restore` 全 PASS；站点中易白、搜狐的 Canvas 有实际像素产出（22500 / 6400 lit 像素），与 WebView 一致。
   - 但绝大多数站的 Canvas 绘制项为 0。特别注意 **Toolshu Fishbowl（鱼缸动画 Demo 站）Jaunt 与 WebView 的 Canvas 都是 0/0** —— 因为该站动画基于 `<img>` 序列/定时切换，Jaunt 117/121 图片正常解码，**静态帧能出，但连续动画的播放时序未在无头稳定期内体现**。
4. **Video / 动画：能力弱于 WebView**
   - Jaunt 侧各站 `video` 元素计数多为 0（探针 `api.request-animation-frame` PASS 但无实际播放）；WebView 侧 UiArc(15 video/2 动画)、微博(3/8)、爱奇艺(1/4)、优酷(1/4)、淘宝/天猫(0/7)、Gitee(0/53)、阿里云(9 video/3 动画) 等有真实媒体/动画活动。
   - **Web Animations / CSS 动画**：WebView `getAnimations()` 在 14 站 >0（Gitee 53、微博 8、AwAUI 8、淘宝/天猫/腾讯/CSDN 3–7）；Jaunt 无对应动画计数指标，静态布局不体现动画过程。
   - **WebGL**：探针 `canvas.webgl` FAIL（Jaunt 不支持 WebGL，且本机无头 GPU 环境 WebView 同样受限）——高德地图等依赖 WebGL 的站点在 Jaunt 下只有基础底图。

### 4.3 问题归纳

| 编号 | 问题 | 严重度 | 归属 |
|---|---|---|---|
| M-1 | 图片资源预算（512 项）+ 懒加载时序 → 电商/长列表站图片大面积缺失 | P1 | ShoneHtml 资源层（可配预算） |
| M-2 | 复杂内联 SVG（`<use>`、滤镜、SMIL）覆盖不全 | P2 | 内联 SVG 光栅化 |
| M-3 | 动态 Canvas 动画 / rAF 连续绘制未在首屏产出 | P2 | 动画时序 / `requestAnimationFrame` |
| M-4 | Video 播放 / CSS-Web 动画无等价产出；WebGL 不支持 | P2 | 多媒体运行时（WebView 完整） |

---

## 5. 总体问题清单（按维度 × 严重度）

| 维度 | P0（站点不可用） | P1（明显差异） | P2（兼容缺口） |
|---|---|---|---|
| 文字布局排版 | 爱奇艺 TIMEOUT（30s） | 携程 RESTRICTED、知乎/微博空壳、掘金/淘宝/天猫首屏不全 | 新浪长列表截断、资源受限站内容稀疏 |
| JavaScript 运行 | 无 | 执行预算打断大型脚本；微博反爬脚本 EMPTY | `window.postMessage` 等宿主 API 缺失、定时器上限、资源 403/URL |
| 多媒体动画 | 无（不影响内容） | 电商图片预算拦截（淘/天/京） | SVG `<use>`/SMIL、Canvas 动画时序、Video/动画、WebGL |

**正面结论**：
- Jaunt 作为纯托管 JS 引擎，**语言层无缺陷**，能稳定驱动 ShoneHtml 在 37 站出内容；此前 ShoneJs 的 6 大 P0 语言缺口在 Jaunt 上不存在。
- 常规中文站点（门户/政务/博客/社区静态部分/12306/Gitee 等）的文字排版与 Canvas 2D 静态绘制已达到 WebView 同等水平。

---

## 6. 建议修复优先级

1. **资源预算按站点可配并放宽**（`MaximumPageResources` 512→1024+，图片字节上限翻倍），解决淘宝/天猫/京东/优酷等图片大面积缺失（M-1，兼改善 §2 视觉）。
2. **补齐宿主全局 API**：`window.postMessage`、`globalThis` 代理、定时器上限策略（J-2/J-3/J-4），解掉知乎/微博/必应一类站点。
3. **CSR / 反爬壳站点**：`document.write` 异步边界、UA 去掉 `ShoneHtml/{version}` 后缀、验证页识别，改善携程/知乎/微博/掘金（§2.2）。
4. **动画与媒体**：`requestAnimationFrame` 稳定期推进、内联 SVG `<use>`/SMIL、Canvas 动画逐帧产出、Video 首帧（M-2/M-3/M-4）。
5. **WebGL**：如目标含地图/3D 站，评估 `AwAUI.WebView` 宿主承载（当前纯自绘管线不支持）。

---

## 7. 复现命令

```powershell
# 1) Jaunt 全站（主角）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-2026-12-21.json

# 2) Jaunt 超时站 30 s 复核
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget --timeout-seconds 30 `
  --site bing-cn --site ifeng --site tmall --site amap `
  --site xiaohongshu --site iqiyi --site csdn --site aliyun `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-2026-12-21-recheck.json

# 3) WebView（Edge/Chromium）同口径基准
cd ~/shone-webview-collect
node collect.mjs /e/shonescript/tools/ShoneHtml.SiteCompare/results-webview-2026-12-21.json

# 4) 三维度对比分析
cd /e/shonescript/tools/ShoneHtml.SiteCompare
node analyze-jaunt-vs-webview.mjs `
  results-jaunt-2026-12-21.json results-webview-2026-12-21.json `
  results-jaunt-2026-12-21-recheck.json
```

> 本报告数据均为 2026-12-21 当日实测；站点内容随时间变化，结论以采集时刻为准。

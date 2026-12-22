# ShoneHtml Jaunt 全站回归测试报告（R3，2026-12-22）

- **被测代码**：`HEAD d864237 Enhance JauntScriptHost,Loading, Styles`（工作区无源码改动）
- **站点范围**：`SiteCatalog.AllSites` 全部 **38 站**（相比 R2 的 37 站，新增 `hainan-tax` 海南电子税务局）
- **运行方式**：`tools/ShoneHtml.SiteCompare`（无头 AwAUI `UIRoot` + `HtmlBrowser(TrustedInProcess)` + `HtmlBrowserView(UseLayoutSurface=true)`，视口 1280×900，Jaunt 引擎）
- **执行命令**：

```powershell
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-r3-2026-12-22.json

# TIMEOUT 站 30 s 复核
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget --timeout-seconds 30 `
  --site sina --out tools/ShoneHtml.SiteCompare/results-jaunt-r3-recheck.json
```

- **结果产物**：
  - `tools/ShoneHtml.SiteCompare/results-jaunt-r3-2026-12-22.json`
  - `tools/ShoneHtml.SiteCompare/results-jaunt-r3-recheck.json`
  - `tools/ShoneHtml.SiteCompare/run-jaunt-r3-2026-12-22.log`
  - `tools/ShoneHtml.SiteCompare/run-jaunt-r3-recheck.log`

---

## 0. 结论摘要

本轮对 `d864237` 的实测发现：**Jaunt 语言层仍无新缺陷，但出现了一类引擎无关的布局崩溃回归，直接导致 4 个原本可正常渲染的站点 FAIL**。

| 判定 | R2（2026-12-21，37 站） | R3（2026-12-22，38 站） | 说明 |
|---|---:|---:|---|
| OK | 20 | **22** | 淘宝、哔哩哔哩、CSDN、Gitee、新增海南税务局转为 OK；UiArc/易白等变化见下 |
| PARTIAL | 13 | **9** | 含 30 s 复核后新浪；易白由 OK 变为 PARTIAL |
| FAIL | 0 | **4** | **新增：百度、网易、搜狐、12306（均为布局层崩溃）** |
| RESTRICTED | 3 | **2** | 携程、微博（小红书已改善为 PARTIAL） |
| RESOURCE-LIMITED | 0 | **1** | 爱奇艺（原 TIMEOUT，仍未正常渲染） |
| TIMEOUT | 1 | **0** | 新浪 12 s 超时，30 s 复核可渲染 |

**本轮新引入的高优先级问题（需开发优先修复）：**

1. **P0 布局崩溃（回归）**：`HtmlLayoutResult` 构造函数 `scrollRegions.ToDictionary(...)` 在重复键或空键时抛异常，导致 **网易、搜狐、12306 稳定 FAIL，百度间歇 FAIL**；V8 引擎下 12306 同样复现，证明与 Jaunt 无关。
2. **P1 天猫 DOM 限额异常**：R2 可渲染 3983 DOM / 1630 字；R3 稳定在 374~520 DOM / 647~1142 字，并报 `TypeError: Page DOM size or depth limit exceeded`（2 次）。
3. **P1 新浪非 ASCII 请求头错误（新错误签名）**：出现 3 次 `HttpRequestException: Request headers must contain only ASCII characters.`（R2 无此错误）。
4. **P2 爱奇艺仍为空壳**：从 TIMEOUT 变为 RESOURCE-LIMITED，但最终只有 4 个绘制项 / 0 字。

**正面变化：**

- 淘宝由 PARTIAL→OK，图片解码 `0/159`→`166/212`；Gitee、CSDN 由 PARTIAL→OK；哔哩哔哩由 TIMEOUT→OK；小红书由 RESTRICTED→PARTIAL（弱内容 `28`→`858` 字）。
- 新增站点海南电子税务局 **OK**（4565 DOM / 166 绘制项 / 564 字 / 0 JS 错误）。
- 媒体/动画指标出现实际落地：今日头条 `video dom=1`（R2 全站几乎全 0）；腾讯网 `canvas(changedPixels=20181)`，不再是"识别到但未绘制"。
- UiArc 的视口内图片恢复加载：`deferred=15, decoded 0/15` → `deferred=0, decoded 3/3`。

**环境/非代码问题（已用 V8 对照确认）：**

- 易白（易白工具）由 OK→PARTIAL，5 个错误中 4 个是 `cdn.jsdelivr.net` 的 `SSL connection could not be established`（另有 1 个由 `qrcode.min.js` 加载失败引发的 `QRCode is not defined`）；同一机器上 **V8 引擎同样报 5 个错误**，属外部网络/TLS 环境问题，不是 Jaunt 回归。

---

## 1. 逐站结果（R3 vs R2）

> R2 列为 R2 全量 + 30 s 复核合并后的判定；R3 列为本轮全量 + 新浪 30 s 复核。`新增` 表示 R2 时目录中无该站。

| 站点 | R2 判定 | R3 判定 | 绘制项 | 文本字符 | JS 错误 | 资源失败 | 备注 |
|---|---|---|---:|---:|---:|---:|---|
| UiArc | OK | OK | 718 | 2871 | 0 | 0 | 文本 4627→2871（-38%），DOM 766→1573，仍高于 WebView 基线 2579；建议抽样确认 |
| 易白 | OK | PARTIAL | 4780 | 17527 | 5 | 5 | 4× jsdelivr SSL（V8 同样复现，外部网络）+ 1× QRCode 未定义；**非 Jaunt 缺陷** |
| html5test | PARTIAL | PARTIAL | 2496 | 8913 | 2 | 0 | 2× `Invalid script URL`，与 R2 相同（遗留） |
| Toolshu Fishbowl | OK | OK | 456 | 1735 | 0 | 0 | 稳定 |
| **百度** | OK | **FAIL** | 0 | 0 | 0 | 0 | **间歇回归**：`Value cannot be null. (Parameter 'key')`；5 次运行失败 2 次 |
| 搜狗 | OK | OK | 86 | 213 | 0 | 2 | 稳定 |
| 必应中国 | OK | OK | 309 | 334 | 0 | 2 | 文本 1014→334，接近 WebView 330，非回归 |
| 腾讯网 | OK | OK | 2252 | 5716 | 0 | 4 | 稳定；Canvas 动画已绘制 |
| 新浪 | PARTIAL | PARTIAL（30s 复核） | 2558 | 9001 | 9 | 16 | 12 s 超时；30 s 可渲染但新增 3× 非 ASCII 请求头错误 + 下游 ReferenceError |
| **网易** | PARTIAL | **FAIL** | 0 | 0 | 0 | 0 | **稳定回归**：`An item with the same key has already been added. Key: AngleSharp.Html.Dom.HtmlDivElement` |
| **搜狐** | PARTIAL | **FAIL** | 0 | 0 | 0 | 0 | **稳定回归**：`An item with the same key has already been added. Key: AngleSharp.Html.Dom.HtmlListItemElement` |
| 凤凰网 | OK | OK | 2588 | 10138 | 0 | 73 | 稳定 |
| 中国政府网 | OK | OK | 410 | 1076 | 0 | 1 | 稳定 |
| 海南电子税务局 | 新增 | OK | 166 | 564 | 0 | 0 | 新增目录站点，正常 |
| 淘宝 | PARTIAL | OK | 1426 | 2460 | 0 | 5 | 图片解码大幅恢复 `0/159`→`166/212` |
| 京东 | PARTIAL | PARTIAL | 2299 | 3143 | 7 | 4 | 文本 4859→3143（-35%），绘制项 3410→2299；403/媒体类型错误仍在，建议复跑确认是否时序波动 |
| **天猫** | PARTIAL | PARTIAL | 180 | 647 | 2 | 4 | **回归**：DOM 3983→374，文本 1630→647，报 `Page DOM size or depth limit exceeded`（单站复跑 520 DOM / 1142 字，错误仍在） |
| 拼多多 | OK | OK | 578 | 1977 | 0 | 0 | 稳定 |
| 美团 | OK | OK | 420 | 1210 | 0 | 0 | 稳定 |
| 大众点评 | OK | OK | 226 | 302 | 0 | 0 | 稳定 |
| 携程 | RESTRICTED | RESTRICTED | 37 | 35 | 0 | 1 | 遗留：跳转 `verify.ctrip.com` 验证页 |
| 高德地图 | OK | OK | 297 | 386 | 0 | 1 | 稳定 |
| **中国铁路12306** | OK | **FAIL** | 0 | 0 | 0 | 0 | **稳定回归**：同网易重复键异常；**V8 对照同样 FAIL**，确认引擎无关 |
| 知乎 | PARTIAL | PARTIAL | 16 | 16 | 1 | 1 | 遗留弱内容；错误由 R2 的 4 个降为 1 个 `nodeType of null` |
| 微博 | RESTRICTED | RESTRICTED | 2 | 0 | 2 | 0 | 遗留：Visitor System + 2× `undefined is not a function` |
| 豆瓣 | PARTIAL | PARTIAL | 1636 | 3790 | 2 | 16 | 遗留：404 / 418 |
| 小红书 | RESTRICTED | PARTIAL | 725 | 858 | 1 | 0 | 改善明显；新增 `TypeError: Expected a DOM node` |
| 哔哩哔哩 | PARTIAL | OK | 1009 | 777 | 0 | 0 | 原 TIMEOUT 站已恢复 |
| 爱奇艺 | TIMEOUT | RESOURCE-LIMITED | 4 | 0 | 5 | 50 | 5× `127.0.0.1:16422/16423` 连接被拒 + 50 图片 Decode；仍为空壳 |
| 优酷 | PARTIAL | PARTIAL | 1542 | 1649 | 2 | 1 | 遗留：403 + 1× 脚本执行预算；稳定 |
| 快手 | OK | OK | 164 | 398 | 0 | 0 | 稳定 |
| 今日头条 | OK | OK | 614 | 2596 | 0 | 0 | 稳定；首次出现 `video dom=1` |
| CSDN | PARTIAL | OK | 1853 | 6978 | 0 | 1 | 改善为 OK（经预算翻倍重试成功） |
| 掘金 | OK | OK | 218 | 200 | 0 | 2 | 稳定 |
| 博客园 | OK | OK | 1027 | 5805 | 0 | 1 | 稳定 |
| Gitee | PARTIAL | OK | 1743 | 3003 | 0 | 21 | 改善为 OK；20 图片 Decode + 1 背景图 Decode |
| 阿里云 | OK | OK | 4277 | 13926 | 0 | 0 | 稳定；图片解码 `103/395`→`56/395`（deferred 仍 227），留意 |
| AwAUI | OK | OK | 478 | 1583 | 0 | 0 | 稳定 |

---

## 2. 错误签名汇总（R3 合并 30 s 复核）

共 38 条脚本错误，其中预算类 1 条（优酷）。

| 次数 | 签名 | 站点 | 性质 |
|---:|---|---|---|
| 7 | `HttpRequestException: Script request returned HTTP 403.` | 新浪、京东、优酷 | 遗留/外部反爬 |
| 4 | `HttpRequestException: The SSL connection could not be established` | 易白 | **外部网络/TLS**（V8 对照复现） |
| **3** | **`HttpRequestException: Request headers must contain only ASCII characters.`** | **新浪** | **新增：疑似 Cookie 头含非 ASCII** |
| 3 | `HttpRequestException: Script response does not have an allowed media type.` | 京东 | 遗留 |
| 5 | `HttpRequestException: 127.0.0.1:16422/16423 目标计算机积极拒绝` | 爱奇艺 | 站点探测本地客户端，环境相关 |
| 2 | `HttpRequestException: Invalid script URL.` | html5test | 遗留 |
| **2** | **`JsException: TypeError: Page DOM size or depth limit exceeded`** | **天猫** | **回归** |
| 2 | `JsException: TypeError: undefined is not a function` | 微博 | 遗留 |
| 1 | `JsException: ReferenceError: QRCode is not defined` | 易白 | 由 jsdelivr 脚本加载失败连带 |
| 3 | `ReferenceError: collegelist / sinaSSOController / leadNewsData is not defined` | 新浪 | 由 3 个脚本 403/非 ASCII 头错误连带 |
| 1 | `HttpRequestException: 连接 ip.leju.com:443 超时` | 新浪 | 外部网络 |
| 1 | `JsException: TypeError: Cannot read properties of null (reading 'nodeType')` | 知乎 | 遗留 |
| 1 | `HttpRequestException: Script request returned HTTP 404/418` | 豆瓣 | 遗留/反爬 |
| **1** | **`JsException: TypeError: Expected a DOM node`** | **小红书** | 站点脚本（`signV2Init`，`eval:1` 栈） |
| 1 | `TimeoutException: Script execution time budget exceeded` | 优酷 | 遗留预算 |

**非脚本类 FAIL（4 站）**：

| 站点 | 异常消息 | 复现情况 |
|---|---|---|
| 网易 | `An item with the same key has already been added. Key: AngleSharp.Html.Dom.HtmlDivElement` | 全量 + 单站复跑均失败 |
| 搜狐 | `An item with the same key has already been added. Key: AngleSharp.Html.Dom.HtmlListItemElement` | 全量 + 单站复跑均失败 |
| 12306 | `An item with the same key has already been added. Key: AngleSharp.Html.Dom.HtmlDivElement` | 全量 + 单站复跑均失败；**V8 对照同样失败** |
| 百度 | `Value cannot be null. (Parameter 'key')` | 全量失败；单站 4 次复跑 1 次失败（合计 5 次 2 次失败，间歇） |

---

## 3. 重点问题分析（给开发团队）

### P0-1 布局层滚动区域字典崩溃（网易 / 搜狐 / 12306 稳定，百度间歇）

**调用栈（单站复现）：**

```
System.ArgumentException: An item with the same key has already been added. Key: AngleSharp.Html.Dom.HtmlDivElement
  at System.Collections.Generic.Dictionary`2.Add(...)
  at System.Linq.Enumerable.ToDictionary(...)
  at ShoneHtml.Layout.HtmlLayoutResult..ctor(...) in src/ShoneHtml.Layout/HtmlLayout.cs:line 242
  at ShoneHtml.Layout.HtmlLayout.Builder.Build(...) in src/ShoneHtml.Layout/HtmlLayout.cs:line 545
  at ShoneHtml.Layout.HtmlLayout.Get(...) in src/ShoneHtml.Layout/HtmlLayout.cs:line 422
  at ShoneHtml.AwAUI.HtmlAwAUILayoutSurface.EnsureLayout(...) ...
  at ShoneHtml.SiteCompare.MeasurementFrames.Render(...)
```

**直接位置**：`src/ShoneHtml.Layout/HtmlLayout.cs:242`

```csharp
RegionsByElement = scrollRegions.ToDictionary(region => region.Element, region => region, (IEqualityComparer<IElement>)ReferenceEqualityComparer.Instance);
```

**触发原因（临时加诊断实测，已还原源码）：**

1. **重复键（网易 / 搜狐 / 12306）**：同一次布局中同一个 `IElement` 生成了两个 `HtmlScrollRegion`。
   - 网易诊断输出：`div.channel_name.mt-10.clearfix`、`ul#js_original_news.mod_imgnews_wide.clearfix`、多个 `div.channel_name.mt-25.clearfix`、若干 `li`。
   - 12306 诊断输出：`div.code-tips`、`div.menu-bd.menu-code`（多次布局重复出现同样两组）。
   - 搜狐：`HtmlListItemElement`，与列表项/clearfix 结构一致。
   - 代码路径：`HtmlLayout.cs:585-601` 的 `AddGenerated` 对 `::before`/`::after` 调用 `Enter(frame.Element, ..., rootStyle: generated)`，复用 **owner element**；只要生成盒样式满足 `HasOverflowBox`（`HtmlLayout.cs:1025-1030`），就会为同一个 `frame.Element` 再建一个 `Plane.Scroll`，随后 `Flatten` 的 `Open()`（`HtmlLayout.cs:700-731`）读取 `nested.Items[0].Item.Element` 生成第二个同 element 的 `HtmlScrollRegion`。
   - 典型 `clearfix` 伪元素会命中该路径。

2. **空键（百度间歇）**：`HtmlLayout.cs:916-920` 隐藏替换元素分支把 `contentPlane.Items[item]` 的 `Item` 置为 `default`，该 `HtmlDrawItem.Element` 变为 `null`；若该元素同时满足 `HasOverflowBox`，`contentPlane.Scroll` 仍被设置（`HtmlLayout.cs:1025-1030`），`Open()` 取 `nested.Items[0].Item.Element` 得到 `null`，在 `ToDictionary` 处抛 `Value cannot be null. (Parameter 'key')`。百度页面存在动态隐藏图片（如 `visibility:hidden` / 隐藏替代内容）导致该路径间歇命中。

**影响面**：这是 `ShoneHtml.Layout` 的通用布局缺陷，**不限于 Jaunt**（12306 在 V8 下同样报重复键失败）。任何含 `clearfix` 伪元素（带 overflow 裁剪）或隐藏图片+overflow 的页面都可能整页白屏。

**修复建议：**

- 立即止血：`HtmlLayoutResult` 构造时不要直接 `ToDictionary`，改为循环并过滤 `region.Element is null`、用 `TryAdd` 去重（并补单元测试），避免整页异常。
- 根治重复区域：保证「一个 DOM 元素最多一个滚动区域」；伪元素生成盒不应以 owner element 新建独立滚动区域（或滚动区域需要独立的 `IElement`/盒标识）；确认伪元素 `overflow` 的继承/默认值计算是否符合 CSS 规范（`overflow` 不可继承）。
- 根治空键：`HtmlLayout.cs:919` 清空绘制项时保留 `Element` 标识（如 `Item = new HtmlDrawItem(default, element, ...)` 或给 `Plane`/`ScrollPlane` 单独保存 owner element），`Open()` 不要信任 `nested.Items[0]` 的默认值。
- 回归用例：`<div class="clearfix" style="overflow:hidden">` + `::after { content:""; display:block; overflow:hidden }`；`<img style="overflow:hidden;visibility:hidden">`（含动态切换）。

### P1-2 新浪：请求头非 ASCII 字符异常（新增）

- 30 s 复核结果：`PARTIAL`，3873 DOM / 2558 绘制项 / 9001 字，但 9 个 JS 错误、16 个图片 `HTTP 403`。
- 新签名：`HttpRequestException: Request headers must contain only ASCII characters.` × 3：
  - `https://www.sina.com.cn/api/headline.js`
  - `https://www.sina.com.cn/js/79/2013/0717/fix.js`
  - `https://www.sina.com.cn/edublk/college_json.js`
- 连带触发 `ReferenceError: collegelist / sinaSSOController / leadNewsData is not defined`。
- 相关源码：`src/ShoneHtml/HtmlResources.cs:91-92` 将 `CookieContainer.GetCookieHeader(address)` 直接 `request.Headers.Add("Cookie", cookies)`；`System.Net.Http` 在发送时校验头值必须是 ASCII，页面脚本写入非 ASCII `document.cookie`（或站点 Set-Cookie 含非 ASCII）时即抛此异常。
- 建议：发送前对 Cookie/自定义请求头值做 ASCII 校验与 RFC 兼容编码（或在 `TryAddWithoutValidation` 后避免被 HttpClient 拒绝）；至少不应让单个非 ASCII Cookie 导致同域后续脚本请求全部失败。补中文 Cookie 的回归测试。

### P1-3 天猫：DOM 深度/大小限额错误（回归）

- R2（30 s 复核）：3983 DOM / 1228 绘制项 / 1630 字 / 1 JS 错误。
- R3：全量 374 DOM / 180 项 / 647 字；单站复跑 520 DOM / 326 项 / 1142 字，两次均报：
  - `script[60] (.../barrier-free/0.0.14/_aria.js): TypeError: Page DOM size or depth limit exceeded` × 2
- 默认限制：`MaximumDocumentNodes = 20_000`、`MaximumDocumentDepth = 96`（`HtmlBrowser.cs:47-48`）；抛出点 `HtmlDomLimits.cs:64`（`BudgetError`）。
- 需排查：为何 `_aria.js` 在本轮会撞上 20k 节点 / 96 深度限制（页面最终 DOM 仅数百，说明脚本尝试插入的子树/循环远超限额）。结合本轮 `HtmlDomImplementation.cs` 对游离子树 `MarkDetachedStyleDirty`、以及 `HtmlDomProperties.cs` 的 `style` 变更逻辑，确认是否有 DOM API 行为变化导致脚本反复克隆/插入节点；同时核对 `BudgetError` 为何以 `JsException: TypeError` 暴露（`Renderer is null` 分支，`HtmlDomLimits.cs:45-49`）。
- 复现：`once --site tmall --engine jaunt --settle-ms 3000`。

### P2-4 爱奇艺：仍为空壳

- R2 TIMEOUT → R3 `RESOURCE-LIMITED`：58 DOM / 4 绘制项 / 0 字；5× `127.0.0.1:16422/16423` 连接被拒（站点本地客户端探测 JSONP，浏览器中也会失败）+ 50 个图片 Decode 失败。
- 结果说明页面在 50 个资源失败后没有继续完成 CSR 渲染，需确认是否 `MaximumPageResources`/图片解码失败导致脚本链中断，以及本地回环请求应直接快速失败还是像浏览器一样忽略并继续。

### P2-5 小红书：新错误

- 由 `RESTRICTED` 32 字改善为 `PARTIAL` 858 字 / 725 项 / 23/62 图片解码；但仍报：
  - `TypeError: Expected a DOM node`（`signV2Init` → `vendor-dynamic...js` / `index...js`，栈含 `eval:1`）
- 需检查该错误对应的 DOM 方法（可能传入 `null`/非节点参数，或 `appendChild`/`insertBefore` 类接口返回/参数校验差异），修复后可继续提升内容量。

### P2-6 指标变化观察（建议复跑确认，不一定是缺陷）

- **UiArc**：文本 4627→2871、DOM 766→1573、图片 `deferred 15→0 / decoded 0→3`；仍有 111% WebView 文本覆盖，但 DOM 翻倍、文本下降，建议抽查是否有重复/遗漏节点或站点 A/B。
- **京东**：文本 4859→3143、绘制项 3410→2299，仍是 PARTIAL（403/媒体类型），建议多跑 2 次排除服务端波动。
- **阿里云**：文本 12807→13926，但图片解码 103/395→56/395（`deferred=227` 不变），建议确认图片解码是否被新样式/懒加载策略回退。

### 遗留问题（R2 已知，本轮仍在）

- 携程 / 微博 `RESTRICTED`（验证/访客页），微博仍 2× `undefined is not a function`。
- 知乎仅 16 字、`nodeType of null` 1 次（较 R2 的 4 次错误有改善，但内容仍空壳）。
- html5test 2× `Invalid script URL`；京东 403/媒体类型；豆瓣 404/418；优酷 1× 预算超时；凤凰网 73 资源失败。

---

## 4. 给开发团队的修复顺序建议

1. **立即修复 P0 布局滚动区域字典崩溃**（`src/ShoneHtml.Layout/HtmlLayout.cs:242`），先止血再根治伪元素/隐藏替换元素产生重复/空 `HtmlScrollRegion` 的问题；补回归测试。修复后预计网易、搜狐、12306 恢复渲染，百度消除间歇白屏。
2. **修复 P1 新浪非 ASCII 请求头**（`src/ShoneHtml/HtmlResources.cs:91-92`），补中文 Cookie 用例。
3. **定位 P1 天猫 DOM 限额错误**（`_aria.js` + `HtmlDomLimits.cs:64`），确认是否本轮 DOM API/样式变更引起脚本循环插入。
4. **补齐爱奇艺/小红书/知乎/携程/微博首屏渲染**，以及遗留 403/预算/验证码问题。
5. **复跑 UiArc、京东、阿里云确认指标波动** 后再决定是否回退相关样式/懒加载改动。

---

## 5. 复现与验收命令

```powershell
# 全站一轮（Jaunt）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget `
  --out tools/ShoneHtml.SiteCompare/results-jaunt-r3-2026-12-22.json

# 单站崩溃复现（网易 / 搜狐 / 12306 稳定；百度多跑几次）
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  once --site 12306 --engine jaunt --settle-ms 3000
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  once --site netease --engine v8 --settle-ms 2000   # V8 对照同样重复键

# 天猫 / 新浪复核
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  once --site tmall --engine jaunt --settle-ms 3000
dotnet run -c Release --project tools/ShoneHtml.SiteCompare -- `
  sites --engine jaunt --isolate --retry-on-budget --timeout-seconds 30 `
  --site sina --out tools/ShoneHtml.SiteCompare/results-jaunt-r3-recheck.json
```

> 外部站点内容与网络状态随时间变化；以上 FAIL 中网易/搜狐/12306 已多次复现，百度为间歇复现；易白的 SSL 错误为当前环境外部网络/TLS 问题（V8 对照一致）。

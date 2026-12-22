# ShoneHtml Jaunt 聚焦问题深挖报告（2026-12-22）

- **被测代码**：`HEAD af99206 fix Element.scroll,Tl,By and layout`（诊断改动已全部还原，工作区无源码改动）
- **排查对象**：开发团队反馈仍需关注的 6 项：搜狐、易白、小红书、京东、阿里云、携程/微博
- **运行工具**：`tools/ShoneHtml.SiteCompare`（`once --site <key> --engine jaunt`，必要时 `--engine v8` / `--settle-ms 10000` 对照；视口 1280×900）
- **诊断方式**：在 `ScriptAddress`、`HtmlResources.LoadAsync`、`DecodeEmbeddedImage`、`removeChild`、`MeasurementFrames.SettleAsync`、`Program.Measure` 临时加入日志或扩展失败地址输出，跑完后 `git checkout` 全部还原
- **产物**：`tools/ShoneHtml.SiteCompare/results-focus-2026-12-22.json`（6 站聚焦基线）

---

## 0. 结论摘要

| 问题项 | 性质 | 根因一句话 | 建议优先级 |
|---|---|---|---|
| 搜狐无效脚本 URL | **引擎缺口** | 首页存在 `<script src="data:text/javascript;...">`，`ScriptAddress`/`ResolveAddress` 只接受 `http(s)`，`data:` 脚本被拒 | P1 |
| 搜狐网络请求失败 | **外部网络/站点** | `txt.go.sohu.com/ip/soip` 服务端触发 TLS renegotiation 后直接断连；独立 `curl` 同样空响应（exit 52） | 无需引擎改动 |
| 搜狐 14 个图片 Decode | **站点伪图片** | 全部是 `track.sohu.com/sa.gif` 统计像素，返回 `200 image/gif` 但 body 是 8 字节文本 `success\n` | 无需引擎改动 |
| 易白 jsDelivr SSL | **外部网络** | 本机到 `cdn.jsdelivr.net` 握手被 RST（`curl` exit 35），4 个脚本 + 3 个样式全断；`QRCode is not defined` 是连带 | 无需放宽 TLS |
| 易白 2 个图片 Decode | **引擎能力缺口** | 两张 `data:` 图分别是 `image/avif`、`image/jxl`，不在 `DecodeEmbeddedImage` 媒体白名单 | P2（AVIF） |
| 小红书 removeChild | **非引擎缺陷** | 站点脚本对 `<body>` 显式传入 `undefined`（`removeChild(undefined)`）；引擎与 V8 均在同一点抛错，Chrome 同样抛 TypeError | 不放松校验 |
| 京东 HTTP 403 / 媒体类型 | **引擎缺口（高价值）** | 引擎子资源请求**完全不发送 `Referer`**：`api.m.jd.com` 403 返回 `cross-origin request from '' is not allowed`；`passport.jd.com/loginservice.aspx` 302 回首页 HTML；临时补 `Referer` 后 7 个错误降为 1 个 | **P1（Recommended）** |
| 京东 4 个图片 Decode | **引擎缺口** | 2 个 `data:image/webp;base64,...` 缺 base64 填充（46 字符），严格解码失败；2 个 `data:image/avif` 格式不支持 | P2 |
| 阿里云图片解码 25~37 | **采样时序（SiteCompare 指标）** | `SettleAsync` 在 `settle+250ms` 强制退出时无视 `pending=True/quiet=0`，且 168 张非懒加载图在 4 并发下约需 10s；另 227 张 `loading=lazy` 属正常延迟加载 | P1（指标修正） |
| 携程 RESTRICTED | **站点反爬** | 直接 302 到 `verify.ctrip.com/static/ctripVerify.html`，0 JS 错误，页面 title「携程旅行验证」 | 无需引擎改动 |
| 微博 RESTRICTED | **站点反爬 + IndexedDB 桩** | 302 到 `passport.weibo.com/visitor/visitor`（Sina Visitor System）；2/5 个错误全部来自站点在 IndexedDB 失败回调中的自身 bug（`this.error.push`），由引擎“始终失败的 IDB 桩”触发 | P2（可做内存 IDB） |

---

## 1. 搜狐（sohu）

聚焦基线：`PARTIAL / dom=1429 / layout=1734 / text=5277 / img=3/62 / deferred=5 / jsErr=2 / resFail=14 (image/Decode)`。

### 1.1 `script[6]: Invalid script URL.` —— 引擎拒绝 `data:` 脚本

诊断日志抓到原始 `src`：

```
[script-address] index=6 external=True srcLen=125
src=data:text/javascript;charset=utf-8,window._module%3Dwindow.module%3Bwindow.module%3Dundefined%3Bwindow.exports%3Dundefined%3B
```

- 页面确实存在 `<script src="data:text/javascript;charset=utf-8,..." defer>`（一个 `module/exports` 兼容 shim）。
- `HtmlPage.ResolveAddress`（`src/ShoneHtml/HtmlPage.cs:202-203`）只接受 `HttpResources.IsHttpAddress` 的结果；
- `HtmlScriptHost.ScriptAddress`（`src/ShoneHtml/HtmlScriptLoading.cs:431-440`）仅对 `blob:` 在 `TrustedInProcess` 下放行，其余非空但解析失败的一律抛 `Invalid script URL.`。
- 浏览器允许 classic script 使用 `data:` URL（在文档 realm 中执行）。这不是“无效 URL”，而是引擎未实现 `data:` 脚本。
- **修复建议**：在 `ScriptAddress`/加载层支持 `data:` URL（RFC 2397，文本/百分比编码与 `;base64` 两种，限制总长度如 ≤ 2MB，按 classic script 执行；`integrity`/CORS 规则按普通内联脚本处理）。同类报错也见于 `html5test`（R3 遗留），建议一并复核是否同为 `data:` 脚本。

### 1.2 `script[7] (https://txt.go.sohu.com/ip/soip)` —— ResponseEnded

诊断日志：

```
[res] https://txt.go.sohu.com/ip/soip HttpRequestException: An error occurred while sending the request.
      | inner=HttpIOException: The response ended prematurely. (ResponseEnded)
```

独立客户端复现（非引擎证书校验问题）：

```
curl -sv https://txt.go.sohu.com/ip/soip ...
* schannel: remote party requests renegotiation
* schannel: renegotiating SSL/TLS connection
* schannel: SSL/TLS connection renegotiated
* schannel: server closed the connection
* Empty reply from server   (curl exit 52，连续 3/3 失败)
```

- 服务端在握手后要求 TLS 1.2 renegotiation，随后直接关闭连接，没有返回 HTTP 响应；`.NET SocketsHttpHandler` 将其包装为 `HttpIOException: ResponseEnded`。
- 之前在部分时段能拿到 ~700B 的 `application/x-javascript`，说明是服务端/链路侧行为波动；本机直连同样失败，无法通过放宽引擎 TLS 校验解决。
- **建议**：归类为外部网络波动；如实需要降低噪点，可对脚本网络失败做 1 次安全重试（不改变 TLS 校验），但没必要为此改 TLS 策略。

### 1.3 14 个 `image/Decode` —— 全是统计像素返回文本

`FailureSamples` 带地址后显示 14 条全部是：

```
https://track.sohu.com/sa.gif?page_refer_url=...&acode=...&cache=...
```

`curl` 该地址得到：

```
HTTP/1.1 200 OK
Content-Type: image/gif
...
success\n        (8 字节纯文本，非 GIF 数据)
```

- 服务端把文本 `success` 标成 `image/gif`，引擎解码失败属实，浏览器 `<img>` 也会触发 error（只是控制台不报错）。
- 另外诊断里出现的 20 条 `preload.png` `TaskCanceledException` 是图片 `src` 从占位图 `preload.png` 被脚本替换为真实 `data-src` 时的旧请求取消，不会进入 `ResourceFailures`，属正常行为。
- **建议**：无需修改解码；如希望减少统计噪声，可在资源失败中把“`image/*` 内容但非光栅签名/解码失败”归类为 `ContentType` 或静默处理，但当前 `Decode` 分类并无错误。

---

## 2. 易白（ebtool）

聚焦基线：`PARTIAL / dom=3522 / layout=4780 / text=17527 / jsErr=5 / resFail=5 (stylesheet/Network:3, image/Decode:2)`。

### 2.1 7 个 jsDelivr 资源 SSL 失败 —— 环境网络重置

临时日志显示 7 个资源全部来自 `cdn.jsdelivr.net`：

- 脚本 4 个：`prism.min.js`、`qrcode.min.js`、`jquery.min.js`、`bootstrap.bundle.min.js`
- 样式 3 个：`prism.min.css`、`bootstrap.min.css`、`bootstrap-icons.css`

底层异常是：

```
HttpRequestException: The SSL connection could not be established, see inner exception.
 inner: IOException: Unable to read data from the transport connection: 远程主机强迫关闭了一个现有的连接。
```

独立验证：

```
curl https://cdn.jsdelivr.net/npm/qrcodejs@1.0.0/qrcode.min.js
=> curl: (35) Recv failure: Connection was reset    (连续 2/2)
```

- DNS 能解析到 Fastly/Cloudflare 地址，但 TCP/TLS 握手被链路上重置；不是证书链或校验级别问题，**不应降低 TLS 校验标准**。
- `JsException: ReferenceError: QRCode is not defined`（`script[11]` 内联脚本）只是 `qrcode.min.js` 没加载到的下游连锁错误。
- **建议**：在可访问 jsDelivr 的网络环境/代理白名单下复测；或为回归测试站点提供本地资源镜像。本轮无需改 TLS。

### 2.2 2 个 `image/Decode` —— AVIF / JXL 内嵌图不在白名单

诊断日志：

```
[data-uri] media=image/avif len=431
[data-uri] media=image/jxl  len=70
```

- `DecodeEmbeddedImage`（`src/ShoneHtml/HtmlPage.cs:946-970`）只支持 `png/apng/jpeg/gif/bmp/webp/svg+xml`，`avif`、`jxl` 直接返回 null，`DescribeAssetLoadFailure` 记为 `Decode: Embedded image data could not be read.`。
- 与 jsDelivr SSL 无关联。
- **建议**：若解码库支持 AVIF，应加入白名单（现代 Chrome 支持 AVIF）；JXL 已被 Chrome 移除，可保持不支持，但可归为“不支持的格式”。

---

## 3. 小红书（xiaohongshu）

聚焦基线：`PARTIAL / dom=767 / layout=654 / text=807 / img=26/54 / deferred=28 / jsErr=1 (TypeError: Expected a DOM node)`。

诊断日志（调用点 `src/ShoneHtml/HtmlScriptHost.cs:408-414`）：

```
[removeChild] receiver=<body><div id="app"></div></body>
              argsLen=1 argType=Undefined argData=null child=null
（连续 2 次）
```

- 逐项确认：
  1. `receiver` 是合法 `NodeObject`（`<body>`）；
  2. 唯一参数是 JS `undefined`（`argType=Undefined`），不是 null、也不是跨 realm/投影包装对象；
  3. 不是 `NodeObject` 匹配问题，更不是 `Node()` 误判。
- 用 `--engine v8` 对照：同样在 `removeChild` 记录到 `receiver=<body> / arg=undefined`，并抛出 `Expected a DOM node`；说明不是 Jaunt 特有行为。
- 规范层面：`document.body.removeChild(undefined)` 在浏览器同样抛 `TypeError`（Chrome 为 `Failed to execute 'removeChild' on 'Node': parameter 1 is not of type 'Node'`）。因为该错误被上报为未捕获脚本错误，说明站点也没有 `try/catch`；真实浏览器控制台同样会有一条未捕获错误。
- 该错误来自 `vendor-dynamic.79b9451b.js` 的 `signV2Init` 生成代码（`eval:1:40507` 一带的混淆解释器）调用，属于站点自身传参问题；页面仍正常渲染出 767 DOM / 807 字。
- **建议**：**保持严格校验，不放宽 DOM 参数校验**；若想更贴近浏览器体验，可把错误文案改为 `parameter 1 is not of type 'Node'`（可选）。

---

## 4. 京东（jd）

聚焦基线：`PARTIAL / dom=2124 / layout=2318 / text=3214 / img=20/250 / jsErr=7 / resFail=4`。
本轮复测（诊断运行）：`TextChars=3162`、`DomNodes=2105`，稳定落在反馈的 3131~3204 区间。

### 4.1 HTTP 403 ×4 与媒体类型错误 ×3 —— 根因都是缺少 `Referer` 请求头

诊断抓到的响应：

1) `api.m.jd.com/api?h5st=...` 返回：

```
-> 403 ct=text/plain; charset=utf-8
body={"code":"1","echo":"cross-origin request from '' is not allowed"}
```

2) `passport.jd.com/loginservice.aspx?method=Login&callback=jsonpLogin` 实际发生重定向：

```
[redirect] https://passport.jd.com/loginservice.aspx?... -> 302 https://www.jd.com/
[script] https://passport.jd.com/loginservice.aspx?... => https://www.jd.com/
         -> 200 ct=text/html; charset=utf-8 nosniff=nosniff
=> Script response does not have an allowed media type.
```

对照独立 `curl`：

| 请求头 | `passport.jd.com/loginservice.aspx` 响应 |
|---|---|
| 无 `Referer`（引擎当前行为） | `302 Moved Temporarily` -> 首页 HTML |
| 带 `Referer: https://www.jd.com/` | `200 OK`，`Content-Type: text/json;charset=gbk`，无 `nosniff`（classic script 正常执行） |

代码检查：整个 `src/ShoneHtml` 中只有 `HtmlFetch.cs:505` 的禁用头列表出现 `referer`，`HtmlResources`（`src/ShoneHtml/HtmlResources.cs:17-30, 86-102`）从未设置 `Referer` 头，所有脚本/样式/图片/XHR 请求都裸发。浏览器默认按 `strict-origin-when-cross-origin` 发送 `Referer`，JD 的接口与 passport 都依赖它做来源判断。

**验证性临时改动**：在 `HtmlResources.LoadAsync` 对 `*.jd.com` 请求补 `Referer: https://www.jd.com/` 后重跑京东：

| 指标 | 修复前 | 临时补 Referer |
|---|---:|---:|
| `ScriptErrors` | 7（403×4 + 媒体类型×3） | **1**（仅剩 `Script execution time budget exceeded`） |
| 403 次数 | 4 | **0**（api.m.jd.com 变 200 `text/plain` / `application/json`） |
| `passport` 结果 | 302 首页 HTML → 拒绝 | 200 `text/json;charset=gbk` |
| `DomNodes` | 2105 | **2370** |
| `TextChars` | 3162 | **3309**（原反馈 3131~3204） |

- **修复建议（P1，推荐优先）**：在 `HtmlResources` 统一实现 Fetch 规范的 `Referer`（按文档地址与 referrer policy，默认 `strict-origin-when-cross-origin`；重定向后按规范重算），并考虑同时补齐 `Origin`（CORS/POST/部分 XHR 场景），避免各站点接口/JSONP/登录服务把请求判成跨站空来源。修复后预计可同时消除大量站点的 403 与 JSONP 媒体类型报错。
- 参考：V8 基线 `jd` 文本为 4022、DOM 1498；补齐 Referer 后仍与 V8 基线有差距（可能还有脚本执行超时/其他反爬因素），但比现状明显接近。

### 4.2 4 个 `image/Decode` —— 2 个 WebP data URL 缺 base64 填充 + 2 个 AVIF

诊断日志：

```
[data-uri] media=image/avif len=436          （2 次）
[data-uri] base64-fail media=image/webp bytes=46
  prefix=data:image/webp;base64,UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA   （2 次）
```

- WebP 这条 base64 串长度 46（不是 4 的倍数，缺末尾 `==`）；按 WHATWG forgiving-base64 补齐后解码为 34 字节合法文件：`RIFF....WEBPVP8L...`。浏览器对 data URL 的 base64 采用 forgiving-base64（允许省略 padding），而 `DecodeEmbeddedImage`（`src/ShoneHtml/HtmlPage.cs:963-968`）使用 `Base64.DecodeFromUtf8InPlace` 严格模式直接失败。
- 另 2 个是 `image/avif`，同易白属格式不支持。
- **修复建议（P2）**：
  1. `DecodeDataPayload`/base64 分支改为 forgiving-base64：忽略 ASCII 空白、`len % 4 == 2` 补 `==`、`len % 4 == 3` 补 `=`、`len % 4 == 1` 判非法；这也能修复其他站点同类内嵌 WebP/JPEG。
  2. AVIF 如解码器支持则加入白名单。

---

## 5. 阿里云（aliyun）—— 图片解码数量是采样时序问题

反馈“默认等待 25~37 张，延长 10 秒恢复到 167/395，另有 227 张延迟加载”。本轮带时间线诊断复现：

**默认 settle=3000ms：**

```
[settle@535ms]  img=250/250 decoded=12 deferred=227 pending=True loading=False quiet=0
[settle@1270ms] img=250/250 decoded=16 deferred=227
[settle@3064ms] img=394/394 decoded=16 deferred=227
[settle@3288ms] img=394/394 decoded=20 deferred=227
[settle-break]  wall=3532ms frames=7 quiet=0 v=43 pending=True loading=False
```

**--settle-ms 10000：**

```
[settle@5168ms]  decoded=51 deferred=227
[settle@7212ms]  img=395/395 decoded=81 deferred=227
[settle@10132ms] decoded=129 deferred=227
[settle-break] wall=10303ms frames=15 quiet=0 v=175 pending=True loading=False
```

根因由三部分构成：

1. **settle 提前退出条件无视未完成任务**：`MeasurementFrames.SettleAsync`（`tools/ShoneHtml.SiteCompare/MeasurementFrames.cs:120-128`）的退出条件是
   `elapsed >= ms && (frames>=3 && virtualTarget && (quietFrames>=2 || elapsed>=ms+250) || elapsed>=ms+1000)`。
   只要到 `ms+250` 就强制 break，即使 `pending=True`、`quiet=0`（日志已证实）。于是默认 3s 时在 3.5s 左右截断，图片仍在继续下载/解码。
2. **非懒加载图片确实还没下载完**：`page.HasPendingTasks` 仅转发 `ScriptHost.HasPendingTasks`（`HtmlPage.cs:1024`），图片在 `DownloadImageAsync` 中等待/下载/解码阶段不算“pending task”，`Browser.IsLoading` 也早已为 false；同时图片传输并发受 `ResourceTransfers = SemaphoreSlim(4)`（`HtmlPage.cs:131`）限制（而连接池 `MaxConnectionsPerServer=8`），168 张非懒加载图在 3s 内最多只能完成 20~37 张，10s 时已完成 129~167 张。
3. **227 张 deferred 是正常的 `loading=lazy`**：`CheckDeferredImages`（`HtmlImage.cs:211-265`）仅对视口 ±300px 内的懒加载图发起请求，剩余 227 张在首屏外，不滚动就不应解码。以 10s 开发者数据 167/395 + 227 deferred = 394，等价于“非懒加载 168 张几乎全部解码（167/168）”。

**建议**：

- SiteCompare 指标与判定：把“未完成的图片请求/解码”计入等待条件（例如暴露 `PendingImageRequests/PendingResourceTransfers`，或在 `Measure` 前等待非懒加载图 `Pending` 归零，最多到超时），不要在 `ms+250` 无视 `pending` 直接截断；同时展示 `ImgDecoded / (ImgCount - ImgDeferred)` 更有意义。
- 引擎层可选优化：`ResourceTransfers` 并发从 4 提到与连接池一致的 8，可缩短大量图片站点（阿里云、京东等）收敛时间。
- 另：10s 诊断里出现 6 条 `image/InvalidAddress`（`Image address is invalid or unsupported.`），是页面上 `src` 无法解析为 http(s)/data 的图片；与解码时序无关，可单独跟进（当前 `ImgMissingSource=0`，说明不是空 src 而是非法地址）。

---

## 6. 携程 / 微博（ctrip / weibo）

### 6.1 携程：站点验证页跳转，非引擎问题

- 最终地址：`https://verify.ctrip.com/static/ctripVerify.html?returnUrl=...`，标题「携程旅行验证」；
- `dom=86 / layout=37 / text=35 / jsErr=0`，稳定 3s 内 quiet 退出，无脚本/网络错误；
- `Verdict=RESTRICTED` 是由 `Program.Verdict` 的 `verify.*` + 标题「…验证」规则命中，符合站点反爬行为，换真实浏览器同网络同样会进验证页。无需引擎修复。

### 6.2 微博：Sina Visitor System + IndexedDB 桩触发站点错误回调

- 最终地址：`https://passport.weibo.com/visitor/visitor?...`，标题 `Sina Visitor System`；
- `dom=12 / layout=2 / text=0`，页面只有 `<span id="message"></span>` 和脚本；3s 内 `jsErr=2`，10s 复跑 `jsErr=5`，全部同一签名：
  `TypeError: undefined is not a function at _cbError (mini_original.js?v=20161116:1057:13)`；
- 站点脚本源码（`https://passport.weibo.com/js/visitor/mini_original.js?v=20161116`）：

```js
request.onerror = _._cbError;      // 1007
tx.onerror = _._cbError;           // 1050
...
_cbError: function (event) {
    var _ = this, error = event.target.error, ...
    _.error.push([errorMessage, error]);   // 1057：this 实际是 request，不是 helper 对象
    _.status = -2;
}
```

- 根因链路：
  1. 引擎在 `HtmlCompatibilityApis.cs:282-318` 中把 `indexedDB.open()` 实现为“无持久化后端，异步触发 `error` 事件（UnknownError: Database storage is unavailable）”；
  2. 微博的 `IndexedDBHelper.init()` 把 `_._cbError` 直接赋给 `request.onerror`；按 DOM 规范事件回调的 `this` 是 `request` 本身，`this.error` 是 `DOMException`，`_.error.push` 即 `undefined is not a function`；
  3. 真实浏览器 IndexedDB 可用，`open` 成功走 `onsuccess`，不会进入这个本来就有 bug 的 error 分支（若浏览器 IDB 失败，站点同样会在这里抛错）。
- 因此这 2/5 个错误是“引擎 IDB 桩总是失败”与“站点错误处理自身缺陷”叠加的结果；同时 `passport.weibo.com/visitor` 的访客/指纹流程在 10s 内也未完成回跳（仍留在 Visitor 页），这是微博的访客验证流程 + 本环境无法完成指纹/令牌校验导致的 RESTRICTED，与解析/渲染崩溃不同。
- **建议（P2）**：如果希望提高此类“把 IDB 当本地缓存”的站点通过率，可提供一个**内存态最小 IndexedDB**（`open` 成功 → `onupgradeneeded` → `onsuccess`，`createObjectStore/get/put` 在内存 Map 中同步/异步回调），避免走站点残缺的失败路径；否则维持现有桩也可接受，但应把该错误视为站点侧未捕获错误（且 `Expected a DOM node`/`undefined` 类站点错误不要轻易在 DOM 参数校验上放宽）。

---

## 7. 修复建议汇总（按优先级）

1. **P1 `Referer` 请求头缺失（京东 403×4 + 媒体类型×3 的根因，影响面广）**：`HtmlResources.LoadAsync` 按 Fetch 规范补充默认 `Referer`（`strict-origin-when-cross-origin`，随重定向/策略更新），并评估 `Origin`；本地临时补 JD `Referer` 已验证 7→1 错误、DOM 2105→2370、文本 3162→3309。
2. **P1 `data:` classic script 支持（搜狐 `Invalid script URL`）**：`ScriptAddress`/`ResolveAddress` 支持 `data:`（RFC 2397，百分比/base64，长度上限）；同时关注 `html5test` 同类报错。
3. **P1（工具指标）阿里云图片解码采样**：`MeasurementFrames.SettleAsync` 不要在 `settle+250ms` 无视 `pending/quiet` 强退；将非懒加载图片下载/解码纳入等待或单独报告 `ImgDecoded / (ImgCount - ImgDeferred)`；可选把 `ResourceTransfers` 并发 4→8。
4. **P2 `data:` 图片解码**：
   - base64 分支改为 WHATWG forgiving-base64（京东 2 个 WebP data URL 缺 padding）；
   - 补齐 AVIF（易白/京东各 2 个 `data:image/avif`）或把不支持格式单独归类；JXL 保持不支持。
5. **P2 微博 IndexedDB**：可选实现内存态最小 IndexedDB，避免“总是异步 error”触发站点残缺错误回调；不放松 DOM 参数校验。
6. **不改项**：
   - 搜狐 `txt.go.sohu.com/ip/soip`：服务端 TLS renegotiation 后断连，`curl` exit 52 可复现；
   - 搜狐 `track.sohu.com/sa.gif`：返回 `image/gif` 的文本 `success`，解码失败属实；
   - 易白 jsDelivr：本机链路 RST（`curl` exit 35），**不降低 TLS 校验**；
   - 小红书 `removeChild(undefined)`：引擎行为符合规范，V8 对照同样触发；
   - 携程 `verify.ctrip.com` / 微博 `passport.weibo.com/visitor`：站点验证跳转，属 RESTRICTED 预期。

---

## 8. 验证与工作区状态

- 所有临时诊断改动均已还原：`git diff --stat` 为空；仅保留未跟踪的 `tools/ShoneHtml.SiteCompare/results-focus-2026-12-22.json` 作为本轮聚焦基线产物。
- 诊断结论均来自本轮实测（含日志、HTTP 响应、独立 `curl` 对照、`--engine v8` 对照、`--settle-ms 10000` 对照及临时补 `Referer` 的验证性重跑）。

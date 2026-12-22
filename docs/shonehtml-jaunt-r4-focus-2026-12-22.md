# ShoneHtml Jaunt 聚焦问题排查报告（R4，2026-12-22）

- **被测代码**：`HEAD d30417f Fix Referer, data:, avif, forgiving-base64`（诊断用临时改动跑完后已全部还原；工作区仅保留本报告与结果 JSON）
- **排查对象**：手工打开后仍存在问题的 8 个站点：uiarc.dev、ebtool.com（易白）、html5test.com、toolshu.com/fishbowl、baidu.com、sogou.com、cn.bing.com、qq.com
- **运行工具**：`tools/ShoneHtml.SiteCompare`（`once --site <key> --engine jaunt --settle-ms 3000`），视口 1280×900，`HtmlBrowser(TrustedInProcess)` + `HtmlBrowserView(UseLayoutSurface=true, EnableSameOriginFrames=true)`
- **诊断方式**：
  - 在 `SiteCompare/Program.cs` 临时加入 `DIAG_JS`/`DIAG_FILE`（通过反射调用页面 `HtmlPage._scripts.RunInlineScript` 注入检查脚本，读 `document.body[data-diag]`）、`DIAG_EXTRA`（扫描 `LayoutSurface.LastLayout.Items` 文本、`_backgroundPixels`、页面顶部布局项 `DIAG_TOPLAYOUT`、区域 `DIAG_RECT`）、`DIAG_PRE`/`DIAG_PRE_DELAY_MS`（预置动作脚本，用 `SettleAsync` 循环持续驱动任务/布局）、`DIAG_CHILD_FILE`/`DIAG_CHILD_ACTION`/`DIAG_CHILD_DELAY_MS`（反射 `LayoutSurface._children` → 子帧 `HtmlBrowser.Page._scripts` 注入同源 iframe 内部脚本，输出 `===CHILDDIAG===`）；
  - 诊断改动均已 `git checkout` 还原，仅保留未跟踪产物 `tools/ShoneHtml.SiteCompare/results-focus-r4-2026-12-22.json`（8 站基线）。

---

## 0. 结论摘要

| # | 站点 | 用户现象 | 性质 | 根因一句话 | 优先级 |
|---|---|---|---|---|---|
| 1 | uiarc.dev | 版面错乱（以前正常） | **引擎缺口（CSS Nesting）** | `HtmlStyles.ReadStyleBlock` 只识别 `&`/`@media`/`@starting-style` 三种嵌套块，`[data-arc-version="2"] .workspace_grid__D52vr { … }` 内嵌套的 `.workspace_wall`/`.workspace_lane`/`.workspace_track`/`span`/`svg` 等 125 条规则被整段丢弃 → 网格内 SVG 失去 24px 约束按 602px 堆叠，wall 高 38678px、grid 第二行高 38713.7px | **P0** |
| 2 | ebtool.com | 工具菜单扁平化；prism.min.js SSL 报错 | **外部网络（jsDelivr TLS RST）** | 3 个 jsDelivr CSS（bootstrap/prism/bootstrap-icons）+ 4 个 JS 全部 TLS 被重置，Bootstrap 样式缺失导致 `navbar`/`dropdown-menu` 退回默认块级/列表样式；本机 `curl` 同样 RST，非引擎解析错误 | 无需改引擎（建议网络环境复测） |
| 3 | html5test.com | `script[10]: Invalid script URL.` | **引擎缺口（module data: 脚本）** | `h5-engine.js` 动态创建 `<script type="module" src="data:text/javascript;...">`，`HtmlScriptLoading.LoadScriptAsync` 的 `data:` 分支无论是否 module 都走 `ReadDataScript`，而 `ReadDataScript` 第 1 行 `if (!IsTrustedInProcess || script.Module) throw new HttpRequestException("Invalid script URL.")` | **P1** |
| 4 | toolshu.com/fishbowl | 全屏、分享给朋友、二维码等文字及图标显示不对 | **引擎缺口（图标字体 + `@font-face`）** | layui/FontAwesome 图标用 `::before { content: "\e641" }` 等 PUA 码位，`HtmlStyles` 解码为 U+E641 等字符，但引擎完全没有 `@font-face` 字体加载（`font-face` 仅出现在 `FontFace` 空构造器名单与 SVG 标签名单中），`layui-icon`/`FontAwesome` 字体不存在 → 渲染成乱码/问号/豆腐块；`全屏 *` 的多余 `*` 是站点自身模板 | **P1**（图标字体）/ P2（伪元素内容） |
| 5 | toolshu.com/fishbowl | 首次点击“开始测试”进入测试页后，切换鱼数量渲染卡住，后续再次进去正常 | **引擎缺口 + 站点脚本时序/性能叠加（部分定位，SiteCompare 未完全复现）** | ① ≥约 1124 条鱼时 `SetFishCount` 在同一 JS turn 内循环 `AddFish→SetAudio→water.waterAudio.volume=…`，`HtmlMedia.UpdateVolume` 每次都 `Notify("volumechange")→QueueMediaTask→PostTask`，一次同步循环投递 ~1900 条任务，超过 `HtmlTaskQueue.Capacity = 1024` → 溢出抛 `Page task queue limit exceeded`（隔离渲染模式下 `TerminateRenderer→Abort()` 直接终止页面）；② 子页面脚本尚未全部加载完成时（`Task.Delay` 阻塞消息泵实测 `readyState=loading`、`Logo/FPSMeter/Keyboard=undefined`）调用 `Initialize()`，`Performance` 仍是宿主注入的构造器 → `Application.js:20 new Performance()` 抛 `TypeError: Illegal constructor`，初始化在创建 `water/frame/fishBowl/logo/fpsMeter` 前中断，`loadingCover` 遮罩永不隐藏；③ 每条鱼 6 次 Canvas 变换 + `drawImage`，上千条鱼在布局表面软件光栅下首帧开销巨大 | **P1** |
| 6 | baidu.com | 百度热搜显示为从上到下列表、下部错乱（WebView 为双栏） | **引擎缺口（matchMedia）** | `baidu-adaptive.js` 用 `matchMedia("(max-width: 593px)")` 判定窄屏；`HtmlCompatibilityApis.BindMatchMedia` 对含 `width` 的 query **一律返回 `matches=true`**（1280 宽也命中），站点给 `#s-hotsearch-wrapper` 加 `s-hotsearch-single` 类，命中 `.pc-home-index.s-adaptive-exp .s-hotsearch-wrapper.s-hotsearch-single .s-hotsearch-content{display:flex;flex-direction:column}` → 热搜变单列 | **P0**（一行修复，影响面广） |
| 7 | sogou.com | 搜索框上方“搜狗搜索”图标没有渲染出来 | **引擎缺口（`image-set()` 背景）** | `#logo-l > span.logo` 的 `background-image` 是 `-moz-image-set(url(//…logo_880x280.png) 2x,url(//…logo_440x140.png) 1x)`（`#logo-s` 用 `-webkit-image-set`）；`HtmlStyles` 原样保存；`CssTokens` 配对括号使整个 `image-set(...)` 保持为单个 token，`HtmlAwAUILayoutSurface.PaintBackground` 只识别以 `url(` 开头的 token 或渐变，内层 `url(...)` 从未被取出 → 不加载/不绘制 | **P1** |
| 8 | cn.bing.com | Rewards 文字渲染有问题 | **引擎布局缺陷（probe 跳过嵌套容器 + flex 缺 `min-width:auto`）** | `#hdr`（flex + space-between）对块级子项 `#id_container` 调 `IntrinsicItemWidth→ProbeIntrinsicWidth`，探测期间 `_probing=true` 使 `HtmlLayout.cs:955` 跳过嵌套 flex（`#idCont`/`#id_h`/`#id_rh_w`/`.b_clickarea`）布局，`#idCont` 被定成 119px；真实布局 `FlexSizes` 按 `flex-shrink:1` 压缩所有 flex 子项且没有 `min-width:auto`（min-content）下限，`span.points-container` 被压到 `width=0px` → “Rewards” 每字一行竖排 273px 高、top=-102 | **P1** |
| 9 | qq.com | 横排超链接没有渲染出来 | **引擎布局缺陷（绘制顺序）** | `.top-header`（`position:relative; z-index:auto`，背景 `url(...1795004613878.png)`）与频道栏 `.channel-header`/`.nav-link`（白字）重叠；`Plane.PaintOrder` 把所有 `Positioned` 嵌套 plane 排到 phase 3（最后绘制），非 positioned/inline 项在 `_hasFloats=false` 时统一 phase 0，导致 `DIV.top-header` 背景（`ITEM[1843]`）画在 `A.nav-link` 白字（`ITEM[14]/[15]`）之后，盖住导航文字 | **P1** |

---

## 1. 复现方式与基线

```sh
dotnet build tools/ShoneHtml.SiteCompare/ShoneHtml.SiteCompare.csproj -c Release -v q --nologo
tools/ShoneHtml.SiteCompare/bin/Release/net11.0/ShoneHtml.SiteCompare.exe once --site <key> --engine jaunt --settle-ms 3000 --out <file.json>
```

> `--engine jaunt` 在 `SiteCompare` 下为 `HtmlBrowserScriptMode.TrustedInProcess`，`Renderer` 为 null（影响 §5.2 的 `TerminateRenderer` 行为说明）。站点键与 URL 来自 `samples/ShoneHtml.AwAUI.Demo/SiteCatalog.cs`。

8 站基线（`results-focus-r4-2026-12-22.json`，各站独立 `once` 子进程）：

| key | URL | 判定 | DOM | Layout项 | 文本 | 图片 | deferred | jsErr | resFail | 备注 |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---|
| `arc` | https://uiarc.dev/ | OK | 1575 | 716 | 2867 | 3/3 | 0 | 0 | 0 | **判定 OK 但布局高度 43968px（诊断运行 `arc.json` 为 RESOURCE-LIMITED，预算浮动）** |
| `ebtool` | https://ebtool.com/zh-CN/html5-test/ | PARTIAL | 3522 | 4780 | 17527 | 1/1 | 0 | 5 | 5 | `script[17] (prism.min.js): SSL…远程主机强迫关闭了一个现有的连接` |
| `h5test` | https://html5test.com/ | PARTIAL | 3365 | 2496 | 8913 | 0/0 | 0 | 1 | 0 | `script[10]: Invalid script URL.` |
| `fishbowl` | https://toolshu.com/fishbowl | OK | 769 | 451 | 1731 | 116/119 | 0 | 0 | 0 | 仅覆盖外层页，iframe 内页需子帧诊断 |
| `baidu` | https://www.baidu.com/ | OK | 495 | 213 | 326 | 17/19 | 0 | 0 | 11 | `MissingReference:1` + `Decode` 噪声 |
| `sogou` | https://www.sogou.com/ | OK | 136 | 86 | 213 | 0/0 | 0 | 0 | 2 | 2 × `image/Decode` |
| `bing-cn` | https://cn.bing.com/ | OK | 489 | 468 | 803 | 3/4 | 1 | 0 | 4 | 3 × `Decode` + 1 DNS `Network` |
| `qq` | https://www.qq.com/ | OK | 2071 | 2167 | 5550 | 105/107 | 0 | 0 | 7 | 另一次复跑为 RESOURCE-LIMITED（预算浮动），不影响本次定位 |

> 说明：R4 基线中 6 个站判定为 OK，问题集中在**布局/绘制/图标字体/子帧交互**层面，SiteCompare 现有指标（DOM/文本/错误数）无法自动暴露，需要逐项对照视觉或布局快照。

---

## 2. uiarc.dev —— CSS 原生嵌套未解析导致版面错乱

### 2.1 现象与布局证据

- 基线：`OK / dom=1575 / layout=716 / text=2867 / jsErr=0`；诊断运行 `arc.err`：

```
scrollW=1280 scrollH=43968.72
sheets=14 sheetsRules=538,295,581,18,109,664,31,518,12,555,31,28,79,671
sheet8 rules=12 href=https://uiarc.dev/_next/static/css/26d3de50b133e3ee.css   ← 19KB 样式表只解析出 12 条规则
```

- `arc3.err`（`DIAG_RECT` / 元素计算样式链）：

```
wall   rect=646,2802,602,38678 disp=block  h=38678px pos=static flex=(无) gtc=none
  <DIV class="workspace_stage__gsdYc workspace_wall__wrJr_">           ← 应为 display:grid
    <DIV class="workspace_lane__zwozU">  rect=646,2802,602,12100 disp=block   ← 应为 display:flex
      <DIV class="workspace_track__eulHb"> rect=646,2802,602,12100 disp=block ← 应为 display:flex; width:max-content
        <SPAN> disp=inline  rect=0,0,0,0
          <svg> rect=646,2817,15,15
          <svg> rect=646,2832,602,602   ← 应受 .workspace_track__eulHb svg{width:24px;height:24px} 约束
```

- `arc2.err`：

```
grid rect=32,2331,1216,39185 disp=grid gtc=602px 602px gtr=459.19px 38713.7px
k2 <DIV class="workspace_tile__gJAla"> rect=32,2802,602,38714
k3 <DIV class="workspace_tile__gJAla"> rect=646,2802,602,38714   ← 第 2 行被撑到 38713.7px
```

### 2.2 根因定位

`uiarc.dev` 的 Next.js 样式大量使用 CSS 原生嵌套。`26d3de50b133e3ee.css` 原文：

```css
[data-arc-version="2"] .workspace_grid__D52vr{
  --horizon:oklch(...); ...
  display:grid; gap:12px; grid-template-columns:repeat(2,minmax(0,1fr));
  .workspace_tile__gJAla{...}
  .workspace_stage__gsdYc{... container-type:inline-size; ...}
  .workspace_stage__gsdYc.workspace_wall__wrJr_{display:grid;...}
  .workspace_lane__zwozU{display:flex}
  .workspace_track__eulHb{display:flex;flex:none;gap:var(--wall-gap,10px);width:max-content}
  .workspace_track__eulHb span{display:grid;place-items:center;width:var(--wall-mark,max(50px,9cqw));aspect-ratio:1;...}
  .workspace_track__eulHb svg{width:24px;height:24px}
  ...
}
```

`HtmlStyles.ReadStyleBlock`（`src/ShoneHtml/HtmlStyles.StartingStyle.cs:28-59`）只处理三种嵌套头，其余嵌套块直接丢弃：

```28:59:src/ShoneHtml/HtmlStyles.StartingStyle.cs
// Keep declaration runs on either side of nested blocks in their original source order.
private static void ReadStyleBlock(ReadOnlySpan<char> selectors, ReadOnlySpan<char> body, ParsedSheet sheet, string[] media, IElement? link, int depth, bool starting)
{
    ...
    var header = body[offset..open].Trim();
    body = body[(open + 1)..];
    var end = EndBlock(body);
    if (end < 0) return;
    if (header.Equals("@starting-style", StringComparison.OrdinalIgnoreCase))
        ReadStyleBlock(selectors, body[..end], sheet, media, link, depth + 1, true);
    else if (header is "&")
        ReadStyleBlock(selectors, body[..end], sheet, media, link, depth + 1, starting);
    else if (header.StartsWith("@media", StringComparison.OrdinalIgnoreCase) && ...)
        ReadStyleBlock(selectors, body[..end], sheet, [.. media, header[6..].Trim().ToString()], link, depth + 1, starting);
    body = body[(end + 1)..];
    offset = 0;
}
```

- 用与引擎相同的 `ReadRules/ReadStyleBlock/FindDelimiter/EndBlock` 逻辑复算 `26d3de50b133e3ee.css`：共识别 133 个块，其中 **125 个嵌套块被丢弃**（包括 `.workspace_head__u7z8y`、`h2`、`.workspace_tile__gJAla`、`.workspace_stage__gsdYc`、`.workspace_wall__wrJr_`、`.workspace_lane__zwozU`、`.workspace_track__eulHb`、`span`/`svg` 规则及嵌套 `@container`/`@supports`），顶层规则仅 12 条，与 `arc.err` 的 `sheet8 rules=12` 吻合。
- 顶层 `ReadRules`（`src/ShoneHtml/HtmlStyles.cs:1105-1141`）也未处理 `@container`（该站多处 `container-type:inline-size` + `@container (max-width: …)` + `cqw` 单位），`@container` 块整体被跳过。
- 规则丢失后：`.workspace_wall` 没有 `display:grid`（退回 block），`.workspace_lane`/`.workspace_track` 没有 flex/width 约束，`span` 退回 inline，`svg` 失去 `width:24px;height:24px` 按默认/固有尺寸 602px 逐个堆叠 → 一个 lane 高 12100px、wall 高 38678px，`.workspace_grid` 的 auto 行被撑到 38713.7px，整页 43968px。**这就是“以前正常、现在版面错乱”的根因**：`git log -L 28,59:src/ShoneHtml/HtmlStyles.StartingStyle.cs` 显示，`ReadStyleBlock` 自 `001cf26 Enhance HtmlXXX to support react htmls` 引入起就只处理 `&`/`@media`/`@starting-style` 三种嵌套头（后续 `4cfb722`/`d864237` 仅做参数与重构），通用 CSS Nesting 从未被解析；uiarc.dev 的样式表已改为大量使用原生 Nesting（外层 `[data-arc-version="2"] .workspace_grid__D52vr{ … }` / `.workspace_section__B334O{ … }` 把子规则整体包进父规则块内），于是这些规则被整段丢弃。

### 2.3 修复建议（P0）

1. **完整实现 CSS Nesting**（`ReadStyleBlock`）：
   - 非 at-rule 嵌套块（`.foo`、`h2`、`.a > .b` 等）：按规范展开选择器——含 `&` 的用 `&` 替换父选择器；不含 `&` 的等价于 `父选择器 + " " + 子选择器`（如 `h2` → `.workspace_grid__D52vr h2`），组合父选择器列表逐个展开；支持相对选择器 `> .b`、`+`、`~`；
   - 嵌套 at-rule：`@supports`/`@layer`/`@container`/`@media` 可相互嵌套并累积条件（`@media` 累积到 `media[]`，`@supports` 先做 `SupportsCondition` 判断），内部规则继续用当前累积的嵌套选择器展开；
   - 保留声明与嵌套规则的源顺序（引擎已有“declaration runs on either side of nested blocks”结构，扩展 `header` 分支即可）。
2. **`@container` 容器查询**：至少不丢弃内部规则；可选按 `container-type`/`container-name` 求值 `inline-size` 宽度条件（`container-type:inline-size` 已在 `.workspace_stage__gsdYc` 中出现）。
3. 回归测试：把 UiArc 这套嵌套样式作为 fixture（含嵌套 `@supports`/`@media`/`@container`、类型选择器 `h2`/`h3`、相对选择器 `>`）。

---

## 3. ebtool.com（易白）—— 菜单扁平化与 prism.min.js SSL 均为 jsDelivr TLS RST

### 3.1 现象与基线

- 反馈：工具菜单变扁平化（以前正常）；`script[17] (https://cdn.jsdelivr.net/npm/prismjs@1.29.0/prism.min.js): The SSL connection could not be established, see inner exception. (远程主机强迫关闭了一个现有的连接。)`
- 基线：`PARTIAL / dom=3522 / layout=4780 / text=17527 / jsErr=5 / resFail=5`。

### 3.2 诊断证据（`eb1.err` / `eb1.json`）

```
styleSheets=5 links=5
navbar=NAV disp=block bg=rgba(0,0,0,0) pos=static
navbar-nav=disp=block flexDir=row listStyle=disc
dropdown-menu=disp=block pos=static
nav-link=disp=inline color=rgb(104, 179, 255) deco=underline
scripts: bootstrap=undefined QRCode=undefined jQuery=undefined Prism=undefined
  sheet[0] https://ebtool.com/s/css/base.css rules=21
  sheet[1] https://ebtool.com/s/css/theme.css rules=9
  sheet[2..4] (inline) rules=3 / 4 / 18
```

脚本错误 5 条（`ScriptErrorSamples`）：

```
script[9]  (…/qrcodejs@1.0.0/qrcode.min.js): HttpRequestException: The SSL connection could not be established…
script[11]: JsException: ReferenceError: QRCode is not defined
script[15] (…/jquery@3.7.1/dist/jquery.min.js): HttpRequestException: The SSL connection could not be established…
script[16] (…/bootstrap@5.3.3/dist/js/bootstrap.bundle.min.js): HttpRequestException: The SSL connection could not be established…
script[17] (…/prismjs@1.29.0/prism.min.js): HttpRequestException: The SSL connection could not be established…
```

资源失败 5 条：

```
stylesheet:Network:https://cdn.jsdelivr.net/npm/bootstrap@5.3.3/dist/css/bootstrap.min.css: The SSL connection could not be established…
stylesheet:Network:https://cdn.jsdelivr.net/npm/prismjs@1.29.0/themes/prism.min.css: The SSL connection could not be established…
stylesheet:Network:https://cdn.jsdelivr.net/npm/bootstrap-icons@1.11.3/font/bootstrap-icons.css: The SSL connection could not be established…
image:Decode::Embedded image data could not be read.
image:Decode:about:blank:Image data could not be decoded.
```

- 关键点：**3 个 jsDelivr 样式表（bootstrap.min.css、prism.min.css、bootstrap-icons.css）与 4 个 jsDelivr 脚本全部因同一 TLS 错误失败**，本地 `base.css`/`theme.css` 正常加载；没有 Bootstrap 的 `.navbar/.nav-link/.dropdown-menu` 规则，导航自然退化为 `display:block`、`list-style:disc`、链接默认蓝色带下划线——**“菜单扁平化”不是 CSS 解析错误，而是样式表没下载到**。
- 独立 `curl` 验证（本轮及上一轮一致）：`curl https://cdn.jsdelivr.net/npm/…` 直接 `curl: (35) Recv failure: Connection was reset`；`curl https://ebtool.com/s/css/base.css` 200 OK。属本机到 jsDelivr 链路的 TLS 握手被重置，与 `HtmlResources.cs:14-30` 的 `SocketsHttpHandler` 配置无关（未降低 TLS 校验标准的前提下无法由引擎修复）；WebView 走系统网络栈/会话可能可访问，故手工打开 WebView 正常。

### 3.3 结论与建议

- **不是引擎解析缺陷**；反馈的 `script[17] prism.min.js SSL` 与菜单扁平化同源，均为 jsDelivr 不可达。无需放宽 TLS 校验。
- 建议：在可访问 jsDelivr 的网络/代理环境复测；或给回归站点配置本地镜像/离线缓存。若希望 WeakNetwork 场景体验更好，可考虑对同一 CDN 失败做一次短暂重试并保留失败统计（不改变 TLS 策略）。

---

## 4. html5test.com —— `script[10]: Invalid script URL.` 来自 module 类型的 `data:` 脚本

### 4.1 诊断证据

- 基线 `h5.json`：`PARTIAL / status=script[10]: Invalid script URL. / ScriptErrorSamples=["script[10]: HttpRequestException: Invalid script URL."] / dom=3365 / items=2496`。
- `h5.err`（`DIAG_FILE` 扫描页面全部 `<script>`）：

```
scriptCount=9
script[7] type=null   src=data:text/javascript;charset=utf-8,window ...              len=41
script[8] type=module src=data:text/javascript;charset=utf-8,var test_module_scope = true; window.callback_fea7eb(typeof window.test_module_scope === 'undefined')   len=136
```

> `script[8]`（引擎给外部/动态脚本的编号到执行时记录为 `script[10]`）来自站点 `h5-engine.js` L4161-4163 的动态插入：创建一个 `type="module"`、`src="data:text/javascript;charset=utf-8,..."` 的 `<script>` 并插入页面。

### 4.2 源码定位

`src/ShoneHtml/HtmlScriptLoading.cs:290-295`：

```290:295:src/ShoneHtml/HtmlScriptLoading.cs
if (script.Src.AsSpan().TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
{
    var text = ReadDataScript(script);
    if (!PostLoadingTask(source, () => EvaluateClassic(text, DataScriptAddress))) FailToSchedule();
    return;
}
```

`ReadDataScript`（`src/ShoneHtml/HtmlScriptLoading.cs:447-476`）第 1 行：

```447:450:src/ShoneHtml/HtmlScriptLoading.cs
private string ReadDataScript(Script script)
{
    if (!IsTrustedInProcess || script.Module) throw new HttpRequestException("Invalid script URL.");
    if (script.Src!.Length > MaximumDataScriptSize) throw new HttpRequestException("Data script URL length limit exceeded.");
```

- 上一轮（d30417f）新增的 `data:` 支持只覆盖 classic 脚本：`ReadDataScript` 对 `script.Module == true` 直接抛 `Invalid script URL.`；而且 `LoadScriptAsync` 的 `data:` 分支完全绕过 `script.Module` 检查，即使不抛错也会用 `EvaluateClassic(..., DataScriptAddress)` 按 classic 执行（缺少 module 的严格模式、独立作用域、`import`/`export` 与模块完成语义 `done`）。
- 站点该脚本用于检测模块作用域：`typeof window.test_module_scope === 'undefined'`（模块内 `var` 不挂到 `window`），classic 执行会把 `var test_module_scope` 挂到全局从而误判。

### 4.3 修复建议（P1）

- 在 `LoadScriptAsync` 的 `data:` 分支区分 `script.Module`：
  - classic：保持现有 `ReadDataScript` → `EvaluateClassic` 路径；
  - module：放宽 `ReadDataScript` 对 `script.Module` 的拒绝，解码出文本后构造模块记录（与 `DownloadGraphAsync` 等价的 `ModuleGraph`/`CreateModule`/`EvaluateGraph` 路径），使用 `data:` 虚拟地址做相对导入基准，并照常调用 `done` 结束脚本加载；同时保证 module 严格模式/作用域（模块内顶层 `var` 不创建 `window` 属性），覆盖 `import` 失败时的 error 事件语义。
- 与上一轮搜狐 classic `data:` 脚本一起加回归测试。

---

## 5. toolshu.com/fishbowl

fishbowl 有两个独立问题：外层页工具栏文案/图标，以及点击“开始测试”后 iframe（`/uploads/static/fishbowl/index_zh.html`）内的卡住问题。

### 5.1 全屏、分享给朋友、二维码等文字及图标显示不对

#### 证据

- `fish1.err`：

```
<BUTTON> id=toolshuFullscreenBtn cls=des0ktop-only rect=1109.0,182.0,106.0,26.8 … txt="全屏 *"
  └ <I> cls=fa fa-expand rect=1120.0,188.4,14.0,14.0 fs=14px ff=FontAwesome txt=""
```

- `fish3.err`（右下角 `UL.layui-fixbar`，fixed 50×50 半透明按钮）：

```
li.layui-icon.layui-icon-share  lay-type="share"   ::before  ff=layui-icon
li.layui-icon                   lay-type="qrcode"  <i class="fa fa-qrcode">
li.layui-icon                   lay-type="dark-mode" <i class="layui-icon layui-icon-moon"> / layui-icon-light
li.layui-icon                   lay-type="wide-screen" <i class="layui-icon layui-icon-screen-full"> / layui-icon-screen-restore
li.layui-icon                   lay-type="home" <i class="fa fa-home">
```

- `fish2.err`：`font checks: fa fonts=undefined`（`document.fonts` 不存在）；`fish4.err` `DIAG_RECT="1180,600,1280,850"` 布局项：

```
RECT[448] LI.layui-icon layui-icon-share  rect=1200,627,30,30  text='¤œ'  pseudo=  ff=layui-icon color=#fff
RECT[451] I.fa fa-qrcode                  rect=1200,678,30,30  text='?'    ff=FontAwesome
RECT[454] I.layui-icon layui-icon-moon    rect=1200,729,30,30  text='¦\'   ff=layui-icon
RECT[456] I.layui-icon layui-icon-screen-full rect=1201.5,782.67,27,27 text='¤|' ff=layui-icon
```

> `layout.Items` 里这些文本是 CSS `content` 解码出的 PUA 码位（如 `\e641` → U+E641、FontAwesome `\f029` → U+F029，stderr 经 GBK/终端转码显示为 `¤œ`/`?` 等）；不是站点文本为空。

- 源码：
  - layui/FontAwesome CSS 用伪元素 `::before { content: "\e641" }` 提供图标；
  - `HtmlStyles.cs:1934-1936` 把 `content` 交给 `DecodeCssString`（`HtmlStyles.cs:1235-1257`），十六进制转义按 Unicode 标量解码（`char.ConvertFromUtf32(scalar)`），得到 U+E641 等 PUA 字符；
  - `HtmlLayout.cs:590-608 AddGenerated`（伪元素）与 `HtmlLayout.cs:915`（常规文本）把该字符串交给 `frame.Content.AddText(...)`，`font-family` 为 `layui-icon`/`FontAwesome`；
  - 全仓库检索 `@font-face`/`FontFace`/`woff`/`woff2`/`truetype`/`opentype`：**除 `HtmlCompatibilityApis.cs:255` 把 `FontFace` 列为存在的空构造器名、`HtmlWebComponents.cs:254-255` 把 SVG 标签列入自定义元素排除名单外，没有任何 `@font-face` 规则解析、字体文件下载或字体注册实现**；`fish3.err` 显示 `@font-face` 规则存在于 layui/font-awesome 样式表（`S1/S2/S3`）但从未被使用；
  - `HtmlAwAUILayoutSurface.MeasureText/ResolveFontFamilies`（`HtmlAwAUILayoutSurface.cs:539-591`）只能把字体名交给宿主 `TextEngine`，而宿主系统没有安装 `layui-icon`/`FontAwesome` → 用默认字体绘制 PUA 码位 → 乱码、问号、豆腐块。
- 两个附加事实：
  - `#toolshuFullscreenBtn` 的 `全屏 *` 多出的 ` *` 来自站点自己的注入脚本 `asset/config/customJs_zh-CN.js`：`` `${lang=="en"?"Fullscreen":"全屏"} *` ``，不是引擎问题；
  - 分享/二维码的“分享给朋友”“二维码”等文案来自 `js/i18n.js` 的 `shareFriends`/`qrCode` 与 layui `util.fixbar` 的 tooltip，字体图标缺失时这些按钮显示为空白/乱码，用户感知为“文字及图标显示不对”。

#### 修复建议

1. **P1 实现 `@font-face` 与图标字体加载**：
   - 解析 `@font-face { font-family; src: url(...) format(...); font-weight; font-style; unicode-range }`（至少支持 `woff2`/`ttf`/`otf` 中的一种与 `local()` 跳过）；
   - 字体文件走现有 `HtmlResources`/`HtmlPage` 资源管线下载并纳入缓存，按 `font-family` 注册给 `AwAUI` 的 `TextEngine`（需要 `TextEngine`/字体管理支持动态注册字体与字形回退）；
   - 在伪元素绘制、`canvas.measureText/fillText` 中按同一字体表选择字体；补充 `document.fonts`（`FontFaceSet`：`add/load/loadAll/check/ready/status` + `loadingdone` 等）供站点检测。
2. **P2 细节排查**：在补齐字体加载后复测 `\e641`/`\f029` 是否仍出现异常码位；若仍异常，检查 `AddText`/`MeasureText`/`TextEngine` 路径对 PUA/非 BMP 字符的处理（`DecodeCssString` 本身输出的是正确码位）。
3. 同步检查 `PaintText`/文本渲染对“字体缺失时 PUA 字符”的降级（至少不绘制成乱码；可选回退为空白/方块以贴近浏览器 tofu）。

### 5.2 首次点击“开始测试”进入测试页后，切换鱼数量渲染卡住，后续再次进去正常

#### 站点结构（本地抓取 `/tmp/p4/fbjs/*`）

外层按钮 `#fb-start-btn`（`asset/fishbowl_zh-CN.js`）点击后动态插入 `DIV#fb-fullscreen-overlay`，内含 `<iframe src="/uploads/static/fishbowl/index_zh.html">`；子页面按顺序加载 11 个脚本：

```
Script/Application.js → LoadingCover.js → Resources.js → Water.js → FishBowl.js → Fish.js
→ Frame.js → Keyboard.js → Logo.js → FPSMeter.js → Performance.js（最后）
```

`<body onload="Initialize()">`，`Initialize()`（`Application.js:15-27`）依次执行 `LoadResources()`（10 张图，`onload=ResourceLoadComplete`，满 10 张后 `setTimeout(FinishLoading, 400)`）、`new LoadingCover()`、`performance = new Performance()`（**第 20 行**）、`new Water()/Frame()/FishBowl()/Logo()/FPSMeter()`、`ResizeScene()`、`AttachEvents()`、`StartDrawing()`（`setInterval(DrawScene, 16.7)`）。`FinishLoading()` 再 `ResizeScene()`、`loadingCover.Hide()`、`fishBowl.SetFishCount(10)`。菜单点击 `HandleMenuClick(n)` → `fishBowl.SetFishCount(n)`。

#### 实测记录

| 诊断 | 场景 | 结果 |
|---|---|---|
| `fish9`~`fish12` | `DIAG_PRE` 点开始按钮后用 `Task.Delay` 等待（**消息泵被阻塞**） | 子页面 `readyState="loading"`，`Logo/FPSMeter/Keyboard=undefined`，最后几个脚本未执行；此时手动调用 `Initialize()` 抛错（见下） |
| `fish10`（`child2.js` 手动 `Initialize()`） | 同上未加载完 | `"called":"ERR Illegal constructor \| TypeError: Illegal constructor at Initialize (…/Script/Application.js):20:19"`；`perfStr:"function(...args){ return call(host, new.target ? 'new':'call', this, htmlElement ? …"` |
| `fish13`（`DIAG_PRE` 点击开始 + `SettleAsync(150)` 循环泵送 8s） | 首次冷启动进入测试页 | 子页面 10 张图全部加载（`imgMask=1:1800x1600 … imgFish=1:5200x400`）、`res.completed=true`、`fish=10`、`drawCount=311`、`loading.vis="hidden"`、`ScriptErrors=0`、`Budget=0` → **正常** |
| `fish14` | 子页面内点击菜单切换到 100 条 | `clickMs≈3`，`fish=100`、`current="100"`、`drawCount` 303→416、`ScriptErrors=0` → 正常 |
| `fish15` | 切换到 1000 条 | `fish=1000`、`drawCount` 继续增长、`drawTime=20.59ms`、`ScriptErrors=0` → 正常 |
| `fish16`/`fish17` | 切换到 2000 条 | `fish=2000`、`drawCount` 继续增长（384→537），但均出现 **`ScriptErrors=1`：`task queue: InvalidOperationException: Page task queue limit exceeded.`，`ScriptBudgetExceeded=1`** → 判定降为 PARTIAL |

#### 已定位的机制与源码

**① `Task.Delay` 阻塞消息泵导致子页面脚本只加载了一部分（诊断假象，但也揭示真实风险）**

`HtmlAwAUILayoutSurface.ChildFrame`（`src/ShoneHtml.AwAUI/HtmlAwAUILayoutSurface.Frames.cs:48-76`）用 `parent.Context` 新建 `HtmlBrowser` 并 `NavigateAsync`；子页面脚本加载/求值依赖 `HtmlTaskQueue.Pump` 在页面上下文线程运行。SiteCompare 的 `PumpContext` 是专用线程上的手动消息泵，如果外部只 `Task.Delay` 不调用 `SettleAsync`，子页面网络续体/任务根本不推进，脚本停在半途。此时：

- `Performance` 仍是宿主注入的全局构造器：`HtmlCompatibilityApis.cs:556-564`：

```556:564:src/ShoneHtml/HtmlCompatibilityApis.cs
private void BindPerformanceAndEnvironment()
{
    var performancePrototype = new JsObject { Prototype = _eventTargetPrototype };
    Constructor("Performance", 0, _ => throw TypeError("Illegal constructor"), performancePrototype);
    ...
    _window.DefineOwnProperty("performance", PropertyDescriptor.Data(JsValue.From(performance), writable: true, configurable: true));
```

- 站点 `Script/Performance.js` 最后加载并定义顶层 `function Performance() { ... }`，完整加载后覆盖全局，`new Performance()` 正常（fish13 已证）；若在 `Performance.js` 执行前调用 `Initialize()`（或 `Performance.js` 因网络/预算失败未执行），`Application.js:20` 就会拿到宿主构造器并抛 `TypeError: Illegal constructor`，`Initialize()` 在创建 `water/frame/fishBowl/logo/fpsMeter` 之前中断 → `ResizeScene()`/`AttachEvents()`/`StartDrawing()`/`FinishLoading()` 全部不执行 → `loadingCover` 白屏遮罩（`canvas#LoadingCanvas`）永远不隐藏，页面看起来“卡住”，只能退出重进。
- 这给出一个真实环境可能的触发路径：若首次进入时子帧脚本加载受慢网络/资源预算/任务队列溢出影响导致 `Performance.js` 未执行或 `onload` 时序异常，就会复现“首次卡住、再进正常”（第二次缓存命中、脚本齐全）。
- 另注：`ChildFrame` 构造 `HtmlBrowserOptions` 时只复制了 `MaximumPageResources`、`MaximumLoopIterations`、`MaximumExecutionSteps`、`ScriptTimeout`、`PageScriptTimeout`、`OnScriptError`（`Frames.cs:54-72`），**未复制 `MaximumTimers` 等其余预算项**，与父页面预算不一致；子页面诊断时 `document.fonts` 亦为 `undefined`。

**② ≥约 1124 条鱼时任务队列必溢出（确定性问题）**

- `Script_FishBowl.js:299-328 SetFishCount(count)`：`this.fish = new Array()`；先 `AddFish(true)` 一条，再在**同一个 JS turn** 的 `for (i = 0; i < count - 1; i++) this.AddFish(false)` 中创建 `count-1` 条：
  - `AddFish` → `new Fish()`、`f.InitializeRandom()`、`this.fish.push(f)`、`this.SetAudio()`；
  - `SetAudio`：`var volume = this.fish.length / 2000 * fishBowl.fishBowlSpeed;` 钳制在 `[0.05, 0.75]` 后 `water.waterAudio.volume = volume;`；
- `HtmlCompatibilityApis.cs:423-430` 的 `volume` setter → `SetVolume` → `UpdateVolume` → `Notify("volumechange")`（`HtmlMedia.cs:340-357`）：

```340:357:src/ShoneHtml/HtmlMedia.cs
internal void SetVolume(double volume, bool muted)
{
    if (UpdateVolume(volume, muted)) Send(HtmlMediaCommand.Volume);
}
...
private bool UpdateVolume(double volume, bool muted)
{
    if (!double.IsFinite(volume) || volume is < 0 or > 1 || (Volume == volume && Muted == muted)) return false;
    (Volume, Muted) = (volume, muted);
    Notify("volumechange");
    return true;
}
```

```190:197:src/ShoneHtml/HtmlMedia.cs
private void Notify(string name)
{
    var generation = _generation;
    page.ScriptHost?.QueueMediaTask(() =>
    {
        if (_generation == generation) page.DispatchEvent(Element, name, bubbles: false);
    });
}
```

- `QueueMediaTask`（`HtmlCompatibilityApis.cs:496`）→ `PostTask("media", …)` → `PostLoadingTask` → `HtmlTaskQueue.Post`；`HtmlTaskQueue`（`HtmlTaskQueue.cs:9-11,26-41`）容量固定 `Capacity = 1024`：

```26:41:src/ShoneHtml/HtmlTaskQueue.cs
public bool Post(string source, Action work)
{
    ...
    accepted = _ready.Count < Capacity;
    if (accepted) _ready.Enqueue(new(source, work, ...));
    else _overflow = true;
    ...
    return accepted;
}
```

- 数值：鱼数量从 1 增长到 2000 时，前 ~100 条时 `volume = length/2000` 均被钳到 `0.05`（不变化、不 `Notify`），之后 101…2000 共 **约 1900 次**音量变化，每次投递 1 条 `media` 任务 → 一次同步循环里 > 1024 上限 → `_overflow = true`；后续 `Pump` 遇到 `_overflow` 生成抛错任务（`HtmlTaskQueue.cs:84-93`）：

```84:88:src/ShoneHtml/HtmlTaskQueue.cs
if (_overflow)
{
    _overflow = false;
    item = new("task queue", static () => throw new InvalidOperationException("Page task queue limit exceeded."));
}
```

- `PostLoadingTask` 在入队失败时还会调用 `TerminateRenderer("Page task queue limit exceeded.")`（`HtmlScriptHost.cs:311-316`）：

```311:316:src/ShoneHtml/HtmlScriptHost.cs
private bool PostLoadingTask(string source, Action action)
{
    if (_tasks.Post(source, action)) return true;
    if (!_page.Lifetime.IsCancellationRequested) TerminateRenderer("Page task queue limit exceeded.");
    return false;
}
```

`TerminateRenderer`（`HtmlScriptHost.cs:318-325`）在 `Renderer is not { } renderer` 时直接返回：**托管 TrustedInProcess（SiteCompare / HtmlViewer 默认）只把溢出记为 1 条脚本预算错误**（fish16/17：`ScriptBudgetExceeded=1`、`ScriptErrors=1`、页面仍继续绘制）；**在隔离渲染器/受限模式（`Renderer != null`）会 `Abort()` 终止整个子页面** → 画面直接卡死。
- 阈值推导：`100 + 1024 = 1124` 条鱼起 `volumechange` 任务数超过 1024；实测 100/1000 条无错、2000 条必现，与 `fish14/15/16` 完全吻合。

**③ 大量鱼时的绘制成本 / 其他站点侧风险**

- `DrawScene`（每 16.7ms）→ `fishBowl.Draw()`：清屏、10 张图像绘制（Mask/Bowl/BowlShine/Glow/GlowMask/Shadow 等，其中 1800×1600 大图按 990×734 缩放），再对每条鱼 `save/translate/scale/rotate/drawImage/restore`（`Fish.Draw` 每次约 6 次 Canvas 调用 + `drawImage(imgFish, 400*flutter, 0, 400,400, …)`）；诊断读到 JS 侧 `drawTime` 在 100/1000/2000 条时分别为 11.25 / 20.59 / 26.75~29.88ms，而 AwAUI 布局表面还要把 990×734 画布重放/光栅化，上千条鱼的首帧（`SetFishCount` 同步创建 1000~2000 个带 ~15 个方法的闭包对象）叠加 1900 条媒体任务与 `volumechange` 事件派发，很容易造成数秒级卡顿，用户感知为“渲染卡住”。
- `Fish.Draw` 中 `fishBowl.upperHOffsets/lowerHOffsets/upperVOffsets/lowerVOffsets` 数组长度 11/12，索引 `Math.round(10 * ...)` 在 y 或速度越界时会得到 `undefined`（`undefined * x = NaN`），造成位置/边界比较失效（鱼游出边界且 `maxX/maxY` 失效），若 Canvas 实现对非有限坐标抛错还会导致后续帧中断；此条需开发结合站点逻辑判断（非本引擎可单独确认的故障，列为待核实）。
- 「后续再次进去则正常」：本次 SiteCompare 诊断中冷启动（fish13）与切换 100/1000 条均能正常绘制（未复现“切换后卡住”）；结合上述证据，最可能的原因是首次冷启动时子页面脚本/资源时序（脚本未齐、`Performance` 未就绪或队列溢出）叠加大量鱼光栅耗时；第二次进入时图片/媒体/脚本已缓存或用户选择了默认较小数量，因而表现正常。**建议在实际 AwAUI 桌面宿主（`HtmlViewer`/`ShoneBrowser`）中按“首次冷启动 → 点开始测试 → 切 100/500/1000/2000 条”复测，并打点记录子页面 `ScriptErrors`/`HtmlScriptHost.QueueMediaTask` 是否触发溢出与 `TerminateRenderer`**。

#### 修复建议

1. **P1 不要让一次同步 JS 循环把媒体事件任务打爆队列**：
   - `HtmlMedia.Notify("volumechange")` 合并/节流：同一事件循环内多次音量变化只排 1 条 `volumechange`（置脏 + 已调度标志，回调时只派发一次），或改为微任务/按元素合并；
   - 或在 `SetFishCount` 这种“无监听器”场景短路事件派发：`page.DispatchEvent` 前检查 `Element` 是否有 `volumechange` 监听器/`onvolumechange`（无监听器就不必占队列任务）；
   - `HtmlTaskQueue.Post` 对同一 `media` 源的高频事件任务做合并；同时不要在托管模式把 `_overflow` 记为普通脚本预算错误（`_overflow` 与用户脚本错误区分开），避免 `Verdict` 被误降。
2. **P1 子帧加载健壮性**：`ChildFrame` 复制父页面的完整预算选项（`MaximumTimers` 等）；确认子页面 `onload` 与脚本加载完成顺序（`body onload` 必须等全部外部脚本执行完）；对子页面脚本加载失败单独上报/标记，避免进入“`Performance` 仍是宿主构造器 → `Initialize` 抛错 → 白屏遮罩”的死局。可选：当站点全局函数声明与宿主构造器同名时，按浏览器语义允许覆盖（本引擎在完整加载后已允许，见 fish13）。
3. **P2 性能**：对大量鱼的 `drawImage` 批处理/减少 `save/restore` 相关 Canvas 绑定开销（或 Canvas 光栅缓存）；评估 AwAUI 布局表面 Canvas 重放 990×734 每帧成本。
4. 站点侧（仅反馈，不必引擎适配）：`全屏 *` 多余星号、`SetFishCount` 中隐式全局 `i`、`Fish.Draw` 偏移数组越界风险。

---

## 6. baidu.com —— `matchMedia("(max-width: 593px)")` 恒为 true 导致热搜单列

### 6.1 现象与基线

- 反馈：百度热搜显示为从上到下列表、导致下部错乱，而 WebView 为双栏。
- 基线：`OK / dom=495 / items=213 / text=326 / resFail=11`（`MissingReference:1` + 图片 `Decode` 噪声）。

### 6.2 诊断证据

- 站点 `baidu-adaptive.js`：`SINGLE_COL_MEDIA = "(max-width: 593px)"`，`HotsearchColAdaptive.init()` 用 `matchMedia(SINGLE_COL_MEDIA)`（3 处）决定给 `#s-hotsearch-wrapper` 加 `s-hotsearch-single`。
- `baidu3.err`：

```
wrap.cls=[s-isindex-wrap s-hotsearch-wrapper s-hotsearch-wrapper-no-login s-hotsearch-wrapper-new-hot s-hotsearch-single] hasSingle=true
hasPcHomeIndex=true
hasAdaptiveExp=true
sheet4[1210] matched=true  sel=.pc-home-index.s-adaptive-exp .s-hotsearch-wrapper.s-hotsearch-single .s-hotsearch-content decl=display: flex; flex-direction: column;
```

- `baidu2.err`：

```
content style fw=nowrap fd=column display=flex class=s-hotsearch-content id=hotsearch-content-wrapper
hotsearch-item display=list-item width=752px float=none
```

- 对照服务端返回的 HTML（`baidu-engine.html`）wrapper 没有 `s-hotsearch-single`，热搜内容为两列（宽度 371px × 2）。

### 6.3 根因定位

`src/ShoneHtml/HtmlCompatibilityApis.cs:712-733 BindMatchMedia`：

```712:733:src/ShoneHtml/HtmlCompatibilityApis.cs
private void BindMatchMedia()
{
    Global("matchMedia", 1, (_, args) =>
    {
        var query = Arg(args, 0).ToJsString().Trim();
        var media = query.Length == 0 ? "not all" : query;
        var matches = query.Contains("prefers-reduced-motion", StringComparison.OrdinalIgnoreCase)
            ? HtmlStyles.MatchHostMedia(query, _page.GetLayoutMetrics(), _page.PrefersReducedMotion)
            : query.Contains("width", StringComparison.OrdinalIgnoreCase) ||
                query.Contains("display-mode: browser", StringComparison.OrdinalIgnoreCase) ||
                query.Contains("color-gamut: srgb", StringComparison.OrdinalIgnoreCase);
        ...
```

- 只有 `prefers-reduced-motion` 走真正的 `HtmlStyles.MatchHostMedia`；其余包含 `width` 的 media query **不解析阈值、不比较视口宽度，一律 `matches = true`**。视口 1280×900 下 `(max-width: 593px)` 错误地返回 true。
- 而 `HtmlStyles.MatchHostMedia`（`HtmlStyles.cs:1145-1151`）→ `MatchesMedia`（`1160-1222`）对 `@media`/`min-width`/`max-width` 的阈值解析已经正确（例如 `MatchesMediaFeature` 中 `"max-width" => _width <= boundary`）。`@media` 的 CSS 规则解析也走 `MatchHostMedia`，故站点 CSS 本身没判错，但 JS 端点 `matchMedia` 判错加上了 `s-hotsearch-single` 类。
- `s-hotsearch-single` 命中 `sheet4[1210]` 的 `display:flex; flex-direction:column;` 以及 `.hotsearch-item{float:none;width:100%;max-width:none}` → 单列纵排，卡片高度变化把下方内容整体挤乱。

### 6.4 修复建议（P0）

- `BindMatchMedia` 统一调用 `HtmlStyles.MatchHostMedia(query, _page.GetLayoutMetrics(), _page.PrefersReducedMotion)`（解析 `(min-width/max-width/min-height/max-height/width/height/orientation/pointer/hover/prefers-color-scheme/display-mode/color-gamut/…)` 的组合查询、`and`/`not`/`only`、逗号列表）；
- 为 `MediaQueryList` 增加 `change` 事件支持（缓存结果并在视口 `resize`/布局尺寸变化时比较新旧值、向已注册 listener 派发 `change`；`addListener/removeListener` 已转发到 `addEventListener("change")`，只需支持变更触发即可）；
- 附带可一起补齐：`window.screen` 当前全 0（部分站点自适应逻辑用它判断屏幕宽）、`document.fonts` 缺失在多个站点触发 `TypeError`（如 arc/sogou/fish 的诊断）。

---

## 7. sogou.com —— `-webkit-image-set` / `-moz-image-set` 背景图未绘制

### 7.1 现象与基线

- 反馈：搜索框上方的“搜狗搜索”图标没有渲染出来。
- 基线：`OK / dom=136 / items=86 / text=213 / resFail=2 (image/Decode)`。

### 7.2 诊断证据（`sogou.err`）

```
logo=LL <DIV id="logo-l" class="logo"> rect=0,0,1280,333 display=block position=relative w=1280px h=333px bgImg= …
kid0=K0 <SPAN> rect=420,193,440,140 display=inline position=absolute w=440px h=140px
  bgImg=-moz-image-set(url(//search.sogoucdn.com/websearch/pc/static/img/logo_880x280.06c74768.png) 2x,url(//search.sogoucdn.com/websearch/pc/static/img/logo_440x140.31de1d2f.png) 1x)
  bg=url(//search.sogoucdn.com/websearch/pc/static/img/logo_440x140.31de1d2f.png) 0 0 no-repeat
logoHTML=<div class="logo" id="logo-l"><span></span></div>
…
l2kid0=L2K0 <SPAN> rect=-10000,0,150,58 display=inline-block position=static w=150px h=58px
  bgImg=-webkit-image-set(url(//…logo_300x116.e497c82b.png) 2x,url(//…logo_150x58.0192f43c.png) 1x)
  bg=url(//…logo_150x58.0192f43c.png) 0 0 no-repeat
hits=0
```

- 元素尺寸 440×140 正常（`logo-l` 在视口内），无子节点文本/图片，图标完全由背景图绘制；`layout` 里无背景像素加载成功记录。

### 7.3 源码定位

1. `HtmlStyles.cs:1728-1730` 把 `background-image` 原样保存（包括 `image-set()`）：

```1728:1730:src/ShoneHtml/HtmlStyles.cs
case "background-image":
    style.BackgroundImage = inherit ? parent.BackgroundImage : keyword is "none" or "initial" or "unset" ? null : value;
    break;
```

（`background:` 简写 `1743-1761` 保留含 `url(` 或 `-gradient(` 的值；此处 longhand `background-image` 覆盖了 `bg` 里的 url，于是绘制拿到的是 `-moz-image-set(...)`/`-webkit-image-set(...)` 字符串。）

2. `HtmlAwAUILayoutSurface.Background.cs:13-33 PaintBackground` 只识别 `url(` 与渐变：

```13:33:src/ShoneHtml.AwAUI/HtmlAwAUILayoutSurface.Background.cs
private void PaintBackground(DrawingContext dc, HtmlDrawItem item, HtmlDrawItem.BackgroundPaint background, UiRect rect)
{
    if (background.Image.Length > 512_008) return;
    var layers = HtmlStyles.CssTokens(background.Image, ",");
    if (layers.Count > 16) return;
    for (var i = layers.Count - 1; i >= 0; i--)
    {
        var layer = layers[i];
        var parts = HtmlStyles.CssTokens(layer, " /\t\r\n\f");
        ...
        foreach (var token in parts)
        {
            if (token.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                PaintUrl(dc, token, parts.Count == 1 ? background : LayerStyle(layer, background), bounds);
            else if (Gradient(token, bounds, item, background.RootFont, false) is { } brush) dc.FillRect(bounds, brush);
            else continue;
            break;
        }
    }
}
```

- `CssTokens` 内部的 `FindDelimiter`（`HtmlStyles.cs:1278-1309`）会配对圆括号 `(`/`)`，只在括号深度为 0 时按分隔符切分：
  - `CssTokens(background.Image, ",")` 对 `-moz-image-set(url(...) 2x,url(...) 1x)` 不会把内层逗号切开，得到**单一 layer**（整段 `image-set(...)`）；
  - `CssTokens(layer, " /\t\r\n\f")` 同样因为空格都在 `image-set(...)` 括号内而不切分，得到**单一 token** `-moz-image-set(url(...) 2x,url(...) 1x)`；
  - 该 token 既不 `StartsWith("url(")` 也不能被 `Gradient(...)` 识别 → `continue`，内层两个 `url(...)` 从未被取出，也就没有任何候选图被解析/请求/绘制；`-webkit-image-set(...)`（`#logo-s`）同理。
- 结论：`HtmlStyles` 未规范化 `image-set()`，`PaintBackground`/`PaintUrl` 也不支持 `image-set()`，导致 2x/1x 候选图完全未加载/未绘制（`sogou.err` 中该 span 的 `BackgroundPaint.Image` 即 longhand 的 `image-set(...)` 字符串）。

### 7.4 修复建议（P1）

- 在 `HtmlStyles` 解析或 `PaintBackground` 绘制阶段支持 `image-set()` / `-webkit-image-set()` / `-moz-image-set()`：
  - 解析 `image-set( [ <image> [ <resolution> || type(<mime>) ]? ]# )`，按当前设备像素比（可在 `_page`/`DrawItem` 中暴露，至少默认 1x）选择第一个 `url()` 候选（或最接近 ≥ DPR 的候选），把选中的 `url(...)` 与整层 `BackgroundSize/Position/Repeat` 一起交给 `PaintUrl`；
  - `PaintUrl` 兼容引号/空格以及 `url(...)` 内嵌右括号的情况，避免坏 URL。
- 也可在 `HtmlStyles` 的 `background-image` 赋值时把 `image-set(...)` 解析成单张/多张候选，统一由绘制层按 DPR 选择，`getComputedStyle` 保留原值以贴近浏览器。

---

## 8. cn.bing.com —— Rewards 文字竖排/溢出的 flex 固有宽度与 `min-width:auto` 问题

### 8.1 现象与基线

- 反馈：Rewards 文字渲染有问题（实际为 “Rewards” 每字符一行竖向溢出、顶部被裁切）。
- 基线：`OK / dom=489 / items=468 / text=803 / resFail=4 / deferred=1`。

### 8.2 诊断证据

- `bing.err` / `bing2.err` / `bing4.err`：

```
#idCont     <DIV> rect=1137,10,119,47   display=flex width=119px height=47px pos=relative
  #id_h     <DIV> rect=1137,-5.5,119,78 display=flex width=119px height=78px pos=relative
    A#id_l  rect=1137,-5.5,18.6,78      display=flex width=6.563px height=78px
    A#id_rh_w rect=1155.6,11.5,27.3,44  display=flex width=27.271px height=44px
      #rh_rwm.hp.medallion rect=1161.6,13.5,17.6,56 display=inline-block width=15.271px pos=relative
        DIV.b_clickarea rect=1161.6,13.5,15.3,42 display=flex width=7.271px
          SPAN.points-container rect=1165.6,-102,8,273 display=inline-block
               computed: width=0px flexShrink=1 padding=0 4px textAlign=right text="Rewards"
```

- `bing7.err`：

```
#hdr children: #id_container display=flex justify-content=space-between
  #id_container (block) 119×45 ← #identity_wrapper (block) ← #hdr (display=flex; justify-content:space-between)
#idCont display=flex 119×47; #id_h flex 119×78; #id_l 6.563×78; #id_rh_w 27.27×44; #id_sc 4.58×39; #id_qrcode 4.58×39
```

- `bing8.err`：`#rh_rwm.hp .points-container` 等多条 `points-container` 规则存在（`display:inline-block; text-align:right`），`points-container` 计算 `width=0px`、`flex-shrink:1`。

### 8.3 根因定位

1. **探测阶段跳过嵌套 flex 容器**：`HtmlLayout.cs:954-967`：

```954:967:src/ShoneHtml.Layout/HtmlLayout.cs
var table = element.LocalName == "table" && style.Display == HtmlDisplay.Block && _specialDepth < 12;
if ((table || IsContainer(style.Display)) && _specialDepth < 96 && (!_probing || _flexHeightProbe && _intrinsicDepth == 0))
{
    _specialDepth++;
    try
    {
        if (table) frame = LayoutTable(element, style, content, frame);
        else if (style.Display is HtmlDisplay.Flex or HtmlDisplay.InlineFlex) LayoutFlex(element, style, content);
        else LayoutGrid(element, style, content);
    }
    finally { _specialDepth--; }
    Leave(frame);
    return false;
}
```

`#hdr` 是 flex 容器，布局时对子项 `#id_container`（`display:block`，非 flex/grid 容器）调用 `IntrinsicItemWidth` → `ProbeIntrinsicWidth`（`HtmlLayout.Grid.cs:24-65`）：

```24:59:src/ShoneHtml.Layout/HtmlLayout.Grid.cs
private double ProbeIntrinsicWidth(LayoutChild child, double reference, bool minimum)
{
    var style = child.Style;
    var inset = Insets(style, reference, false);
    if (ContentSize(style.Width, …) is { } fixedWidth) return …;
    if (_intrinsicDepth >= 48) return EstimateWidth(child.Element, style, reference);
    var saved = (_probing, _maxContentProbe, _minContentProbe);
    _intrinsicDepth++;
    (_probing, _maxContentProbe, _minContentProbe) = (true, !minimum, minimum);
    try
    {
        if (IsContainer(style.Display) && child.Text is null && GetReplacement(...) is null)
        {
            // 容器：按自身 axis/gap 计算子项固有宽度
            ...
            return inset + Limit(width, …);
        }
        var available = minimum ? 0 : reference;
        var parent = new Flow(this, new Plane(), 0, 0, available, null, style, _fixed);
        return RenderItem(child, parent, null, null).Width;
    }
    finally { … }
}
```

`#id_container` 是 `block`（不是 `IsContainer`），走第 58 行 `RenderItem(child, parent, null, null)`；此时 `_probing=true` 且 `_intrinsicDepth=1`（不是 0），第 955 行条件 `(!_probing || _flexHeightProbe && _intrinsicDepth == 0)` 为 false → **子项里的嵌套 flex 容器 `#idCont`/`#id_h`/`#id_rh_w`/`.b_clickarea` 全部不走 `LayoutFlex`，按普通块流估算**，其宽度来自 `Leave` 的 `_probing` 分支（`HtmlLayout.cs:1002-1005`）：

```1002:1005:src/ShoneHtml.Layout/HtmlLayout.cs
var width = (frame.IsAtomic || frame.Floating || _probing) && frame.ShrinkWidth
    ? Math.Min(_maxContentProbe || _minContentProbe || _probing && !CanWrap(style.WhiteSpace) ? double.PositiveInfinity : frame.Box.Width,
        Limit(content.MaxUsedWidth, style.MinWidth, style.MaxWidth, flow.Width, font, style.BorderBox, frame.Insets.Horizontal) + frame.Insets.Horizontal) : frame.Box.Width;
```

- `#id_container` 探测出固有宽约 119px（`#idCont` 等 flex 容器在探测中未按各 flex 兄弟累加，`#id_l`/`#id_rh_w`/`#id_sc`/`#id_qrcode` 的固有宽度未被正确合计/含文本），真实布局时父 flex `#hdr`（`justify-content:space-between`）把 `#id_container` 定为 119px。

2. **`FlexSizes` 缺少 flex item 的 `min-width:auto`（min-content 自动最小宽度）下限**：`HtmlLayout.cs:1734-1762`：

```1734:1762:src/ShoneHtml.Layout/HtmlLayout.cs
private void FlexSizes(List<LayoutChild> line, double remaining, bool column, Flow content)
{
    var grow = remaining > 0;
    foreach (var child in line) child.Weight = grow ? child.Style.FlexGrow : child.Style.FlexShrink * child.Main;
    for (var pass = 0; pass < 16 && Math.Abs(remaining) > 0.001; pass++)
    {
        var total = line.Sum(static child => child.Weight);
        if (total <= 0) break;
        var divisor = grow ? Math.Max(1, total) : total;
        ...
        var delta = remaining * child.Weight / divisor;
        var proposed = child.Main + delta;
        var actual = inset + Limit(proposed - inset, column ? item.MinHeight : item.MinWidth,
            column ? item.MaxHeight : item.MaxWidth, column ? content.ExplicitHeight : content.Width, item.Text.FontSize, item.BorderBox, inset);
        ...
    }
}
```

- `Maximum` 只取显式 `MinWidth/MaxWidth`，没有 `min-width:auto` 规则（若 item 未设显式 width/min-width 且 `overflow:visible`，最小宽度应为 min-content 尺寸；文本 min-content 为最长不可断词宽度 ≈“Rewards”宽度）。于是 `FlexSizes` 按 `flex-shrink:1` 等比压缩 `#id_l`、`#id_rh_w`、`#id_sc`、`#id_qrcode` 及内部的 `.points-container`，直至 `span.points-container` 的可用宽为 0px。
- 结果：`span.points-container`（`display:inline-block`，内含文本 “Rewards”）宽度 0px、`white-space` 默认 normal，每字换行 → 宽度约 8px、高度 273px、`top=-102`（向上溢出并被 `#rh_rwm`/`#id_rh_w` 裁剪），视觉上 “Rewards” 文字残缺/竖排。

### 8.4 修复建议（P1）

1. **`ProbeIntrinsicWidth` 中嵌套容器也要按 flex/grid 规则测量**：当 `_probing` 为 true 时，第 955 行不应跳过 `IsContainer(display)` 元素，或 `ProbeIntrinsicWidth` 对非容器子树也同样递归按子项布局（容器按 `Children + IntrinsicItemWidth + gap` 累加，已有 37-54 行可复用；对 `_intrinsicDepth > 0` 的子 flex/grid 也允许 `LayoutFlex/LayoutGrid` 的测量路径，不要用 `Leave` 的 `_probing` 宽度近似替代）。
2. **`FlexSizes` 加入 `min-width:auto` 下限**：对非绝对定位、`overflow` 为 visible、未显式设 `width`/`min-width` 的 flex 子项，最小宽度 = `min(content-based minimum size)`（文本为 min-content 宽度，替换元素为固有宽；列方向为 min-height），`Limit` 时作为下界；有显式 `min-width:0` 才允许压到 0。这样即使父级给的可用宽偏小，`.points-container` 也不会被压成 0 宽，“Rewards” 保持横向显示。
3. 回归：将 Bing 顶栏 `#hdr/#id_container/#idCont/#id_h/#rh_rwm/.points-container` 结构与样式做布局回归用例。

---

## 9. qq.com —— `Plane.PaintOrder` 把 positioned（z-index:auto）背景排到最后，盖住横排导航文字

### 9.1 现象与基线

- 反馈：横排超链接（频道栏 `要闻/科技/财经…`）没有渲染出来。
- 基线：`OK / dom=2071 / items=2167 / text=5550 / img=105/107 / resFail=7`。

### 9.2 诊断证据

- `qq.err` / `qq2.err`：`A.nav-link` rect `36,259,36×20`，`display=inline-block pos=relative color=rgb(255,255,255)`，文本为“要闻/科技/财经…”；`.channel-header` rect `0,243,1512×52 display=block bgColor=rgba(0,0,0,0)`。
- `qq4.err`：

```
topHeader=rect=0,153,1512,90 bgImg=url(https://inews.gtimg.com/newsapp_bt/0/15823085680/0) cls=top-header-wrap
qqhome-channel-header=rect=0,243,1512,52
BG: <DIV> cls=top-header text-white rect=0,153,1512,142 bgImg=url(https://mat1.gtimg.com/qqcdn/tupload/1795004613878.png) bgSize=cover bgPos=50% 0%
```

- `qq6.err`（`DIAG_TOPLAYOUT`，按最终绘制顺序列出）：
  - `ITEM[10] DIV.channel-header bounds=0,242.96,1512×52 bg=transparent`
  - `ITEM[14] A.nav-link nav-hover bounds=36,258.96,36×20`
  - `ITEM[15] A.nav-link nav-hover bounds=36,259.96,36×18 text='要闻'`
  - …（共 1843 个绘制项后）…
  - `ITEM[1843] DIV.top-header text-white bounds=0,152.96,1512×142 bg=BackgroundPaint{Image=url(https://mat1.gtimg.com/qqcdn/tupload/1795004613878.png), Size=cover, Position=top, Repeat=no-repeat}`
- 即 `.top-header`（背景图，`position:relative; z-index:auto`，CSS `.top-header{position:relative; height:142px; padding:0 40px 52px}`）的背景绘制项排在 `A.nav-link` 白色文字之后，将其完整覆盖。

### 9.3 根因定位

`src/ShoneHtml.Layout/HtmlLayout.cs:2039-2062`：

```2039:2062:src/ShoneHtml.Layout/HtmlLayout.cs
private int _order;
private (int ZIndex, int Phase, int Order) PaintOrder(PaintEntry entry)
{
    if (entry.Nested is { Positioned: true } child) return (entry.ZIndex, 3, child._order);
    // Float controls paint above later in-flow block backgrounds, but below
    // inline content. Hit testing consumes this same order in reverse.
    if (!_hasFloats) return (entry.ZIndex, 0, 0);
    if (entry.Nested is { Floating: true }) return (entry.ZIndex, 1, 0);
    var inline = entry.InlineBox || entry.Item.Text is not null || entry.Nested is { AtomicInline: true };
    return (entry.ZIndex, inline ? 2 : 0, 0);
}

internal void AddNested(Plane nested, int zIndex = 0, InlinePaint? inline = null, int? order = null)
{
    nested.Parent = this;
    nested._order = order is { } index ? index * 2 : Items.Count * 2 + 1;
    nested.StackLevel = zIndex;
    // Sticky and relative boxes at z-index:auto share the positioned phase.
    // Keep tree order within that phase instead of promoting sticky backgrounds.
    if (Items.Count == 0 && nested.Positioned) Positioned = true;
    Items.Add(new(default, nested, zIndex, inline));
    _hasFloats |= nested.Floating;
    _sort |= zIndex != 0 || nested.Positioned || nested.Floating;
}
```

- `PaintOrder` 把所有 `Positioned: true` 的嵌套 plane 无条件放进 phase 3（位于所有 inline/非 positioned 项之后），且 phase 3 内只按 `child._order` 排序；`.top-header` 是祖先但自身 `position:relative; z-index:auto`（不建立 stacking context，CSS 中也没有 z-index），它的背景应在其所属定位层按树序先画（祖先背景先于后代内容），而 `A.nav-link` 的白色文字若不处于同一嵌套 plane 序列（如被放在 phase 0 的根 plane），就会被 phase 3 的 `.top-header` 背景整体盖住。
- 另外 `if (!_hasFloats) return (entry.ZIndex, 0, 0);` 导致没有 float 的页面中，非 positioned 的 block/inline 绘制项全部同 phase、同 order=0，依赖插入顺序；positioned 项又被统一抬到 phase 3，使“定位元素与普通流内容按树序交错”的语义完全丢失。
- 真正浏览器中 `.top-header` 虽为 `position:relative` 且 `z-index:auto`，但 `.channel-header` 是其**内部子元素**（不是后续兄弟，`.top-header` 的 142px 高 + 52px 下内边距正好容纳底部 52px 的频道栏），祖先 `.top-header` 的背景位于其自身 stacking 上下文/定位层之下，不会覆盖后代 `.channel-header` 中的 `.nav-link` 文字；引擎把祖先背景与其后代文字拆到不同 plane 后，phase 3 把祖先背景整体提到最后。

### 9.4 修复建议（P1）

- 修正 `Plane.PaintOrder`（以及消费同一顺序的 hit-testing）：
  - 对 `Positioned` 且 `ZIndex == 0` 的嵌套 plane，遵循 CSS 2.1 Appendix E：**在同一 stacking context 内，positioned（z-index:auto/0）项按树序与 inline 内容处于同一层级阶段（step 8）**，不要无条件提升到所有 inline 之上；祖先的自身背景/边框应先于其内部所有内容绘制（可将元素的自身背景/边框放在其嵌套 plane 内容之前，而不是整个 plane 最后）；
  - 只有 `entry.ZIndex != 0`（z-index 正/负）才建立独立层叠层并按 z-index 排序；`z-index:auto` 的 relative/sticky 不应与 `z-index:0` 新 stacking context 等同处理（或至少按 `_order` 与 inline 内容树序交错）；
  - 保留 `_hasFloats` 优化时仍需区分 block/inline 并用 `_order` 稳定排序；保证 `PaintItems` 与命中测试（`PaintItems` 逆序）一致。
- 回归用例：QQ 顶栏 `.top-header > .channel-header > .nav-list > .nav-link` 白色文字必须显示在 `.top-header` 背景图之上；同时验证 sticky/relative 与普通文字交错的常见站点头部。

---

## 10. 引擎能力缺口/缺陷汇总

| 模块 | 位置 | 问题 | 影响站点 | 优先级 |
|---|---|---|---|---|
| CSS 解析（Nesting） | `HtmlStyles.StartingStyle.cs:28-59 ReadStyleBlock`、`HtmlStyles.cs:1105-1141 ReadRules` | 仅支持 `&`/`@media`/`@starting-style` 嵌套；类型选择器/类嵌套/嵌套 `@supports`/`@container` 全丢弃；顶层不处理 `@container` | uiarc（125 条规则丢失），所有 Next.js/原生嵌套站点 | **P0** |
| CSS 解析（`image-set`） | `HtmlStyles.cs:1728-1730`、`HtmlAwAUILayoutSurface.Background.cs:13-33,57-130` | 不支持 `-webkit/-moz-image-set()`，整段 `image-set(...)` 作为单个非 `url(` token 被跳过 | sogou（logo），其他用 `image-set` 的站点 | P1 |
| `@font-face`/图标字体 | 无实现（仅 `HtmlCompatibilityApis.cs:255` 名单、`HtmlWebComponents.cs:254` SVG 名单）；`HtmlStyles.cs:1934-1936`/`1235-1257` 解码 `content`；`HtmlLayout.cs:590-608,915`、`HtmlAwAUILayoutSurface.cs:539-591` | CSS `content` 的 PUA 字符无字体可渲染；`document.fonts` 缺失 | fishbowl（layui-icon/FontAwesome 图标）、其他 iconfont 站点 | **P1** |
| `matchMedia` | `HtmlCompatibilityApis.cs:712-733` | 含 `width` 的 query 恒 `true`，不解析阈值 | baidu（热搜单列）；所有靠 JS 自适应布局的站点 | **P0**（一行修复） |
| 布局探测/flex | `HtmlLayout.cs:954-967`、`HtmlLayout.Grid.cs:24-65` | `_probing` 时嵌套 flex/grid 容器不走 `LayoutFlex/LayoutGrid`，`ProbeIntrinsicWidth` 用 `Leave` 近似宽度 | bing-cn（Rewards），固定宽度 header 的 flex 站点 | P1 |
| flex 尺寸 | `HtmlLayout.cs:1734-1762 FlexSizes` | 缺 flex item `min-width:auto`（min-content 下限） | bing-cn（points-container 0px） | P1 |
| 绘制顺序 | `HtmlLayout.cs:2039-2062 Plane.PaintOrder` | positioned（z-index:auto）嵌套 plane 一律 phase 3，覆盖 inline/文本；`_hasFloats=false` 时全部 phase 0 丢树序 | qq（nav 白字被 top-header 背景盖住） | P1 |
| 脚本加载 | `HtmlScriptLoading.cs:290-295,447-476` | `data:` 分支未区分 `script.Module`，`ReadDataScript` 拒绝 `script.Module`；classic 评估也不适用于 module | html5test（`Invalid script URL.`） | P1 |
| 媒体事件任务 | `HtmlMedia.cs:190-197,340-357`；`HtmlCompatibilityApis.cs:496`；`HtmlTaskQueue.cs:9-11,26-41`；`HtmlScriptHost.cs:311-325` | 每次 `volume` set 同步投递一条 `volumechange` 任务，单 turn >1024 次即溢出队列；托管模式记脚本预算错误，隔离模式终止页面 | fishbowl 2000 鱼（`Page task queue limit exceeded`）；任何批量设 media volume 的站点 | **P1** |
| 子帧预算/健壮性 | `HtmlAwAUILayoutSurface.Frames.cs:48-76` | 子帧仅复制部分预算选项；子帧 `onload`/脚本时序与宿主 `Performance` 构造器冲突时白屏遮罩无法退出 | fishbowl 子帧 | P1/P2 |
| Web API 缺失 | `HtmlCompatibilityApis.cs` | `window.screen` 全 0、`document.fonts` 缺失（`TypeError`）、`ResizeObserver` 降级 | sogou/arc/fishbowl 等（诊断中出现 `document.fonts` 相关 TypeError） | P2 |
| 外部网络 | `HtmlResources.cs:14-30` | jsDelivr 在本机被 TLS RST；引擎默认 `SocketsHttpHandler` 走系统代理/直连均 RST | ebtool（3 CSS + 4 JS 全部失败） | 非引擎问题，网络环境复测 |

---

## 11. 修复优先级建议

1. **P0：`matchMedia` 真正解析 media query**（`HtmlCompatibilityApis.cs:712-733` 直接复用 `HtmlStyles.MatchHostMedia` 并触发 `change`）。收益最高、改动最小，立刻修复百度热搜单列。
2. **P0：CSS Nesting + `@container` 支持**（`HtmlStyles.ReadStyleBlock/ReadRules`）。修复 uiarc.dev 版面错乱及同类现代前端站点。
3. **P1：`@font-face` 字体加载 + 图标字体绘制**（含 `document.fonts` 最小实现、`content` 伪元素字体回退），解决 fishbowl 工具栏及大量 iconfont 站点。
4. **P1：`image-set()` 背景图支持**（sogou logo）。
5. **P1：布局两处修正**：`_probing` 下嵌套容器固有宽度、`FlexSizes` 的 `min-width:auto` 下限（bing Rewards；建议同时加布局回归用例）。
6. **P1：`Plane.PaintOrder` 按树序/层叠上下文重写**（qq 导航文字；注意与命中测试一致）。
7. **P1：`data:` module 脚本支持**（html5test；与上一轮 classic `data:` 一并测试）。
8. **P1：媒体事件任务合并/限流**（`HtmlMedia.Notify` 合并 `volumechange` + 无监听器短路 + `_overflow` 与用户脚本预算错误分离），并补齐 `ChildFrame` 预算复制；解决 fishbowl 大数量鱼溢出与被误判；使用真实 AwAUI 宿主复测首次进入/切换鱼数量流程。
9. **不修改项**：ebtool 的 jsDelivr TLS RST 属外部网络/链路（`curl` exit 35 可复现），不建议降低 TLS 校验；`全屏 *` 的星号为站点模板问题；`ResizeObserver`/DNS `adxrp.admamax.com` 等零散噪声按站点侧处理。

---

## 12. 验证与工作区状态

- 本轮诊断期间对 `tools/ShoneHtml.SiteCompare/Program.cs` 的临时改动（`DIAG_FILE/DIAG_JS`、`DIAG_EXTRA/DIAG_TOPLAYOUT/DIAG_RECT`、`DIAG_PRE/DIAG_PRE_DELAY_MS`、`DIAG_CHILD_FILE/DIAG_CHILD_ACTION/DIAG_CHILD_DELAY_MS`、`FailureSamples` 带地址输出）在报告完成后已 `git checkout` 还原，并重新 `dotnet build tools/ShoneHtml.SiteCompare/ShoneHtml.SiteCompare.csproj -c Release` 验证 0 error。
- 保留产物：`tools/ShoneHtml.SiteCompare/results-focus-r4-2026-12-22.json`（8 站基线）与本报告。
- 说明：`qq`/`arc` 在重复 `once` 运行中判定会在 `OK` 与 `RESOURCE-LIMITED` 间浮动（图片像素/资源预算随网络时序变化），不影响本文定位的布局/绘制/脚本根因。

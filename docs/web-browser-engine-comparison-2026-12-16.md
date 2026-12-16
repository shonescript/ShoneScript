# WebBrowser 双引擎站点实测对比报告（2026-12-16）

被测对象：`samples/ShoneHtml.AwAUI.Demo`（Demo 即 `ShoneBrowser`）
对比引擎：**WebView 系统引擎**（AwAUI.WebView.Win32 → WebView2 / Edge Chromium 159.0.4402.55） vs **轻量引擎**（ShoneHtml 自绘管线，脚本引擎可选 ClearScriptV8 / ShoneJs）
站点范围：32 个国内常用站点（搜索 / 门户 / 政务 / 电商 / 生活 / 地图 / 出行 / 社区 / 视频 / 资讯 / 技术 / 云服务）

---

## 0. 结论摘要

| 维度 | 系统 WebView 引擎 | 轻量引擎 + ClearScriptV8 | 轻量引擎 + ShoneJs |
|---|---|---|---|
| 站点可打开率（拿到真实页面文档） | **32 / 32**（2–4 秒出标题） | 32 / 32 拿到 HTML；**29 / 32 有渲染产出** | 32 / 32 拿到 HTML；**27 / 32 有渲染产出** |
| 站点级结论分布 | 32 全部正常 | OK 5、PARTIAL 21、BROKEN 3、EMPTY 3 | OK 0、PARTIAL 26、BROKEN 4、EMPTY 2（含头条空壳） |
| 页面脚本错误总数 | —（Chromium 内部） | **89** | **329** |
| 平均单站耗时（导航+3s 稳定期） | 2–4 s | 6.2 s | 7.6 s |
| HTML 解析 | Chromium Blink | AngleSharp（节点上限 20000 / 深度 96） | 同左 |
| CSS 解析 | Blink | 自研 CSS 解析 + 布局引擎（本次共解析 308 个样式表 / 11.17 M 字符） | 同左（**与 JS 引擎无关**） |
| SVG | 完整（内联 + 外部 + 滤镜/动画） | 仅 `<img src="*.svg">` 光栅化；**内联 `<svg>` 不绘制矢量内容** | 同左 |
| Canvas 2D | 完整 | 完整（fillRect / Path2D / 渐变 / putImageData / toDataURL / measureText / drawImage） | 完整（同上，逐像素结果与 V8 一致） |
| WebGL | 支持 | **不支持** | **不支持** |
| 能力探针（79 项） | — | **72 / 79 通过** | **64 / 79 通过** |

一句话结论：**系统 WebView 引擎在 32 个站点上全部正常**；**轻量引擎的 HTML/CSS/Canvas 实现已能“画出”多数中文站点的首屏静态内容，但内联 SVG、CSR 空壳站、`document.write`、资源预算、UA 标识这几处缺口会让一批站点不可用**；ShoneJs 与 V8 的差距集中在 JS 运行时能力（解构、Symbol/Intl、生成器、执行步数上限），HTML/CSS/SVG/Canvas 表现两者完全一致。

> **本文档为修复前基线。修复后复测结果见第 11–13 节（含逐站对照、新回归问题与后续建议）。**

---

## 1. 测试方法与口径

轻量引擎测量的代码路径与 Demo 完全一致：

```csharp
// 与 samples/ShoneHtml.AwAUI.Demo/WebBrowser.cs 相同
var browser = new HtmlBrowser(new HtmlBrowserOptions {
    ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
    AllowTrustedCrossOriginRequests = true,
    ScriptOptions = new HtmlPageOptions { ScriptEngine = engine },   // ClearScriptV8 | ShoneJs
    GetLayoutMetrics = () => new HtmlLayoutMetrics(1280, 900)
}, pumpContext);

var view = new HtmlBrowserView(browser) { UseLayoutSurface = true, EnableSameOriginFrames = true };
root.Mount(view);            // 无头 AwAUI UIRoot + RenderPipeline(TestTextEngine)，视口 1280×900
await browser.NavigateAsync(url);
// 稳定期 3 秒：每 16ms 执行 page.PumpTasks() + root.RunFrame()，结束后再补 3 帧
```

取数口径：

- **布局项 / 文字字符**：`HtmlAwAUILayoutSurface.LastLayout.Items`（绘制项数量、文本项字符数），直接反映“能不能画出东西”；
- **JS 错误**：`HtmlPageOptions.OnScriptError` 计数；
- **资源失败**：`HtmlPage.ResourceFailures`（按 `Kind/Category` 分组）；
- **SVG**：内联 `<svg>` 元素数 / 其中获得布局盒子的数量；`<img>` 引用 svg 的解码成功数；
- **Canvas**：`HtmlPage.GetCanvasSnapshot()` 逐像素统计 alpha>0 的像素，判断 2D 绘制是否真的落到了位图上。

系统引擎测量方式：用 Demo 新增的命令行参数逐个启动真实窗口，通过 UIA 读取宿主 WebView 的 `Document` 元素（标题 + URL）确认页面真实加载。

```powershell
# 系统引擎
ShoneHtml.AwAUI.Demo.exe --url https://www.baidu.com/ --system
# 轻量引擎
ShoneHtml.AwAUI.Demo.exe --url https://www.baidu.com/ --engine v8     # 或 --engine shone
```

---

## 2. 站点清单（32）

| 分类 | 站点 |
|---|---|
| 搜索 | 百度、搜狗、必应中国 |
| 门户 | 腾讯网、新浪、网易、搜狐、凤凰网 |
| 政务 | 中国政府网 |
| 电商 | 淘宝、京东、天猫、拼多多 |
| 生活 / 旅行 | 美团、大众点评、携程 |
| 地图 / 出行 | 高德地图、中国铁路 12306 |
| 社区 / 社交 | 知乎、微博、豆瓣、小红书 |
| 视频 | 哔哩哔哩、爱奇艺、优酷、快手 |
| 资讯 | 今日头条 |
| 技术 / 云 | CSDN、掘金、博客园、Gitee、阿里云 |

---

## 3. 系统 WebView 引擎（WebView2）结果：32/32 正常

| 站点 | 最终 URL | 文档标题 | 耗时 |
|---|---|---|---|
| 百度 | `https://www.baidu.com/` | 百度一下，你就知道 | 2 s |
| 搜狗 | `https://www.sogou.com/` | 搜狗搜索引擎 - 上网从搜狗开始 | 2 s |
| 必应中国 | `https://cn.bing.com/` | 搜索 - Microsoft 必应 | 2 s |
| 腾讯网 | `https://www.qq.com/` | 腾讯网 | 2 s |
| 新浪 | `https://www.sina.com.cn/` | 新浪网 | 2 s |
| 网易 | `https://www.163.com/` | 网易 | 3 s |
| 搜狐 | `https://www.sohu.com/` | 搜狐 | 2 s |
| 凤凰网 | `https://www.ifeng.com/` | 凤凰网 | 4 s |
| 中国政府网 | `https://www.gov.cn/` | 中国政府网_中央人民政府门户网站 | 3 s |
| 淘宝 | `https://www.taobao.com/` | 淘宝 | 2 s |
| 京东 | `https://www.jd.com/` | 京东(JD.COM)-正品低价、品质保障、配送及时、轻松购物！ | 2 s |
| 天猫 | `https://www.tmall.com/` | 天猫Tmall.com - 买正品上天猫就购了 | 2 s |
| 拼多多 | `https://www.pinduoduo.com/` | 拼多多 新电商开创者 | 3 s |
| 美团 | `https://www.meituan.com/` | 美团 - 帮大家吃得更好，生活更好 | 3 s |
| 大众点评 | `https://www.dianping.com/` | **（空标题，CSR 应用壳）** | 2 s |
| 携程 | `https://www.ctrip.com/` | 携程旅行网:酒店预订,机票预订查询,旅游度假,商旅管理 | 3 s |
| 高德地图 | `https://www.amap.com/ssr/search`（重定向） | 高德地图官网 - 在线地图查询_路线规划_实时路况与导航 | 3 s |
| 12306 | `https://www.12306.cn/index/`（重定向） | 中国铁路12306网站 | 3 s |
| 知乎 | `https://www.zhihu.com/signin?next=%2F`（重定向） | 知乎 - 有问题，就会有答案 | 2 s |
| 微博 | `https://passport.weibo.com/visitor/visitor?...`（重定向） | Sina Visitor System | 2 s |
| 豆瓣 | `https://www.douban.com/` | 豆瓣 | 2 s |
| 小红书 | `https://www.xiaohongshu.com/explore`（重定向） | 小红书 - 你的生活兴趣社区 | 2 s |
| 哔哩哔哩 | `https://www.bilibili.com/` | 哔哩哔哩 (゜-゜)つロ 干杯~-bilibili | 3 s |
| 爱奇艺 | `https://www.iqiyi.com/` | 爱奇艺 iQIYI-热门独播剧集在线观看 | 2 s |
| 优酷 | `https://www.youku.com/ku/webhome`（重定向） | 优酷-热门独播剧集综艺电影在线观看-为好内容全力以赴 | 3 s |
| 快手 | `https://www.kuaishou.com/new-reco`（重定向） | 精彩推荐 | 3 s |
| 今日头条 | `https://www.toutiao.com/` | 今日头条 | 2 s |
| CSDN | `https://www.csdn.net/` | CSDN_专业开发者社区 | 2 s |
| 掘金 | `https://juejin.cn/` | 稀土掘金 | 2 s |
| 博客园 | `https://www.cnblogs.com/` | 博客园 - 开发者的网上家园 | 2 s |
| Gitee | `https://gitee.com/` | Gitee - 基于 Git 的代码托管与研发协作平台 | 2 s |
| 阿里云 | `https://www.aliyun.com/` | 阿里云-计算，为了无法计算的价值 | 3 s |

结论：系统引擎层（AwAUI WebView Win32 宿主 + WebView2 运行时）**没有发现功能性缺陷**，重定向、Cookie、反爬 JS 跳转（知乎登录页、微博 Visitor、小红书 /explore、优酷 /ku/webhome、快手 /new-reco）都能跟着走完。

---

## 4. 轻量引擎全量结果（同一份 HTML，两个 JS 引擎）

> “布局项/文字”= 绘制项数量 / 文本字符数；“JS 错误”= 页面脚本报错次数。
> OK：无脚本报错且渲染产出正常；PARTIAL：能画出内容但与真实页面差距大或有脚本报错；BROKEN：布局项为 0（空壳）；EMPTY：服务端返回的不是页面。

| 站点 | V8 结论 | V8 布局项/文字 | V8 JS错误 | ShoneJs 结论 | ShoneJs 布局项/文字 | ShoneJs JS错误 |
|---|---|---|---|---|---|---|
| 百度 | **OK** | 175/527 | 0 | PARTIAL | 175/527 | 19 |
| 搜狗 | PARTIAL | 88/211 | 3 | PARTIAL | 88/211 | 8 |
| 必应中国 | **OK** | 41/19 | 0 | PARTIAL | 41/19 | 7 |
| 腾讯网 | PARTIAL | 1060/1118 | 3 | PARTIAL | 1059/1118 | 5 |
| 新浪 | PARTIAL | 1944/8376 | 4 | PARTIAL | 1948/8376 | 43 |
| 网易 | PARTIAL | 1635/7828 | 5 | PARTIAL | 1626/7818 | 14 |
| 搜狐 | PARTIAL | 499/1442 | 5 | PARTIAL | 499/1442 | 10 |
| 凤凰网 | PARTIAL | 1258/6721 | 3 | PARTIAL | 1258/6721 | 10 |
| 中国政府网 | PARTIAL | 507/1192 | 4 | PARTIAL | 401/1155 | 18 |
| 淘宝 | PARTIAL | 280/564 | 4 | PARTIAL | 212/508 | 12 |
| 京东 | PARTIAL | 254/647 | 6 | PARTIAL | 253/607 | 23 |
| 天猫 | PARTIAL | 273/642 | 4 | PARTIAL | 215/594 | 12 |
| 拼多多 | PARTIAL | 177/468 | 1 | PARTIAL | 177/468 | 1 |
| 美团 | PARTIAL | 289/903 | 1 | PARTIAL | 289/903 | 2 |
| 大众点评 | **BROKEN** | 0/0 | 1 | **BROKEN** | 0/0 | 2 |
| 携程 | PARTIAL | 14/11 | 1 | PARTIAL | 14/11 | 6 |
| 高德地图 | PARTIAL | 14/0 | 2 | PARTIAL | 14/0 | 12 |
| 12306 | **OK** | 397/486 | 0 | PARTIAL | 397/486 | 4 |
| 知乎 | PARTIAL | 111/447 | 10 | PARTIAL | 109/447 | 12 |
| 微博 | EMPTY | 2/0 | 0 | EMPTY | 1/0 | 3 |
| 豆瓣 | PARTIAL | 1407/3649 | 1 | PARTIAL | 1418/3683 | 12 |
| 小红书 | **BROKEN** | 0/0 | 1 | **BROKEN** | 0/0 | 10 |
| 哔哩哔哩 | PARTIAL | 1186/1264 | 13 | **BROKEN** | 0/0 | 9 |
| 爱奇艺 | **BROKEN** | 0/0 | 1 | **BROKEN** | 0/0 | 4 |
| 优酷 | PARTIAL | 1507/1656 | 3 | PARTIAL | 1507/1662 | 9 |
| 快手 | EMPTY | 4/63 | 0 | EMPTY | 4/63 | 0 |
| 今日头条 | PARTIAL | 518/1212 | 5 | EMPTY | 3/21 | 5 |
| CSDN | PARTIAL | 1458/6718 | 3 | PARTIAL | 1400/6480 | 10 |
| 掘金 | PARTIAL | 190/190 | 4 | PARTIAL | 190/190 | 6 |
| 博客园 | **OK** | 1030/5813 | 0 | PARTIAL | 765/4576 | 4 |
| Gitee | **OK** | 1536/3553 | 0 | PARTIAL | 1536/3553 | 27 |
| 阿里云 | PARTIAL | 1372/3426 | 1 | PARTIAL | 1372/3426 | 10 |

### 4.1 V8 与 ShoneJs 的直接差异（同一站点对比）

| 站点 | 现象 | 差异原因 |
|---|---|---|
| 哔哩哔哩 | V8 1186 项正常渲染；ShoneJs **空壳**（DOM 41 节点、0 项） | ShoneJs 下启动脚本抛错后首屏骨架未生成 |
| 今日头条 | V8 518 项；ShoneJs 仅 3 项（空壳） | 同上，`document.write` 系列初始化失败 |
| 百度 / 必应 / 12306 / Gitee / 博客园 | V8 零报错，ShoneJs 7–27 个报错，内容基本一致 | ShoneJs 运行时不支持个别语法/内建对象，脚本“报错但页面已成型” |
| 新浪 / 京东 / 阿里云 | ShoneJs 报错数为 V8 的 2–10 倍 | 同上（每个报错被 ShoneHtml 记录后继续执行） |
| 淘宝 / 天猫 | ShoneJs 慢 2.4 倍（14.2 s / 14.5 s vs 6.0 s） | 大包 polyfill 命中 ShoneJs 执行步数上限后反复重试/超时 |

---

## 5. 引擎能力矩阵（79 项探针，逐项隔离执行）

探针页把每项特性放在独立 `<script>` 里，语法不支持只会让该项“PARSE-ERROR”，不会拖垮整页。

**结果：V8 72/79 通过，ShoneJs 64/79 通过。** 共同失败项与单侧失败项如下。

### 5.1 仅 ShoneJs 失败（8 项）

| 能力 | 探针项 | 实测现象 |
|---|---|---|
| 数组解构 | `es.array-destructuring` | `JsException: Destructuring bindings are not supported by this runtime` |
| 对象解构 | `es.object-destructuring` | 同上 |
| 生成器迭代 | `es.generator-forof` | `function*` 可定义，但 `for..of` 拿不到 yield 值（sum=0） |
| `Symbol.prototype.toString` | `es.symbol` | `JsException: Value is not callable` |
| Intl 实例方法 | `es.intl` | `Intl` 存在、`Intl.NumberFormat` 是函数，但实例 `.format()` 不可调用 |
| `CSS.supports` 语义 | `css.supports` / `css.supports-string` | 同样参数下 V8 返回 `true`，ShoneJs 返回非 `true` 值 |
| （间接）执行步数上限 | 真实站点 | `InvalidOperationException: Execution step limit exceeded` 在 12306 / 淘宝 / 小红书 / 天猫 触发 |
| （间接）宿主调用 | 真实站点 | `JsException: Value is not callable` 是 ShoneJs 侧最高频错误（本次 60+ 次） |

### 5.2 两个引擎都失败的共同短板（7 项，属 ShoneHtml 层而非 JS 引擎层）

| 能力 | 探针项 | 说明 |
|---|---|---|
| Web Components | `dom.custom-elements` | `customElements` 未实现 |
| Shadow DOM | `dom.shadow-dom` | `element.attachShadow` 不存在 |
| CSSOM 插入规则 | `css.insert-rule` | `style.sheet` 为 `null`，`insertRule` 不可用 |
| 内联 SVG 几何 | `svg.path-totalLength` | `getTotalLength()` 不存在 |
| 内联 SVG 包围盒 | `svg.getBBox` | 不存在 |
| WebGL | `canvas.webgl` | `getContext('webgl')` 返回 null |
| 表单约束校验 | `dom.form-validation` | `required` 空值下 `form.checkValidity()` 仍返回 `true`（违反规范） |

---

## 6. HTML / CSS / SVG / Canvas 实现对比（本次重点）

### 6.1 HTML —— 解析稳、DOM 全，动态写入是硬伤

- **解析**：32 站全部解析成功，最大页面 2835 节点（新浪）仍在 20000 节点预算内；DOM API（`innerHTML`、`querySelectorAll`、`classList`、`dataset`、`closest/matches`、`template.content`、`MutationObserver`、`DOMParser`、`cloneNode`、事件派发、`CustomEvent.detail`）探针全绿。
- **DOM 选择器** 常见写法（`#id`、`tag b`、属性）在真实站点上未出现“找不到元素”类报错。
- **多个缺口直接打断站点初始化**：
  | 缺失项 | 触发站点 | 报错 |
  |---|---|---|
  | `document.write` / `document.writeln` | 中国政府网、今日头条 | `TypeError: document.write is not a function` |
  | `DOMTokenList` 构造器 | 中国政府网（无障碍脚本 aria.js） | `ReferenceError: DOMTokenList is not defined` |
  | `HTMLDivElement` 等接口构造器不全 | 高德地图 | `ReferenceError: HTMLDivElement is not defined` |
  | `IDBIndex`（IndexedDB 接口） | 今日头条 | `ReferenceError: IDBIndex is not defined` |
  | `window.onmessage` 宿主绑定 | 大众点评、爱奇艺、小红书、哔哩哔哩、美团、知乎、头条 | `TypeError: Cannot set properties of undefined (setting 'onmessage')` |
- `self`/`globalThis` 类全局在 webpack/Next.js 产物中大量使用，`self.onmessage` 失败意味着**全局对象代理不完整**，是本次出现频率最高的第 2 类错误。

### 6.2 CSS —— 解析和布局是强项，选择器外的“计算能力”偏弱

- 32 站共解析 **308 个样式表、83 个外链样式表成功加载（仅 4 个失败）、11.17 M 字符 CSS**，说明 CSS 解析与规则匹配能扛住中文站点的体量。
- 布局产出可量化：新浪 1944 项 / 8376 字、优酷 1507 项 / 1656 字、CSDN 1458 项 / 6718 字 —— 表格、多栏、浮动、绝对定位都能出框。
- 缺陷：
  - `CSS.supports()` 在未接宿主能力桥时恒为 `false`；接了 AwAUI CSS 桥（Demo 管线）后 V8 为 `true`、**ShoneJs 非 `true`**，同一套 CSS 在两个 JS 引擎下会走进不同的特性探测分支。
  - `style.sheet` / `CSSStyleSheet.insertRule` 缺失，靠运行时注入样式的站点（如组件库动态主题）会失效。
  - 内联样式表的 `@import` / `url()` 在 `HtmlCssBridge` 路径下会被整体跳过（`Unsafe` 正则拦截），混合了 `url()` 的站点样式表可能整块不生效（Demo 走布局引擎路径不受影响，`HtmlDocumentComponent` 路径受影响）。
- 布局侧观测：`<svg>` 元素在部分站点能拿到盒子（博客园 61 个里 60 个），但**没有对应的绘制指令**（见 6.3）。

### 6.3 SVG —— 最大的渲染缺口

| 指标（V8，32 站合计） | 数值 |
|---|---|
| 内联 `<svg>` 元素 | **360** |
| 其中获得布局盒子的 | **98**（27%） |
| `<img>` 引用的 svg 图片 | 214 |
| 成功光栅化的 svg 图片 | 63（29%） |
| 内联 svg 实际绘制的矢量内容 | **0** |

- 轻量管线的绘制分支只处理 `Background / Border / ImageBounds / canvas / Text / ControlBounds`（见 `HtmlAwAUILayoutSurface.PaintDocument`），`<svg>` 元素没有像素源也没有矢量分支，因此 **内联 SVG 必然画不出来**，最多留下空白盒子。
- 实际影响：站点 logo、图标、加载动画、图表、进度环大量使用内联 `<svg>`（美团 59 个、阿里云 27 个、掘金 13 个、B 站 150 个），这些在轻量引擎下会整体消失。
- 对比：**系统引擎 SVG 完整**（含 `<use>`、滤镜、SMIL 动画）。
- 可用但有限的能力：`<img src="*.svg">` 与 `data:image/svg+xml` 通过 `AwAUI.Svg` 解析成位图（探针里 120×60 蓝底黄圆示例正常）。

### 6.4 Canvas —— 2D 完整，两个引擎逐像素一致

- 探针中 `canvas.*` 十项全绿（V8 与 ShoneJs 一致）：`getContext('2d')`、`fillRect`+`getImageData` 像素回读、`Path2D`、`createLinearGradient`、`measureText`、`toDataURL`、`drawImage`、`putImageData`、`save/restore`、`Uint8ClampedArray` 截断。
- 像素级验证方式：`HtmlPage.GetCanvasSnapshot()` 统计 alpha>0 像素，探针页 8×8 画布可读出正确颜色；Demo 默认页（toolshu 鱼缸 Canvas 动画）在轻量引擎下可正常绘制。
- 本次 32 个站点首页的 `<canvas>` 数量为 **0**（各站均改为 JS 之后再创建 canvas），因此站点头条内容无法用于验证 canvas；canvas 结论来自探针 + Demo 内置页。
- **WebGL 不支持**（`getContext('webgl')` → null），高德地图、数据可视化、腾讯会议类 WebGL 应用在轻量引擎下不可用。

### 6.5 网络与资源层（对轻量引擎可用性影响很大）

| 现象 | 数据 | 原因 |
|---|---|---|
| 图片资源大面积失败 | 32 站合计 **266** 次资源失败；Gitee 108、阿里云 88、优酷 30、CSDN 25、豆瓣 15 | `MaximumPageResources = 128` 预算上限，超出的图片被记 `Budget` 失败（241 次），其次 `HttpStatus` 15 次、`Decode` 4 次 |
| 带凭据的跨域 XHR 被拒 | 淘宝、天猫 | `JsException: Credentialed XMLHttpRequest is not supported` |
| 脚本 URL 拼错 | 豆瓣 | `HttpRequestException: Script request returned HTTP 404`（请求 `https://www.douban.com/None`） |
| UA 硬编码 | 快手 | 轻量引擎 UA 固定为 `ShoneHtml/{版本} (Windows X64)`；快手对未知 UA 直接返回 `{"result":2,...}`（63 字节 JSON），换 Edge UA 返回 368 KB 正常页面 |
| 反爬页面 | 微博（Sina Visitor System）、大众点评（CSR 壳） | 两引擎拿到的 HTML 相同（curl 验证一致），差别在能否执行完反爬 JS |

---

## 7. 问题清单（按严重度，含证据与归属）

### P0 —— 导致站点整体不可用

| # | 问题 | 证据 | 归属 |
|---|---|---|---|
| 1 | **内联 `<svg>` 完全不绘制** | 32 站 360 个内联 svg、0 个绘制；探针 `inlineSvgBoxes=0` | `HtmlAwAUILayoutSurface.PaintDocument` 缺 SVG 分支 |
| 2 | **CSR 空壳站无法渲染**（大众点评、小红书、爱奇艺，ShoneJs 下还有哔哩哔哩） | 布局项 = 0，DOM 仅 25/104/44/41 节点 | 依赖 `document.write`/`self.onmessage` 等缺失 API，JS 无法启动 |
| 3 | **UA 硬编码导致服务端直接拒绝** | 快手：ShoneHtml UA → 63 B JSON；Edge UA → 368 KB HTML | `HtmlBrowser.UserAgent` 不可配置 |
| 4 | **页面资源 128 个上限** | Gitee 108 次 Budget 失败、阿里云 88 次、图片解码率 870/1687（52%） | `HtmlBrowserOptions.MaximumPageResources` |

### P1 —— 明显可见的差异或错误

| # | 问题 | 证据 | 归属 |
|---|---|---|---|
| 5 | `document.write` / `writeln` 未实现 | 中国政府网、今日头条、爱奇艺 | ShoneHtml DOM |
| 6 | 全局对象代理不完整（`self.onmessage` 等） | 本次最高频错误之一，涉及 7 个站点 | ShoneHtml 全局环境 |
| 7 | DOM 接口构造器不全（`HTMLDivElement`、`DOMTokenList`、`IDBIndex`） | 高德、政府网、头条 | ShoneHtml 兼容层 |
| 8 | ShoneJs 不支持解构 / `Symbol.toString` / 生成器迭代 / Intl 实例方法 | 探针 4 项直接失败 | ShoneJs 运行时 |
| 9 | ShoneJs 执行步数上限在真实库上误杀（默认 100 万步） | 12306 `require.js`、淘宝 polyfill、小红书 `as/ds` | ShoneJs + `MaximumLoopIterations` |
| 10 | ShoneJs 下 B 站 / 头条直接空壳（V8 正常） | 1186 项 → 0 项；518 项 → 3 项 | ShoneJs 启动脚本失败 |
| 11 | `Value is not callable` 兜底错误掩盖真实原因 | ShoneJs 60+ 次，无法定位到具体 API | ShoneJs 错误信息质量 |
| 12 | 带凭据跨域 XHR 不支持 | 淘宝、天猫 `Credentialed XMLHttpRequest is not supported` | ShoneHtml 网络层 |

### P2 —— 兼容性缺口

| # | 问题 | 证据 |
|---|---|---|
| 13 | 无 `customElements` / Shadow DOM | 探针双引擎均失败 |
| 14 | 无 `CSSStyleSheet.insertRule`（`style.sheet` 为 null） | 探针双引擎均失败 |
| 15 | 无 WebGL | 探针双引擎均失败；高德地图仅 14 项空壳 |
| 16 | `form.checkValidity()` 不校验 `required` | 探针双引擎均返回 `true` |
| 17 | `CSS.supports()` 双引擎结果不一致 | V8 `true` / ShoneJs 非 `true` |
| 18 | SVG API 缺失（`getBBox` / `getTotalLength`） | 探针 `svg.getBBox` FAIL、`svg.path-totalLength` THROW |
| 19 | 单站脚本错误量与引擎强相关 | V8 89 次 vs ShoneJs 329 次 |

---

## 8. 复现方式

```powershell
# 1) 能力探针（79 项，两个引擎对照）
dotnet run --project tools/ShoneHtml.SiteCompare -- probe --settle-ms 1500

# 2) 全量站点矩阵（32 站 × 2 引擎，约 10 分钟）
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --timeout-seconds 15 --settle-ms 3000 `
    --out tools/ShoneHtml.SiteCompare/results-sites.json

# 3) 单站复测
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --site bilibili --engine shone

# 4) 真实 Demo 逐站运行（新增参数，不带参数时行为与之前完全一致）
dotnet run --project samples/ShoneHtml.AwAUI.Demo -- --url https://www.bilibili.com/ --system
dotnet run --project samples/ShoneHtml.AwAUI.Demo -- --url https://www.bilibili.com/ --engine v8
dotnet run --project samples/ShoneHtml.AwAUI.Demo -- --url https://www.bilibili.com/ --engine shone
```

产出文件：

- `tools/ShoneHtml.SiteCompare/results-sites.json` —— 64 条逐站逐引擎明细（DOM、布局项、CSS、SVG、Canvas、脚本错误、资源失败）
- `tools/ShoneHtml.SiteCompare/results-system.txt` —— 32 站系统引擎实测标题/URL/耗时

---

## 9. 建议修复顺序

1. **给内联 `<svg>` 加绘制分支**（用 `AwAUI.Svg` 解析 `SvgDocument` → `ToDisplayList` 缓存位图/显示列表），一个改动可让 logo/图标/图表类站点观感接近真实页面。
2. **补 `document.write/writeln` + 完整全局对象代理**（`self`、`window.onmessage`），解掉政府网、头条、爱奇艺、大众点评一类站点的启动失败。
3. **UA 可配置**（`HtmlBrowserOptions.UserAgent`），默认改为常见浏览器 UA，直接解决快手这类“请求即被拒”。
4. **放宽资源预算**（默认 128 → 512，或按站点可配），把图片解码率从 52% 拉起来。
5. **ShoneJs：解构 / Symbol / 生成器迭代 / Intl 实例方法**，并把“执行步数上限”改为可配且默认更宽，避免误杀打包库。
6. **错误信息**：把 `Value is not callable` 改成“哪个对象、哪个属性、页面哪一行”，否则脚本差异无法定位。
7. **P2 兼容层**：`customElements`、`attachShadow`、`CSSStyleSheet.insertRule`、`getBBox/getTotalLength`、`form.checkValidity` 语义。
8. WebGL 属于长期项，建议明确文档化“轻量引擎不支持 WebGL”，并在检测到 `webgl` 请求时降级提示。

---

## 10. 结论

- **系统 WebView 引擎可以拿来当基线**：32/32 站点全部正常，包含重定向与反爬跳转，没有发现宿主层（AwAUI WebView Win32）缺陷。
- **轻量引擎当前定位**：适合“以 HTML/CSS 静态内容为主 + 少量脚本”的页面（门户、博客、政务、12306、Gitee 这类都能出内容）；**不适合**重 CSR 的 SPA（大众点评、小红书、爱奇艺、B 站）与依赖 WebGL/内联 SVG 的页面。
- **两个轻量 JS 引擎的取舍**：V8 在脚本成功率上明显更稳（89 vs 329 个错误、零脚本错误的站点 5 vs 0、B 站/头条能出内容），ShoneJs 的优势是纯托管、无原生依赖；**HTML/CSS/SVG/Canvas 的表现完全一致，差异 100% 来自 JS 运行时**。

---

## 11. 回归验证（团队修复后复测，2026-12-16 12:00）

复测对象：提交 `b1774e7 Fix dom and layout bugs`、`0d2af28 Fix svg geometry bugs`（68 个文件，+3777/−340，含 ShoneJs 解构/生成器/迭代器/Intl、ShoneHtml 的 `document.write`、Web Components、StyleSheet、SVG 几何与内联 SVG 绘制）。

### 11.1 复测口径

- 能力探针：`probe` 模式原样重跑（79 项，与上轮同一份探针代码）。
- 站点矩阵：同一份 `SiteCompare` 管线，新增 `--isolate` 模式（每站起独立子进程，超时强杀），保证一个站点挂死不影响其余站点；结果写入 `tools/ShoneHtml.SiteCompare/results-sites2.json`。
- 判定预算：导航 15 s + 稳定期 3 s（超时记为 `TIMEOUT`）。对全部 `TIMEOUT` 站点再用 60 s 预算单独复测一次（`hangcheck.json`），确认是**挂死**而非慢。
- 单元测试：`ShoneHtml.Tests` 198 通过 / `ShoneJS.Tests` 1055 通过 / `ShoneHtml.AwAUI.Tests` 71 通过，0 失败（2 跳过）。
- 系统引擎：`百度 / 哔哩哔哩 / 淘宝 / 知乎` 实机抽测 4/4 正常（2–8 秒出真实标题），无回归。

### 11.2 能力探针：79 项

| 引擎 | 修复前 | 修复后 | 唯一失败项 |
|---|---|---|---|
| ClearScriptV8 | 72 / 79 | **78 / 79** | `canvas.webgl` |
| ShoneJs | 64 / 79 | **78 / 79** | `canvas.webgl` |

由 FAIL → PASS 的项：`es.array-destructuring`、`es.object-destructuring`、`es.generator-forof`、`es.symbol`、`es.intl`、`css.supports`、`css.supports-string`、`css.insert-rule`、`dom.custom-elements`、`dom.shadow-dom`、`svg.path-totalLength`、`svg.getBBox`、`dom.form-validation`。**两个引擎的探针结果第一次完全一致**，探针页的 `inlineSvgBoxes` 也从 0 变为 1。

### 11.3 逐站对照（布局绘制项数，越大越接近真实首屏）

| 站点 | V8 修复前 → 后 | ShoneJs 修复前 → 后 | 备注 |
|---|---|---|---|
| 百度 | OK 175 → OK 175 | PARTIAL 175 → PARTIAL 175 | — |
| 搜狗 | PARTIAL 88 → PARTIAL 88 | PARTIAL 88 → PARTIAL 88 | — |
| 必应中国 | OK 41 → OK 45 | PARTIAL 41 → PARTIAL 45 | — |
| 腾讯网 | PARTIAL 1060 → **OK 2314** | PARTIAL 1059 → PARTIAL 1003 | 首屏内容翻倍 |
| 新浪 | PARTIAL 1944 → PARTIAL 1922 | PARTIAL 1948 → PARTIAL 1922 | — |
| 网易 | PARTIAL 1635 → **TIMEOUT 0** | PARTIAL 1626 → PARTIAL 1617 | **新回归：V8 挂死** |
| 搜狐 | PARTIAL 499 → PARTIAL 487 | PARTIAL 499 → PARTIAL 487 | — |
| 凤凰网 | PARTIAL 1258 → **TIMEOUT 0** | PARTIAL 1258 → PARTIAL 1257 | **新回归：V8 挂死** |
| 中国政府网 | PARTIAL 507 → PARTIAL 478 | PARTIAL 401 → PARTIAL 401 | `document.write` 已生效，V8 脚本错误 4→2 |
| 淘宝 | PARTIAL 280 → **TIMEOUT 0** | PARTIAL 212 → **TIMEOUT 0** | **新回归：双引擎均挂死** |
| 京东 | PARTIAL 254 → **TIMEOUT 0** | PARTIAL 253 → PARTIAL 253 | 新回归：V8 挂死 |
| 天猫 | PARTIAL 273 → **TIMEOUT 0** | PARTIAL 215 → **TIMEOUT 0** | 新回归：双引擎均挂死 |
| 拼多多 | PARTIAL 177 → **OK 177** | PARTIAL 177 → PARTIAL 177 | — |
| 美团 | PARTIAL 289 → **OK 299** | PARTIAL 289 → PARTIAL 299 | — |
| 大众点评 | BROKEN 0 → **TIMEOUT 0** | BROKEN 0 → BROKEN 0 | CSR 壳仍未启动 |
| 携程 | PARTIAL 14 → PARTIAL 14 | PARTIAL 14 → PARTIAL 14 | 服务端只回壳 |
| 高德地图 | PARTIAL 14 → **OK 15** | PARTIAL 14 → PARTIAL 14 | — |
| 12306 | OK 397 → OK 397 | PARTIAL 397 → PARTIAL 397 | — |
| 知乎 | PARTIAL 111 → **TIMEOUT 0** | PARTIAL 109 → PARTIAL 112 | 新回归：V8 挂死 |
| 微博 | EMPTY 2 → EMPTY 2 | EMPTY 1 → EMPTY 1 | 服务端反爬页 |
| 豆瓣 | PARTIAL 1407 → PARTIAL 1406 | PARTIAL 1418 → PARTIAL 1417 | — |
| 小红书 | BROKEN 0 → **TIMEOUT 0** | BROKEN 0 → **PARTIAL 465** | ShoneJs 首次画出内容 |
| 哔哩哔哩 | PARTIAL 1186 → **TIMEOUT 0** | BROKEN 0 → **PARTIAL 597** | ShoneJs 空壳已修复，V8 转为挂死 |
| 爱奇艺 | BROKEN 0 → **OK 196** | BROKEN 0 → BROKEN 0 | V8 侧 P0 已解决 |
| 优酷 | PARTIAL 1507 → **OK 1485** | PARTIAL 1507 → PARTIAL 1487 | — |
| 快手 | EMPTY 4 → EMPTY 4 | EMPTY 4 → EMPTY 4 | UA 默认值仍带 `ShoneHtml/…` 后缀，见 11.5 |
| 今日头条 | PARTIAL 518 → **TIMEOUT 0** | EMPTY 3 → EMPTY 3 | — |
| CSDN | PARTIAL 1458 → PARTIAL 1525 | PARTIAL 1400 → PARTIAL 1467 | — |
| 掘金 | PARTIAL 190 → **TIMEOUT 0** | PARTIAL 190 → PARTIAL 202 | 新回归：V8 挂死 |
| 博客园 | OK 1030 → OK 1029 | PARTIAL 765 → PARTIAL 761 | — |
| Gitee | OK 1536 → **TIMEOUT 0** | PARTIAL 1536 → PARTIAL 1444 | 新回归：V8 挂死 |
| 阿里云 | PARTIAL 1372 → PARTIAL **3527** | PARTIAL 1372 → PARTIAL 1411 | V8 首屏内容 2.6 倍 |

### 11.4 汇总指标

| 指标 | V8 修复前 → 后 | ShoneJs 修复前 → 后 |
|---|---|---|
| OK / PARTIAL / BROKEN / EMPTY / TIMEOUT | 5 / 22 / 3 / 2 / 0 → **10 / 7 / 0 / 2 / 12** | 0 / 25 / 4 / 3 / 0 → 0 / 25 / 2 / 3 / **2** |
| 布局绘制项合计 | 19226 → 15585（被 12 个挂死站拖累） | 16971 → **17520** |
| 脚本错误合计 | 89 → 170 | 329 → **304** |
| 资源失败 | 266 → **126** | 264 → **168** |
| 图片解码率 | 870/1687 = 51.6% → 783/1218 = **64.3%** | 816/1620 = 50.4% → 1227/1684 = **72.9%** |
| 内联 `<svg>` 得到绘制项 | 98（27%）→ **144（69%）** | 78（37%）→ **195（62%）** |
| 平均单站耗时（不含挂死） | 6.2 s → 7.6 s | 7.6 s → 9.1 s |

### 11.5 旧问题清单逐条验收

| 旧编号 | 问题 | 结论 | 证据 |
|---|---|---|---|
| P0-1 | 内联 `<svg>` 完全不绘制 | ✅ **已修复** | 新增 `HtmlAwAUILayoutSurface.Svg.cs`：`AwAUI.Svg` 解析 → `DisplayList` 光栅化，支持 `currentColor`、带尺寸/版本缓存与预算；探针 `inlineSvgBoxes` 0→1，站点绘制项 98→144 |
| P0-2 | CSR 空壳站无法渲染 | ⚠️ **部分修复** | 爱奇艺 V8 0→196、小红书 ShoneJs 0→465、B 站 ShoneJs 0→597；大众点评仍 0（ShoneJs）/挂死（V8），微博仍为反爬页 |
| P0-3 | UA 硬编码 | ⚠️ **未完全修复** | `HtmlBrowserOptions.UserAgent` 已可配置，默认改为 Chrome 159 UA，但仍带 `ShoneHtml/0.2.4.0` 产品后缀。实测同样 URL：带后缀 63 B，去掉后缀 368 KB（快手） |
| P0-4 | 页面资源 128 上限 | ⚠️ **部分修复** | `MaximumPageResources` 默认 128→512，全局资源失败 266→126；但 `HtmlPublicNetwork.Scope` 仍 `Math.Min(options.MaximumPageResources, 128)`，阿里云仍 81 次 `image/Budget` 失败 |
| P1-5 | `document.write` 未实现 | ✅ **已修复** | 新增 `HtmlDocumentWrite.cs`（解析插入点、脚本跨域/预算保护、嵌套深度 16），政府网 V8 脚本错误 4→2 |
| P1-6 | 全局代理缺 `self.onmessage` | ✅ **已修复** | 新增 `HtmlMessaging.cs`；本轮未再出现相关错误 |
| P1-7 | DOM 接口构造器不全 | ✅ **已修复** | 新增 `HtmlDomTokens.cs` 及 WebIDL 原型链挂接；`HTMLDivElement`、`DOMTokenList` 报错消失 |
| P1-8 | ShoneJs 解构/Symbol/生成器/Intl | ✅ **已修复** | 探针 5 项全部 PASS；新增 `Interpreter.Bindings/Generators/Iterators`、`NumberFormatObject` |
| P1-9 | 执行步数上限误杀 | ⚠️ **仍存在** | 本轮仍出现 2 次 `Execution step limit exceeded`（12306 `handleIframeInner.js`、小红书 `as/ds`）；默认 `MaximumLoopIterations` 仍为 1,000,000 |
| P1-10 | ShoneJs 下 B 站/头条空壳 | ⚠️ **一半修复** | B 站 0→597 项；今日头条 ShoneJs 仍 3 项（17 节点） |
| P1-11 | `Value is not callable` 掩盖原因 | ⚠️ **仅措辞改善** | 现为 `X is not callable (Undefined) at 行:列`，能定位到行，但**根因仍在**：`Math.random`、`Date.now`、`Object.prototype.toString.call`、`hasOwnProperty.call`、`String.prototype.includes` 这类内建方法被“取值后再调用”时返回 Undefined |
| P1-12 | 带凭据跨域 XHR | ❔ 未复现 | 淘宝/天猫本轮挂死，无法验证；结果中已不含该错误 |
| P2-13 | 无 `customElements` / Shadow DOM | ✅ **已修复** | 探针 `dom.custom-elements`、`dom.shadow-dom` PASS（新增 `HtmlWebComponents.cs`） |
| P2-14 | `style.sheet` / `insertRule` 缺失 | ✅ **已修复** | 探针 `css.insert-rule` PASS（新增 `HtmlDomStyleSheets.cs`） |
| P2-15 | 无 WebGL | ❌ **未修（建议文档化）** | 探针 `canvas.webgl` 仍是唯一失败项 |
| P2-16 | `form.checkValidity()` 不校验 `required` | ✅ **已修复** | 探针 `dom.form-validation` PASS |
| P2-17 | `CSS.supports()` 两引擎不一致 | ✅ **已修复** | 双引擎均 PASS 且语义一致 |
| P2-18 | `getBBox` / `getTotalLength` 缺失 | ✅ **已修复** | 探针两项 PASS（新增 `HtmlSvgGeometry.cs`） |
| P2-19 | ShoneJs 脚本错误量远高于 V8 | ⚠️ **略改善** | 329→304，但仍是 V8 的 1.8 倍，且错误性质从“语法不支持”转为“内建方法取值不可调用” |

### 11.6 新回归（P0）：V8 在 12 个站点上永久挂死

- **现象**：`网易、凤凰网、淘宝、京东、天猫、大众点评、知乎、小红书、哔哩哔哩、今日头条、掘金、Gitee` 在 ClearScriptV8 下导航后 **永不返回**（60 s 预算复测仍无结果），上轮这些站点全部能在 5–7 s 内出内容。ShoneJs 侧仅 `淘宝、天猫` 两站挂死。
- **为什么比以前更严重**：修复让页面脚本“跑得更深”（此前脚本在 `document.write`、`customElements`、`XMLHttpRequest` 等缺失 API 处早早抛错退出），于是部分站点的脚本进入了不终止的分支。
- **现场证据**（`dotnet-stack` 采样）：
  - 网易：卡在 V8 执行页面脚本 → 回宿 `queueMicrotask` 桥接（`HtmlV8ScriptHost.EnqueueMicrotask` → `HtmlScriptHost.BindWebApis`）循环，CPU 100%；
  - 知乎：卡在 V8 内部纯脚本执行（无任何 .NET 栈帧），即页面 JS 自己在长循环里。
- **放大问题的实现缺陷**：`HtmlV8ScriptHost` 只在**执行前**检查一次 `_lifetime.ThrowIfCancellationRequested()`（见 [HtmlV8ScriptHost.cs](file:///e:/ShoneScript/src/ShoneHtml/HtmlV8ScriptHost.cs#L99)），**执行中不可中断**。也就是说 Demo 里遇到这类页面，切站/关窗都救不回来，UI 线程永久冻结。ClearScript 7.5.1.1 已提供 `ScriptEngine.Interrupt()`，且 [HtmlScriptHost.cs](file:///e:/ShoneScript/src/ShoneHtml/HtmlScriptHost.cs#L368) 已经在 `catch (ScriptInterruptedException)`，缺的只是“看门狗 + Interrupt”这一环。

### 11.7 ShoneJs 侧仍存在的高频错误（按次数）

| 错误 | 次数 | 说明 |
|---|---|---|
| `X is not callable (Undefined)`（`Math.random`/`Date.now`/`Object.prototype.toString.call`/`hasOwnProperty.call`/`includes`/`toLowerCase`…） | 40+ | 内建方法“取出来再调用”（`.call`/`.apply`/赋值给变量）时丢失函数对象，属系统性缺陷 |
| `'arguments' is not defined` | 6 | 非箭头函数里没有 `arguments` 对象（jQuery 系脚本必用） |
| `'decodeURIComponent' / 'escape' is not defined` | 5 | 全局函数缺失 |
| `'ErrorEvent' is not defined` | 2 | 构造器缺失 |
| `Execution step limit exceeded` | 2 | 步数上限仍误杀 |
| `'$' / 'jQuery' is not defined` | 4 | 上面错误的级联结果 |

---

## 12. 完成度评级

| 维度 | 修复前 | 修复后 | 评级 |
|---|---|---|---|
| 脚本引擎能力（探针） | V8 72 / ShoneJs 64 | 78 / 78 | **A（基本达标）** |
| 内联 SVG / SVG API | 不绘制、无几何 API | 绘制 + `getBBox`/`getTotalLength` | **A−** |
| DOM/Web Components/CSSOM | 缺 `document.write`、`customElements`、`insertRule`、WebIDL 构造器 | 全部补齐 | **A** |
| 资源与网络层 | 128 上限、51% 解码率 | 512 上限、64–73% 解码率；受限通道仍 128 | **B+** |
| 站点可用性（32 站） | V8 29/32 有产出，0 挂死 | V8 20/32 有产出，**12 挂死** | **D（回归）** |
| 健壮性（不可中断脚本） | 未暴露 | **暴露为致命问题** | **D** |
| 系统 WebView 引擎 | 32/32 | 抽测 4/4 | **A** |
| 单元测试 | — | 1324 通过 / 0 失败 | **A** |

一句话：**能力面基本补齐（探针 78/79、双引擎一致），但可用性出现严重回退——V8 有 12 个站点永久挂死，且执行中无法中断**。当前状态不建议对外宣称“可用”，应先解决挂死与可中断性。

---

## 13. 进一步建议（按优先级）

**P0（必须，阻塞发布）**

1. **给 V8 加执行看门狗**：在独立线程上监视当前任务耗时，超过阈值（建议单脚本 10 s、单站 60 s）调用 `ScriptEngine.Interrupt()`；同时把 `_lifetime` 取消接到 `Interrupt()`，保证切站/关窗能立刻解冻 UI。参考 [HtmlV8ScriptHost.cs](file:///e:/ShoneScript/src/ShoneHtml/HtmlV8ScriptHost.cs#L99) 与 [HtmlScriptHost.cs](file:///e:/ShoneScript/src/ShoneHtml/HtmlScriptHost.cs#L368)。
2. **逐个定位 12 个挂死站点**（建议从知乎/掘金/哔哩哔哩入手，它们的栈是纯 JS 长循环，最容易二分）：可先用 `--site <key> --engine v8` 复现，再在 `HtmlScriptHost.LoadScriptAsync` 打印当前脚本 URL，定位到具体脚本后对照缺失语义（常见元凶：`MutationObserver` 回调里再次改 DOM、`requestAnimationFrame` 未被节流、`document.write` 在异步脚本里重入、`performance.now()` 不前进导致自旋等待）。
3. **补一个“脚本挂死”回归用例**：`while(true){}` 与 `queueMicrotask` 自递归两种形态，断言 X 秒内能返回并记录错误，而不是永久阻塞。

**P1（显著影响可用性）**

4. **默认 UA 去掉 `ShoneHtml/{version}` 后缀**（保留 `ShoneHtmlBrowser` 之类可配置标识），快手这类“按 UA 直接拒绝”的站点立刻可用（63 B → 368 KB 已验证）。
5. **`HtmlPublicNetwork.Scope` 的 128 硬上限改为跟随 `MaximumPageResources`**（或单独配置），阿里云 81 次、Gitee 28 次 `Budget` 失败可消除。
6. **ShoneJs 内建方法取值调用**：`Math.random`、`Date.now`、`Object.prototype.toString.call`、`hasOwnProperty.call`、`String.prototype.includes` 必须是可调用的一等函数对象（本次 40+ 次报错的主要来源）。
7. **ShoneJs 补 `arguments`、`decodeURIComponent`、`escape`、`ErrorEvent`**：成本极低，能解掉政府网/新浪/jQuery 系脚本的启动失败。
8. **头条/大众点评这两个 CSR 壳**：头条 ShoneJs 仍空壳（document.write 已实现却未生效，需查 `write` 在 `async`/`defer` 脚本与 `head` 插入点的边界）；大众点评需查其启动脚本是否依赖 `MutationObserver` 时序或 `XMLHttpRequest` 凭据。

**P2（体验与收敛）**

9. **走查 SVG 观感**：绘制项已从 98→144，但还需人工比对颜色/`<use>`/渐变；建议给 Demo 加一个“SVG 对照页”（同一页面系统引擎 vs 轻量引擎截图对比）。
10. **WebGL 明确降级**：`getContext('webgl')` 返回 null 时，在控制台/DevTools 里给出“轻量引擎不支持 WebGL，请切换系统内核”的提示，并在文档中标注。
11. **`MaximumLoopIterations` 默认值可配并提高**（12306/小红书仍被误杀），同时把该异常标记为“预算”而非普通脚本错误，便于统计区分。
12. **耗时回归**：单站平均耗时从 6.2 s 涨到 7.6 s（ShoneJs 7.6→9.1 s），随脚本执行深度增加属正常，但建议记录 `Navigate → DOMContentLoaded → 稳定` 分段耗时，便于后续优化定位。

---

## 14. 复现命令（复测版）

```powershell
# 能力探针（79 项）
dotnet run --project tools/ShoneHtml.SiteCompare -- probe

# 全量站点矩阵（每站独立子进程，挂死站点不会拖垮整轮）
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --isolate --timeout-seconds 15 --settle-ms 3000 `
    --out tools/ShoneHtml.SiteCompare/results-sites2.json

# 单站定位（V8 挂死复现）
dotnet run --project tools/ShoneHtml.SiteCompare -- sites --site zhihu --engine v8 --timeout-seconds 60

# 抓挂死现场（先启动上面的命令，再对进程采样）
dotnet-stack report -p <pid>
```


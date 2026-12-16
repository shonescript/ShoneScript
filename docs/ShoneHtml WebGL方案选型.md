结合目前 ShoneHtml 的架构、AwAUI 的 GPU 能力和 AwA.Arc 的组件体系，我认为**最有性价比的方案是引入 ANGLE，复用 AwAUI 已经提供的 GPU 纹理互操作机制，在 ShoneHtml 内实现 WebGL API 绑定，同时保留现有 WebView 系统内核作为兼容性兜底。**

不需要自己实现 OpenGL，不需要自己写着色器编译器，也不需要重构 AwAUI 渲染引擎。

我检查了当前项目源码和实际引用的 AwAUI 0.2.4 程序集，发现 AwAUI 已经具备了非常关键的底层基础设施。

---

# 一、方案选型

| 方案 | 开发成本 | 性能潜力 | 网页兼容性 | 保持自主内核 | 推荐度 |
|---|---:|---:|---:|---:|---:|
| 直接切换 WebView2 | 极低 | 高 | 极高 | ❌ | ⭐⭐⭐⭐⭐ |
| **ANGLE + AwAUI GPU 互操作** | **中等起步** | **高** | **取决于 API 完整度** | **✅** | **⭐⭐⭐⭐⭐** |
| ANGLE + CPU 像素回读 | 较低 | 中低 | 取决于 API 完整度 | ✅ | ⭐⭐⭐⭐ |
| Silk.NET + 原生 OpenGL | 中高 | 高 | 中等 | ✅ | ⭐⭐⭐ |
| 基于 AwAUI RHI 自研 WebGL | 极高 | 高 | 初期较低 | ✅ | ⭐⭐ |
| 基于 AwA.Arc.Graphics3D 模拟 WebGL | 高 | 不确定 | 低 | ✅ | ⭐⭐ |
| 纯 C# 软件光栅化 | 极高 | 低 | 低 | ✅ | ⭐ |

如果目标仅仅是让 ShoneBrowser 能打开 WebGL 网站，那么现有 WebView 系统模式已经基本满足需求。

但如果目标是让 **ShoneHtml 自研轻量内核真正具备 WebGL 能力**，我会选择第二种。

---

# 二、为什么优先选择 ANGLE？

ANGLE 是 Chromium 广泛使用的图形转换层。

它可以将 OpenGL ES 调用和 GLSL ES 着色器转换成不同平台的图形 API。

```text
                WebGL 1.0 / WebGL 2.0
                          │
                 OpenGL ES 2.0 / 3.0
                          │
                        ANGLE
                          │
          ┌───────────────┼───────────────┐
          │               │               │
        D3D11           Vulkan          Metal
          │               │               │
       Windows       Linux / Android    macOS
```

使用 ANGLE，可以直接复用：

- Shader 编译与转换
- Vertex Buffer / Index Buffer
- 纹理与采样器
- Framebuffer
- 深度与模板测试
- 混合与裁剪
- GPU 指令执行
- 大量 OpenGL ES 参数校验
- 不同显卡驱动的兼容性处理

ShoneHtml 主要负责 WebGL 的 JavaScript 接口和浏览器语义。

**需要注意：ANGLE 是 OpenGL ES 实现，不是完整的 WebGL 实现。** WebGL 对象生命周期、安全验证、跨域纹理限制、上下文丢失等仍然需要 ShoneHtml 自己处理。

但相比从零实现图形管线，工作量已经大幅降低。

---

# 三、AwAUI 已经提供了最关键的 GPU 基础设施

这是本次检查中最值得利用的地方。

我直接检查了项目当前使用的 **AwAUI 0.2.4** 程序集，确认存在以下公开 API，而非根据新版文档推测。

| AwAUI API | 用途 |
|---|---|
| `UIRoot.GpuInterop` | 获取 GPU 互操作能力 |
| `GpuInteropFeature.IsAvailable` | 检测 GPU 互操作是否可用 |
| `GpuInteropFeature.NativeDeviceHandle` | 获取原生图形设备句柄 |
| `GpuInteropFeature.AdapterLuid` | 确认 GPU 适配器 |
| `GpuInteropFeature.ImportTexture()` | 导入外部 GPU 纹理 |
| `GpuInteropFeature.CreateSurface()` | 创建 GPU 显示表面 |
| `GpuSurface.Present()` | 提交 GPU 帧 |
| `GpuSurface.PresentSoftwareFallback()` | 软件渲染降级 |
| `DrawingContext.DrawGpuSurface()` | 绘制 GPU 表面 |
| `DrawingSurfaceElement.InvalidatePaint()` | 仅使绘制失效 |

同时还存在以下共享句柄类型：

```csharp
ExternalGpuHandleKind.DxgiNtHandle
ExternalGpuHandleKind.DxgiGlobalHandle
ExternalGpuHandleKind.IOSurface
ExternalGpuHandleKind.DmaBufFd
ExternalGpuHandleKind.VulkanOpaqueFd
ExternalGpuHandleKind.HardwareBuffer
```

以及同步机制：

```csharp
ExternalGpuSyncKind.DxgiKeyedMutex
ExternalGpuSyncKind.MetalSharedEvent
ExternalGpuSyncKind.ExternalSemaphore
ExternalGpuSyncKind.ImplicitSameQueue
```

这意味着，**AwAUI 在 API 设计层面已经为外部 GPU 渲染结果的合成提供了接口。**

具体后端支持情况仍需要运行时验证，尤其是 ANGLE 和 AwAUI 之间的纹理格式、设备及同步兼容性。

### 理想的渲染路径

```text
WebGL JavaScript
       │
       ▼
ShoneHtml WebGL API
       │
       ▼
ANGLE EGL + GLES
       │
       ▼
D3D11 GPU Texture
       │
       │ DXGI 共享纹理
       ▼
AwAUI GpuInterop
       │
       ▼
GpuSurface.Present()
       │
       ▼
DrawingContext.DrawGpuSurface()
       │
       ▼
AwAUI 最终窗口合成
```

整个过程有机会做到**不经过 CPU 像素回读**。

这比传统 Canvas 位图方式更有价值。

---

# 四、如何融入现有 ShoneHtml 架构？

## 4.1 当前代码已经有很好的切入点

### `src/ShoneHtml/HtmlCanvas.cs:272`

当前 `getContext()` 已经识别 WebGL 请求：

```csharp
if (!_page.WebGlRequested &&
    kind is "webgl" or "webgl2" or "experimental-webgl")
{
    _page.WebGlRequested = true;
    _page.MarkDirty();
    WarnConsole("轻量引擎不支持 WebGL，请切换系统内核");
}

if (kind != "2d") return JsValue.Null;
```

这里可以自然扩展成：

```text
canvas.getContext(...)
    │
    ├── "2d"                 → 现有 CanvasRenderingContext2D
    ├── "webgl"              → WebGLRenderingContext
    ├── "experimental-webgl" → WebGLRenderingContext
    └── "webgl2"             → WebGL2RenderingContext
```

不需要改变现有 HTML 解析器、CSS 布局引擎和 DOM 体系。

## 4.2 建议新增独立模块

```text
src/
├── ShoneHtml/
│   ├── HtmlCanvas.cs
│   ├── WebGL/
│   │   ├── IWebGLProvider.cs
│   │   ├── IWebGLContext.cs
│   │   ├── WebGLBindings.cs
│   │   ├── WebGLObjects.cs
│   │   ├── WebGLConstants.cs
│   │   └── WebGLValidation.cs
│   │
│   └── ...
│
├── ShoneHtml.WebGL.Angle/          ← 新增
│   ├── AngleProvider.cs
│   ├── AngleContext.cs
│   ├── AngleSurface.cs
│   ├── AngleNative.cs
│   └── AngleTextureInterop.cs
│
├── ShoneHtml.AwAUI/
│   ├── HtmlCanvasComponent.cs
│   ├── HtmlAwAUILayoutSurface.cs
│   └── WebGL/
│       ├── WebGLSurfacePresenter.cs
│       └── WebGLTextureBridge.cs
│
└── ShoneHtml.Layout/
```

依赖关系建议保持为：

```text
         ShoneBrowser / AwA.Arc
                    │
           ShoneHtml.AwAUI
              │          │
              │    WebGL.Angle
              │          │
              └────┬─────┘
                   │
               ShoneHtml
                   │
                ShoneJs
```

这样设计的好处是：

- ShoneHtml 核心不强制依赖 ANGLE。
- 不使用 WebGL 的应用不必携带额外原生库。
- 未来可以接入其他 GPU 后端。
- 命令行、无头测试和非 AwAUI 宿主都可以继续运行。
- WebGL 初始化失败时保持当前兼容性降级行为。

---

# 五、不要沿用现有 Canvas2D 的逐帧位图路径

当前：

`src/ShoneHtml.AwAUI/HtmlCanvasComponent.cs`

使用的是：

```csharp
Bitmap.FromRgbaUnpremultiplied(
    source.Rgba,
    new PixelSize(source.Width, source.Height));
```

而：

`src/ShoneHtml.AwAUI/HtmlAwAUILayoutSurface.cs:379`

通过 `GetCanvasPixels()` 获取 Canvas 像素进行布局绘制。

这种架构适合静态图片、Canvas2D，以及低频更新的图表，但不适合作为高帧率 WebGL 的最终方案。

以 60 FPS 为例：

| 分辨率 | 单帧 RGBA 数据 | 单向每秒数据量 |
|---|---:|---:|
| 800 × 600 | 1.92 MB | 115 MB/s |
| 1280 × 720 | 3.69 MB | 221 MB/s |
| 1920 × 1080 | 8.29 MB | 498 MB/s |
| 2560 × 1440 | 14.75 MB | 885 MB/s |
| 3840 × 2160 | 33.18 MB | 1.99 GB/s |

如果每帧执行：

```text
GPU → glReadPixels → CPU → Bitmap → GPU
```

1080P 下仅往返原始像素数据量就接近 **1 GB/s**，还没有计算额外内存复制、格式转换和 GPU 同步等待。

因此建议设计为双路径：

```text
                  HTMLCanvasElement
                         │
              ┌──────────┴──────────┐
              │                     │
          Canvas2D                WebGL
              │                     │
         RGBA Bitmap            GpuSurface
              │                     │
          DrawImage()         DrawGpuSurface()
              │                     │
              └──────────┬──────────┘
                         │
                    AwAUI Render
```

仅在以下情况下主动回读像素：

- `readPixels()`
- `toDataURL()`
- `toBlob()`
- 某些跨 Canvas 的 `drawImage()`
- 软件渲染降级
- 截图和测试

---

# 六、JS 引擎应该怎么处理？

ShoneHtml 的一个优势是已经支持多种 JavaScript 引擎。

现有项目包含：

- ShoneJs
- ClearScript V8
- Jaunt

WebGL 不应该为每个 JS 引擎分别实现一套。

应该复用目前的 `HtmlScriptHost` 绑定层。

```text
   ShoneJs       ClearScriptV8       Jaunt
      │                │               │
      └────────────────┼───────────────┘
                       │
                 HtmlScriptHost
                       │
                 WebGLBindings
                       │
                  ANGLE GLES
```

### 但有两个性能问题需要提前处理

#### 1. TypedArray 批量数据传递

WebGL 大量使用：

```javascript
Float32Array
Uint16Array
Uint32Array
Uint8Array
ArrayBuffer
DataView
```

当前 `HtmlV8ScriptHost.cs` 已经使用 ClearScript 的 `IArrayBufferView` 处理 Canvas 像素。

这部分可以复用设计，但需要扩展为通用的二进制数据桥接。

尤其不能采用逐元素 JS 对象转换的方式传递顶点数据。

#### 2. 高频 JS → C# → Native 调用

Three.js 等引擎一帧可能产生大量 WebGL 调用。

即使 GPU 很快，JS 桥接也可能成为瓶颈。

建议：

- 首先使用 ClearScript V8 验证复杂网页。
- 保持 ShoneJs 共用相同 WebGL 语义。
- 对高频 GL 调用减少临时数组和对象分配。
- 测量调用开销后再决定是否需要批处理或专用快速绑定。

**没有必要为了开发 WebGL，先把 ShoneJs 完善到 V8 的程度。**

---

# 七、AwA.Arc 在这里应该扮演什么角色？

AwA.Arc 更适合承担浏览器的上层交互和产品体验，而不是 WebGL 底层实现。

| 模块 | 适合承担的职责 |
|---|---|
| AwA.Arc.Primitives | 浏览器工具栏、菜单、设置、权限提示 |
| AwA.Arc.Charts | GPU 性能、FPS、帧时间统计 |
| AwA.Arc.Tables | WebGL 资源、纹理、Buffer 列表 |
| AwA.Arc.Editor | GLSL Shader 源码查看与编辑 |
| AwA.Arc.Graphics3D | 原生 3D 模型预览等独立业务 |
| AwAUI.Graphics.Interop | WebGL 纹理共享 |
| AwAUI.Render | 最终 GPU 合成 |

不建议通过 `AwA.Arc.Graphics3D` 去模拟 WebGL。

因为它们处于不同的抽象层级：

```text
Three.js / Babylon.js        AwA.Arc.Graphics3D
          │                           │
        WebGL                    高层场景 API
          │                           │
        ANGLE                     图形后端
          │                           │
          └────────── GPU ────────────┘
```

WebGL 需要支持任意着色器、渲染状态、Framebuffer 和纹理操作，而高层 3D 场景组件并不等同于 WebGL 运行环境。

另外，当前 Demo 实际使用的是 Fluent + AwAUI 0.2.4。本机缓存中的 `AwAUI.Arc.Primitives 0.1.9` 依赖 AwAUI 0.2.18，后续引入 Arc 时应统一相关包版本，不建议把 UI 技术栈迁移和 WebGL 底层开发绑定在同一次改造中。

---

# 八、建议分阶段实施

以下是按一名熟悉 C#、图形 API 和浏览器实现的开发者给出的粗略工程估算，不是实测工期。

## 第一阶段：验证 ANGLE 与 AwAUI 互操作

**预计 2～5 个工作日。**

暂时不接入 JavaScript，不实现 WebGL 标准。

只验证：

- 加载 ANGLE 原生库。
- 创建 EGL Context。
- 创建 GLES 渲染目标。
- 绘制彩色三角形。
- 验证 AwAUI 外部纹理导入。
- 验证 `GpuSurface.Present()`。
- 验证窗口缩放、DPI、资源释放。
- 建立 CPU 回读备用路径。

这是整个项目最重要的技术验证阶段。

如果 ANGLE 和 AwAUI 的共享纹理互操作不能顺利跑通，应该在这里解决，而不是实现几百个 WebGL API 之后再发现问题。

## 第二阶段：WebGL 最小可用版本

**预计 1～2 周。**

优先实现：

| 分类 | API |
|---|---|
| 上下文 | `getContext`、`getParameter`、`getError` |
| 清屏 | `clearColor`、`clear`、`viewport` |
| Shader | `createShader`、`shaderSource`、`compileShader` |
| Program | `createProgram`、`attachShader`、`linkProgram`、`useProgram` |
| Buffer | `createBuffer`、`bindBuffer`、`bufferData` |
| Attribute | `getAttribLocation`、`vertexAttribPointer` |
| Uniform | `getUniformLocation`、`uniformMatrix4fv` 等 |
| 绘制 | `drawArrays`、`drawElements` |
| 状态 | `enable`、`disable`、`blendFunc`、`depthFunc` |

验收目标：

- WebGL 三角形
- 旋转立方体
- 简单 GLSL 动画
- `requestAnimationFrame` 持续渲染

## 第三阶段：实用 WebGL 1.0 与 WebGL 2.0 子集

**预计额外 3～6 周，视目标网页复杂度而定。**

包括：

- Texture
- Framebuffer
- Renderbuffer
- VAO
- Instancing
- 常用扩展
- 图片纹理上传
- 上下文丢失与恢复
- GPU 资源预算
- TypedArray 性能优化
- WebGL 2.0 常用接口

验收目标可以选择：

- Three.js 基础场景
- Babylon.js 基础场景
- ECharts GL
- ShaderToy 风格的独立 Shader 示例
- 地图类 WebGL 示例

**如果主要目标是现代 Three.js，应该在第二阶段之后尽早推进 WebGL 2.0，而不是等待 WebGL 1.0 全量完成。** 较新的 Three.js 已经要求 WebGL 2。

## 第四阶段：浏览器级兼容性

这是长期工程，可能需要数月以上：

- Khronos WebGL Conformance 测试
- 完整参数校验
- 跨域纹理安全
- GPU 内存隔离与资源初始化
- 多 Canvas 调度
- Worker 与 GPU 进程隔离
- WebGL 扩展支持
- 恶意或异常 Shader 的资源控制
- 设备丢失恢复
- 真实网站回归测试

在完成必要的安全验证和隔离之前，建议仅对可信网页开放实验性原生 WebGL 后端。

---

# 九、保留现有双引擎模式

当前项目其实已经做对了这部分。

现有：

- `HtmlPage.WebGlRequested`
- `WebBrowser.SwitchWebEngine()`
- `AwAUI.WebView.Desktop`
- `AwAUI.WebView.Win32`
- WebGL 不可用时的提示与测试

这些都不应该删除。

可以进一步扩展为三种策略：

| 模式 | 行为 |
|---|---|
| 轻量模式 | 不加载 ANGLE，保持原有 Canvas2D |
| GPU 增强模式 | ShoneHtml + ANGLE 原生 WebGL |
| 系统兼容模式 | WebView2 完整网页内核 |

推荐的最终策略：

```text
             网页请求 WebGL
                    │
             是否启用 ANGLE？
               /          \
             是            否
             │             │
        初始化 GPU       返回 null
             │             │
       ┌─────┴─────┐       │
      成功         失败     │
       │            └──────┤
  自研内核渲染              │
                    提示切换系统内核
```

不建议网页只要探测一次 WebGL 就自动切换内核。很多网站只是在进行能力检测，即使没有 WebGL 也可以正常工作。

而且切换系统内核会重新加载页面，现有 JavaScript 状态、登录会话及网络策略不一定能够保留。

---

# 十、我的最终建议

如果由我来规划 ShoneHtml 的长期技术路线，会采用以下组合：

| 层级 | 技术选型 |
|---|---|
| HTML | AngleSharp + ShoneHtml |
| CSS | AwAUI.Css + ShoneHtml.Layout |
| JavaScript | ShoneJs / ClearScript V8 / Jaunt |
| Canvas2D | 保留现有实现 |
| WebGL API | 自研 C# WebGL 绑定层 |
| GLES | ANGLE |
| Windows GPU 后端 | D3D11 |
| GPU 共享 | AwAUI.Graphics.Interop |
| 窗口合成 | AwAUI.Render |
| 浏览器 UI | AwA.Arc |
| 完整兼容性兜底 | AwAUI.WebView |

**最值得立即做的不是实现 WebGL 的几百个函数，而是完成一个独立的 `ShoneHtml.WebGL.Angle` 技术原型，验证 ANGLE 生成的 D3D11 纹理能否直接交给 AwAUI 合成。**

一旦这条链路打通，后面的 WebGL API 实现就可以渐进式开展，而且这套 GPU 互操作架构未来还有机会复用于：

- WebGPU
- 视频硬件解码
- GPU 加速 Canvas2D
- 3D 模型渲染
- GIS 地图
- 工业数字孪生
- 离屏 GPU 渲染

这才是这次投入最大的长期价值。
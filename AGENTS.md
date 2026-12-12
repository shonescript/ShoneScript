# AwAUI本机源码位置为`E:\AwAUI`，可用于参考与检索，引用时优先使用nuget包。

# AwAUI AI Agent Coding Rules (AGENTS.md / CLAUDE.md / .cursor/rules/awaui.mdc)

> Drop this file directly into your repository as `AGENTS.md`, `CLAUDE.md`, or `.cursor/rules/awaui.mdc` so Claude Code, Cursor, Codex, Windsurf, and Devin generate accurate, compile-ready pure C# AwAUI apps across Windows, macOS, Linux, Browser WebAssembly, Android, iOS, and HarmonyOS.
> Fetch latest: `curl -fsSL https://awaui.com/llms/rules.txt -o AGENTS.md`

## Recommended AI Fetch Strategy (Start Here)

Do **not** blindly download `/llms-full.txt` (~1,063 KB / ~272K tokens) unless you are building a local RAG index. Instead, load only what matches your task:

- **Always load first (system rules / AGENTS.md, ~4K tokens)**: `https://awaui.com/llms/rules.txt`
- **New modern SaaS / AI app (Shadcn + Tailwind v4)**: fetch `/llms/rules.txt` + `/llms/quickstart.txt` + `/llms/shadcn.txt`
- **New enterprise desktop / DataGrid / MVVM app (Fluent)**: fetch `/llms/rules.txt` + `/llms/quickstart.txt` + `/llms/fluent.txt`
- **Pure C# code-first UI (`AwAUIUseMarkup=false`) & 60fps zero-rebuild components**: fetch `/llms/rules.txt` + `/llms/csharp.txt`
- **Migrating an existing Avalonia 11/12 project**: fetch `/llms/rules.txt` + `/llms/migration.txt`
- **Multi-window, Android/iOS, HarmonyOS (NativeAOT), Browser WASM, OS services (notifications/tray/menus/haptics/share/deep-links), `AwAUI.Media` audio/video, or `AwAUI.WebView`**: fetch `/llms/platforms.txt`
- **Charts, Lucide icons, `AwAUI.Media` playback, headless primitives, custom drawing, or 60fps animations**: fetch `/llms/visuals.txt`
- **Single doc page as raw Markdown**: `https://awaui.com/docs/{slug}.md` (append `?locale=zh-CN` for Chinese; `/llms.txt` and `/llms-full.txt` also support `?locale=zh-CN` and `ETag`/`304`)
- **Machine-readable JSON APIs**: `/api/v1/ai/packs`, `/api/v1/components?page=1&pageSize=100`, `/api/v1/components/{slug}`, `/api/v1/samples`, `/api/v1/docs/search?q=...`

## 14 Hard Anti-Hallucination Rules (MUST Follow)

1. **Only 6 intrinsic elements exist**: `div`, `text`, `span`, `img`, `svg`, `input`. NEVER emit HTML tags like `<p>`, `<h1>`–`<h6>`, `<strong>`, `<header>`, `<main>`, `<section>`, `<ul>`, `<li>`, `<button>`, or `<a>`.
2. **`class` vs `Class` casing is strict**: Intrinsic elements (`<div>`, `<text>`, `<span>`) use lowercase `class="..."`; C#/`.awaui` components (`<Card>`, `<Button>`, `<Input>`) use PascalCase `Class="..."`.
3. **No `<LucideIcon>` component exists**: Render Lucide icons with `<Icon Document="@LucideIcons.Plus" Size="16px" />` (from `AwAUI.UI` + `AwAUI.Icons.Lucide`) or `<Svg Document="@LucideIcons.Sun" Class="..." />`.
4. **Window construction uses `WindowOptions` on `DesktopApplicationLifetime`**: NEVER write `new Window { Width = ..., Height = ... }`. Always switch on `Lifetime` (`DesktopApplicationLifetime desktop` → `desktop.MainWindow = new Window(new WindowOptions { Title = "...", Size = new Size(1240, 820) }) { Content = new App() }`, `SingleViewApplicationLifetime singleView` → `singleView.MainView = new App()`).
5. **Prevent Shadcn vs Fluent tag collisions**: Pick ONE primary visual stack per app. In Shadcn projects, add `<AwAUIMarkupBuiltInNamespaces>none</AwAUIMarkupBuiltInNamespaces>` to `.csproj` so `<Button>`, `<Slider>`, `<Calendar>`, and `<Tabs>` resolve unambiguously to `AwAUI.Shadcn`.
6. **Never use Avalonia XAML or Web/JS DOM APIs**: Do NOT emit `{Binding}`, `x:DataType`, `StackPanel.Orientation`, `StyledProperty`, `TopLevel.GetTopLevel`, `window`, `document`, or arbitrary DOM JS interop. AwAUI renders natively in pure C# (not a WebView shell); when hosting rich web widgets (ECharts, Monaco Editor), use the optional `AwAUI.WebView` host with `AutoFreezeOnOverlay = true` (see `https://awaui.com/docs/concepts/custom-controls.md`).
7. **Immutable updates for reactive collections**: When mutating `State<List<T>>`, replace the reference via `_items.Update(list => ...)` instead of calling `list.Add(...)` in place.
8. **Always put `@key` on `@foreach` items**: Every loop rendering components or interactive rows MUST supply a stable `@key="item.Id"`.
9. **Shared primitive enums**: Import `@using AwAUI.Controls.Primitives` in `_Imports.awaui` whenever using `Side`, `Orientation`, or `Direction`.
10. **Two-way binding & controlled props**: Intrinsic `<input>` supports `@bind="_draft"` (`State<string>`); Shadcn components expose `Value`/`ValueChanged`, `Checked`/`CheckedChanged`, `Open`/`OpenChanged`, `Pressed`/`PressedChanged` supporting `@bind-Value` / explicit callbacks.
11. **NativeAOT / Trim-safe by default**: `.awaui` compiles at build time via Roslyn source generation. Avoid `System.Reflection` or dynamic `Type.GetType` so `<PublishAot>true</PublishAot>` works cleanly on desktop and HarmonyOS.
12. **Clean host separation**: Keep shared UI (`MyApp`) decoupled from host heads (`MyApp.Desktop`, `MyApp.Browser`, `MyApp.Android`, `MyApp.iOS`, `MyApp.HarmonyOS`). Attach built-in F12 DevTools in desktop `Program.cs` with `DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine)`.
13. **High-Performance Zero-Rebuild Components**: NEVER mutate `State<T>.Value` inside 16ms `UIClock.Schedule` loops or `OnPointerMove` handlers. Hold `Ref<Element>` and call `Element.SetStyleOverride` / `SetStyleOverrides` for 60fps transforms/opacity, use `UIRoot.RequestAfterLayout` for zero-frame-flash FLIP layout animations, read `State<T>.Peek()` outside `Build()`, call `DrawingSurfaceElement.InvalidatePaint()` for custom vector canvases, and dispose all timers in `OnUnmount()`. See `https://awaui.com/docs/concepts/high-performance-components.md`.
14. **Use Nullable `AwAUI.Platform` & `AwAUI.Media` APIs (NEVER Hallucinate WPF/WinForms/MAUI/Avalonia OS APIs)**: Do NOT emit `OpenFileDialog`, `SaveFileDialog`, `NotifyIcon`, `MessageBox.Show`, `MediaElement`, `Microsoft.Maui.Essentials`, or `TopLevel.StorageProvider`. Always query nullable AwAUI abstractions (`Root?.Input.Clipboard`, `Root?.StorageProvider`, `Root?.Launcher`, `platform.Notifications`, `platform.GetService<TrayIconProvider>()`, `platform.GetService<NativeMenuBar>()`, `IHapticsService`, `IShareService`, `IAppActivationService`, `ISystemBarsService`, `IBackButtonService`) and `AwAUI.Media` (`UseMedia()`, `<Video>`, `<Audio>`, `AudioPlayer`, `MediaController`), null-check gracefully for unsupported targets, and use `AwAUI.Headless` test doubles in CI. See `https://awaui.com/docs/concepts/platform-services.md`.

## Cross-Platform OS, Mobile & Media API Quick Lookup (Source-Verified)

| Capability | Primary Contract & Entrypoint | Key Methods / Properties | Raw Doc |
|---|---|---|---|
| **Clipboard** | `AwAUI.Platform.Clipboard` (`Root?.Input.Clipboard` / `platform.Clipboard`) | `GetTextAsync()`, `SetTextAsync(text)`, `GetHtmlAsync()`, `GetImageAsync()`, `SetImageAsync(bmp)`, `SetFilesAsync(files)`, `ClearAsync()` | `https://awaui.com/docs/concepts/platform-services.md` |
| **File & Folder Pickers** | `StorageProvider` (`Root?.StorageProvider` / `platform.StorageProvider`) | `OpenFileAsync(opts)`, `OpenFilesAsync(opts)`, `SaveFileAsync(opts)`, `OpenFolderAsync(opts)` → `StorageFile.OpenReadAsync()` / `OpenWriteAsync()` | `https://awaui.com/docs/concepts/platform-services.md` |
| **URI / File Launcher** | `Launcher` (`Root?.Launcher` / `platform.Launcher`) | `CanLaunchUri(uri)`, `LaunchUriAsync(uri)`, `LaunchFileAsync(file)`, `LaunchFolderAsync(folder)` | `https://awaui.com/docs/concepts/platform-services.md` |
| **System Notifications** | `NotificationService` (`platform.Notifications` / `window.Notifications`) | `Capabilities`, `RegisterChannelAsync(ch)`, `GetPermissionAsync()`, `RequestPermissionAsync()`, `ShowAsync(NotificationRequest)`, `CloseAsync(id)`, `Activated` / `Dismissed` | `https://awaui.com/docs/concepts/platform-services.md` |
| **Native Menu Bar** | `NativeMenuBar` (`platform.GetService<NativeMenuBar>()` macOS / `window.GetFeature<NativeMenuBar>()`) | `NativeMenu`, `NativeMenuItem` (`Gesture`, `IsChecked`, `Submenu`, `Role`), `NotifyChanged()` | `https://awaui.com/docs/concepts/platform-services.md` |
| **System Tray Icon** | `TrayIconProvider` (`platform.GetService<TrayIconProvider>()?.Create()`) | `TrayIcon` (`Icon`, `ToolTip`, `Title`, `IsTemplateIcon`, `Menu`, `ClickBehavior`, `Clicked`, `IsVisible`, `Dispose()`); pair with `ShutdownMode.OnExplicitShutdown` | `https://awaui.com/docs/concepts/platform-services.md` |
| **Displays & HiDPI** | `Screens` (`platform.Screens` / `window.Screens`) | `All`, `Primary`, `FromPoint(pt)`, `FromWindow(win)`, `Screen` (`Bounds`, `WorkingArea`, `Scaling`, `IsPrimary`), `Changed` | `https://awaui.com/docs/concepts/platform-services.md` |
| **OS Preferences & A11y** | `PlatformSettings`, `IAppearancePreference`, `IReducedMotionPreference`, `AccessibilityBridge` | `PrefersDark`, `PrefersReducedMotion`, `AccentColor`, `HighContrast`, `FontScale`, `PrimaryPointerCapability` (`Fine`/`Coarse`), `WindowImpl.Accessibility` | `https://awaui.com/docs/concepts/platform-services.md` |
| **Mobile Services** | `IHapticsService`, `IShareService`, `IAppActivationService`, `ISystemBarsService`, `IBackButtonService` | `Perform(HapticFeedbackKind)`, `ShareAsync(ShareRequest)`, `InitialActivation`/`Activated` (Deep Links), `SetStatusBarStyle(SystemBarStyle)`, `BackRequested`, `WindowImpl.SafeAreaInsets` | `https://awaui.com/docs/mobile.md` |
| **Audio & Video** | `AwAUI.Media` + `AwAUI.Media.Desktop` (`.UseMedia()`) / `Win32`/`MacOS`/`Linux`/`Android`/`iOS`/`HarmonyOS` | `<Video Source="..." ShowControls="true" />`, `<Audio>`, `AudioPlayer`, `MediaController` (`Open`/`Play`/`Pause`/`Seek`/`Volume`/`PlaybackRate`), `MediaSource.FromUri`/`FromFile`/`FromStream`, `HeadlessMediaBackend` | `https://awaui.com/docs/concepts/media-playback.md` |
| **Multi-Window & Chrome** | `Window`, `WindowOptions`, `IWindowChrome`, `WindowManager` | `ShowDialogAsync<T>(owner)`, `WindowDecorations.None`, `BeginDragResize`, `WindowCapabilities`, `RequestAttention`, `ClosingRequested` | `https://awaui.com/docs/concepts/multi-window.md` |
| **Input, IME & Drag-Drop** | `PointerEvent`, `KeyEvent`, `TextInputMethod`, `ITextInputClient`, `DragSource`, `DataTransfer` | `SetPointerCapture`/`ReleasePointerCapture`, `PhysicalKey`/`KeyValues`, `TextInputContentType`, `DragSource.StartDragAsync(data, effects)`, `IWindowDragDropEvents` | `https://awaui.com/docs/concepts/input-events.md` |
| **7-Platform Host Heads** | Desktop / Browser / Android / iOS / HarmonyOS / Headless | `AwAppBuilder.Create().UsePlatformDetect()`, `BrowserPlatform.CreateAsync()`, `AwAUIAndroidActivity`, `IosApplication.Run(...)`, `AwAUI.HarmonyOS` (`libAwAUIApp.so`), `HeadlessPlatform` (CI test doubles) | `https://awaui.com/docs/platforms.md` |

## Quick Product Starter (100% Source-Verified Golden Blueprints)

### 1. Choose Your Stack
- **Modern App / SaaS / AI UI (Recommended)**: `AwAUI.Shadcn` + `AwAUI.Tailwind` + `AwAUI.Icons.Lucide` (+ optional `AwAUI.Charts`). Set `<AwAUIMarkupBuiltInNamespaces>none</AwAUIMarkupBuiltInNamespaces>` in `.csproj` and call `ShadcnTheme.Register()` in `Application.Initialize()`.
- **Classic Desktop / DataGrid / Avalonia-style MVVM**: `AwAUI.Controls` + `AwAUI.Controls.DataGrid` + `AwAUI.Themes.Fluent` + `AwAUI.Mvvm`. Register `.ConfigureHost(host => host.UseFluentTheme())` in `Program.cs`.
- **Pure C# Code-First UI (No `.awaui` files)**: Set `<AwAUIUseMarkup>false</AwAUIUseMarkup>` and override `Component.Build()` with object-initializer `Node` trees (see `https://awaui.com/docs/csharp/code-first-ui.md`).
- **Cross-stack assets**: `AwAUI.Charts`, `AwAUI.Icons.Lucide` (`Icon` + `LucideIcons.*`), `AwAUI.Controls.Primitives`, and optional `AwAUI.WebView` (for ECharts/Monaco) work cleanly in both stacks.

### 2. Verified `.csproj` + `_Imports.awaui` (Shadcn Stack)
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <RootNamespace>MyApp</RootNamespace>
    <!-- Disables AwAUI.Controls built-in tag namespace so <Button>/<Slider>/<Tabs> resolve to AwAUI.Shadcn -->
    <AwAUIMarkupBuiltInNamespaces>none</AwAUIMarkupBuiltInNamespaces>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="AwAUI.Shadcn" Version="0.2.0" />
    <PackageReference Include="AwAUI.Tailwind" Version="0.2.0" />
    <PackageReference Include="AwAUI.Icons.Lucide" Version="0.2.0" />
  </ItemGroup>
</Project>
```

> Note: Inside an AwAUI `v0.2` source checkout (before all composition/meta packages are published on NuGet.org; see `https://awaui.com/docs/getting-started.md`), add `<AwAUIUseDesktop>true</AwAUIUseDesktop>` and use `<ProjectReference>` to `src/AwAUI.*` projects.

`_Imports.awaui`:
```razor
@using AwAUI.Controls.Primitives
@using AwAUI.Shadcn
@using AwAUI.Icons.Lucide
@using AwAUI.UI
@using AwAUI.Svg
```

### 3. Verified `Program.cs` & Cross-Platform `Application` Bootstrap
```csharp
using System;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

bool preferGpu = Array.IndexOf(args, "--software") < 0;
bool openDevTools = Array.IndexOf(args, "--devtools") >= 0;

return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(preferGpu)
    .UseDefaultTextEngine()
    .ConfigureHost((host, ctx) =>
    {
        var panel = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
        if (openDevTools) panel.Open();
    })
    .Run<MyApplication>(args);

public sealed class MyApplication : Application
{
    public override void Initialize() => ShadcnTheme.Register();

    public override void OnFrameworkInitializationCompleted()
    {
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "My AwAUI Product",
                    Size = new Size(1240, 820),
                })
                {
                    Content = new App(),
                };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new App();
                break;
        }
    }
}
```

### 4. Verified Single-File `.awaui` Component (`App.awaui`)
```razor
@using System
@using System.Collections.Generic
@using AwAUI.Shadcn
@using AwAUI.Icons.Lucide
@using AwAUI.UI

<div class="flex h-full flex-col gap-6 bg-background p-8 text-foreground">
    <div class="flex items-center justify-between">
        <text class="text-2xl font-semibold">@_title.Value</text>
        <Badge Variant="BadgeVariant.Secondary">Total: @_items.Value.Count</Badge>
    </div>
    <Card Class="max-w-lg">
        <CardHeader>
            <CardTitle>Quick Task</CardTitle>
            <CardDescription>Pure C# reactive State&lt;T&gt; + Tailwind v4 + NativeAOT</CardDescription>
        </CardHeader>
        <CardContent Class="flex flex-col gap-4">
            <Input Value="@_draft.Value" ValueChanged="v => _draft.Value = v ?? string.Empty" Placeholder="Enter task title..." />
            <div class="flex items-center gap-2">
                <Button Variant="ButtonVariant.Default" @onclick="AddTask">
                    <Icon Document="@LucideIcons.Plus" Size="16px" /> Add Task
                </Button>
                <Button Variant="ButtonVariant.Outline" @onclick="ClearAll">Clear</Button>
            </div>
            <div class="flex flex-col gap-2">
                @foreach (var item in _items.Value)
                {
                    <div @key="item.Id" class="flex items-center justify-between rounded-md border border-border px-3 py-2">
                        <text class="text-sm">@item.Title</text>
                    </div>
                }
            </div>
        </CardContent>
    </Card>
</div>

@code {
    sealed record TaskItem(Guid Id, string Title);

    readonly State<string> _title = new("AwAUI Workspace");
    readonly State<string> _draft = new(string.Empty);
    readonly State<List<TaskItem>> _items = new(new List<TaskItem>());

    void AddTask()
    {
        var title = _draft.Value.Trim();
        if (title.Length == 0) return;
        _items.Update(list => [new TaskItem(Guid.NewGuid(), title), ..list]);
        _draft.Value = string.Empty;
    }

    void ClearAll() => _items.Value = new List<TaskItem>();
}
```

## Verified Component Quick Lookup (48 Families)

| Component | Stack | Package | Verified Snippet | Raw Doc |
|---|---|---|---|---|
| **ScrollViewer & Built-in Elements** | Core | `AwAUI.UI` | `<div class="flex flex-col gap-3 overflow-y-auto h-full"><text class="font-semibold">Hello AwAUI</text></div>` | `/docs/layout.md` |
| **Headless Primitives (Focus, Popper, Layer, Virtualizer)** | Core | `AwAUI.Controls` | `<FocusScope TrapFocus="true"><DismissableLayer OnDismiss="Close">...</DismissableLayer></FocusScope>` | `/docs/controls/primitives/focus-scope.md` |
| **Fluent Buttons (Button, SplitButton, DropDownButton)** | Fluent | `AwAUI.Controls` | `<Button IsAccent="true" @onclick="OnApply">Apply</Button>` | `/docs/controls/fluent/buttons.md` |
| **DataGrid** | Fluent | `AwAUI.Controls.DataGrid` | `<DataGrid Items="@_rows" AutoGenerateColumns="true" CanUserSortColumns="true" />` | `/docs/controls/fluent/datagrid.md` |
| **ListBox, TreeView, ItemsControl & ItemsRepeater** | Fluent | `AwAUI.Controls` | `<TreeView Items="@_nodes" />` | `/docs/controls/fluent/listbox-treeview.md` |
| **TreeDataGrid** | Fluent | `AwAUI.Controls.DataGrid` | `<TreeDataGrid Source="@_treeSource" />` | `/docs/controls/fluent/treedatagrid.md` |
| **InfoBar, ProgressBar, ProgressRing, Expander & ToolTip** | Fluent | `AwAUI.Controls` | `<InfoBar Severity="InfoBarSeverity.Success" Title="Build succeeded" IsOpen="true" />` | `/docs/controls/fluent/infobar-progress.md` |
| **ComboBox, DatePicker, CalendarDatePicker & TimePicker** | Fluent | `AwAUI.Controls` | `<ComboBox Items="@_themes" SelectedItem="@_selectedTheme" />` | `/docs/controls/fluent/combobox-autocomplete.md` |
| **TextBox, MaskedTextBox, NumericUpDown & AutoCompleteBox** | Fluent | `AwAUI.Controls` | `<NumericUpDown Value="@_port" Minimum="1024" Maximum="65535" />` | `/docs/controls/fluent/textbox.md` |
| **DockPanel, RelativePanel, GridSplitter, Viewbox & Canvas** | Fluent | `AwAUI.Controls` | `<DockPanel><Border Dock="Top">Toolbar</Border><Content>Workspace</Content></DockPanel>` | `/docs/controls/fluent/panels.md` |
| **TabControl, SplitView, Menu & MenuFlyout** | Fluent | `AwAUI.Controls` | `<SplitView IsPaneOpen="true"><Pane>...</Pane><Content>...</Content></SplitView>` | `/docs/controls/fluent/splitview-tabcontrol.md` |
| **Button** | Shadcn | `AwAUI.Shadcn` | `<Button Variant="ButtonVariant.Default" Size="ButtonSize.Default" @onclick="OnSave">Save changes</Button>` | `/docs/controls/shadcn/button.md` |
| **ButtonGroup** | Shadcn | `AwAUI.Shadcn` | `<ButtonGroup><Button Variant="ButtonVariant.Outline">Day</Button><Button Variant="ButtonVariant.Outline">Week</Button></ButtonGroup>` | `/docs/controls/shadcn/button.md` |
| **Toggle & ToggleGroup** | Shadcn | `AwAUI.Shadcn` | `<Toggle @bind-Pressed="_bold" Variant="ToggleVariant.Outline">Bold</Toggle>` | `/docs/controls/shadcn/toggle-group.md` |
| **AI Chat (Bubble, Message, Attachment, Questionnaire)** | Shadcn | `AwAUI.Shadcn` | `<MessageScroller><Message Role="assistant"><Bubble>Hello from AwAUI!</Bubble></Message></MessageScroller>` | `/docs/controls/shadcn/bubble-message.md` |
| **Table & DataTable** | Shadcn | `AwAUI.Shadcn` | `<DataTable Columns="@_columns" Data="@_rows" />` | `/docs/controls/shadcn/data-table.md` |
| **Accordion, Collapsible & Carousel** | Shadcn | `AwAUI.Shadcn` | `<Accordion Type="AccordionType.Single"><AccordionItem Value="q1"><AccordionTrigger>Is AwAUI WebView?</AccordionTrigger><AccordionContent>No, 100% pure C#.</AccordionContent></AccordionItem></Accordion>` | `/docs/controls/shadcn/accordion-carousel.md` |
| **Badge & Avatar** | Shadcn | `AwAUI.Shadcn` | `<Badge Variant="BadgeVariant.Secondary">NativeAOT</Badge>` | `/docs/controls/shadcn/badge-avatar.md` |
| **CodeBlock & Kbd** | Shadcn | `AwAUI.Shadcn` | `<KbdGroup><Kbd>⌘</Kbd><Kbd>K</Kbd></KbdGroup>` | `/docs/controls/shadcn/code-block.md` |
| **Alert & Sonner (Toast)** | Shadcn | `AwAUI.Shadcn` | `<Alert Variant="AlertVariant.Default"><AlertTitle>NativeAOT Ready</AlertTitle><AlertDescription>Zero runtime reflection.</AlertDescription></Alert>` | `/docs/controls/shadcn/progress-skeleton.md` |
| **Progress, Skeleton & Spinner** | Shadcn | `AwAUI.Shadcn` | `<Progress Value="68" Class="w-64" />` | `/docs/controls/shadcn/progress-skeleton.md` |
| **Calendar & DatePicker** | Shadcn | `AwAUI.Shadcn` | `<DatePicker @bind-Value="_releaseDate" Placeholder="Pick a date" />` | `/docs/controls/shadcn/calendar-datepicker.md` |
| **Checkbox & RadioGroup** | Shadcn | `AwAUI.Shadcn` | `<Checkbox @bind-Checked="_agreed" />` | `/docs/controls/shadcn/checkbox.md` |
| **Combobox** | Shadcn | `AwAUI.Shadcn` | `<Combobox Items="@_frameworks" @bind-Value="_selected" Placeholder="Search stack..." />` | `/docs/controls/shadcn/combobox.md` |
| **Form, Field & Label** | Shadcn | `AwAUI.Shadcn` | `<Field><Label For="name">Project name</Label><Input Id="name" @bind-Value="_name" /></Field>` | `/docs/controls/shadcn/form-validation.md` |
| **Input & InputGroup** | Shadcn | `AwAUI.Shadcn` | `<Input @bind-Value="_email" InputType="email" Placeholder="you@awaui.com" />` | `/docs/controls/shadcn/input.md` |
| **InputOTP** | Shadcn | `AwAUI.Shadcn` | `<InputOTP MaxLength="6" @bind-Value="_code" />` | `/docs/controls/shadcn/input-otp.md` |
| **Select & NativeSelect** | Shadcn | `AwAUI.Shadcn` | `<Select @bind-Value="_target"><SelectTrigger><SelectValue Placeholder="Select target" /></SelectTrigger><SelectContent><SelectItem Value="desktop">Desktop</SelectItem><SelectItem Value="harmony">HarmonyOS</SelectItem></SelectContent></Select>` | `/docs/controls/shadcn/select.md` |
| **Slider** | Shadcn | `AwAUI.Shadcn` | `<Slider Min="0" Max="100" Step="5" @bind-Value="_volume" />` | `/docs/controls/shadcn/slider.md` |
| **Switch** | Shadcn | `AwAUI.Shadcn` | `<Switch @bind-Checked="_darkMode" Size="SwitchSize.Default" />` | `/docs/controls/shadcn/switch.md` |
| **Textarea** | Shadcn | `AwAUI.Shadcn` | `<Textarea @bind-Value="_notes" Placeholder="Write release notes..." Class="min-h-24" />` | `/docs/controls/shadcn/textarea.md` |
| **Card** | Shadcn | `AwAUI.Shadcn` | `<Card Class="w-96"><CardHeader><CardTitle>Deployments</CardTitle><CardDescription>Production targets</CardDescription></CardHeader><CardContent><text>All healthy</text></CardContent></Card>` | `/docs/controls/shadcn/card.md` |
| **Empty & Item** | Shadcn | `AwAUI.Shadcn` | `<Empty><EmptyTitle>No projects yet</EmptyTitle><EmptyDescription>Create your first AwAUI app.</EmptyDescription></Empty>` | `/docs/controls/shadcn/card.md` |
| **Resizable** | Shadcn | `AwAUI.Shadcn` | `<ResizablePanelGroup><ResizablePanel>Sidebar</ResizablePanel><ResizableHandle /><ResizablePanel>Editor</ResizablePanel></ResizablePanelGroup>` | `/docs/controls/shadcn/resizable.md` |
| **ScrollArea** | Shadcn | `AwAUI.Shadcn` | `<ScrollArea Class="h-72 rounded-md border p-4">...</ScrollArea>` | `/docs/controls/shadcn/scroll-area.md` |
| **Separator & AspectRatio** | Shadcn | `AwAUI.Shadcn` | `<Separator Orientation="SeparatorOrientation.Horizontal" Class="my-4" />` | `/docs/controls/shadcn/card.md` |
| **Sidebar** | Shadcn | `AwAUI.Shadcn` | `<Sidebar><SidebarHeader>Workspace</SidebarHeader><SidebarContent>...</SidebarContent></Sidebar>` | `/docs/controls/shadcn/sidebar.md` |
| **Command** | Shadcn | `AwAUI.Shadcn` | `<Command><CommandInput Placeholder="Type a command..." /><CommandList><CommandItem OnSelect="OpenDocs">Open Docs</CommandItem></CommandList></Command>` | `/docs/controls/shadcn/command.md` |
| **DropdownMenu & ContextMenu** | Shadcn | `AwAUI.Shadcn` | `<DropdownMenu><DropdownMenuTrigger><Button>Actions</Button></DropdownMenuTrigger><DropdownMenuContent><DropdownMenuItem>Duplicate</DropdownMenuItem></DropdownMenuContent></DropdownMenu>` | `/docs/controls/shadcn/dropdown-context-menu.md` |
| **NavigationMenu, Menubar & Breadcrumb** | Shadcn | `AwAUI.Shadcn` | `<Breadcrumb><BreadcrumbList><BreadcrumbItem><BreadcrumbLink Href="/">Home</BreadcrumbLink></BreadcrumbItem></BreadcrumbList></Breadcrumb>` | `/docs/controls/shadcn/breadcrumb-pagination.md` |
| **Tabs** | Shadcn | `AwAUI.Shadcn` | `<Tabs DefaultValue="overview"><TabsList><TabsTrigger Value="overview">Overview</TabsTrigger><TabsTrigger Value="code">Code</TabsTrigger></TabsList><TabsContent Value="overview">...</TabsContent></Tabs>` | `/docs/controls/shadcn/tabs.md` |
| **Dialog & AlertDialog** | Shadcn | `AwAUI.Shadcn` | `<Dialog @bind-Open="_open"><DialogContent><DialogHeader><DialogTitle>Confirm deploy</DialogTitle></DialogHeader><DialogFooter><Button @onclick="Confirm">Deploy</Button></DialogFooter></DialogContent></Dialog>` | `/docs/controls/shadcn/dialog.md` |
| **Popover, HoverCard & Tooltip** | Shadcn | `AwAUI.Shadcn` | `<Tooltip><TooltipTrigger><Button Size="ButtonSize.Icon">?</Button></TooltipTrigger><TooltipContent>Press F12 for DevTools</TooltipContent></Tooltip>` | `/docs/controls/shadcn/popover-tooltip.md` |
| **Sheet & Drawer** | Shadcn | `AwAUI.Shadcn` | `<Sheet @bind-Open="_inspectorOpen"><SheetContent><SheetHeader><SheetTitle>Inspector</SheetTitle></SheetHeader></SheetContent></Sheet>` | `/docs/controls/shadcn/sheet-drawer.md` |
| **BarChart** | Charts | `AwAUI.Charts` | `<BarChart Series="@_sales" Categories="@_months" Mode="BarChartMode.Grouped" ShowValueLabels="true" />` | `/docs/controls/charts/bar-chart.md` |
| **LineChart** | Charts | `AwAUI.Charts` | `<LineChart Series="@_metrics" Smooth="true" ShowGridLines="true" />` | `/docs/controls/charts/line-chart.md` |
| **PieChart** | Charts | `AwAUI.Charts` | `<PieChart Slices="@_distribution" InnerRadiusRatio="0.55f" />` | `/docs/controls/charts/pie-chart.md` |
| **Icon & LucideIcons** | Icons | `AwAUI.Icons.Lucide` | `<Icon Document="@LucideIcons.Search" Size="18px" Label="Search" />` | `/docs/controls/icons/lucide-icon.md` |

## Verification Loop (Run Before Finishing)

```sh
awaui check                         # Fast .awaui markup + CSS diagnostics
dotnet build                        # Compile Roslyn-generated .awaui components
dotnet test                         # Run AwAUI.Headless UI interaction tests
dotnet run -- --devtools            # Launch desktop host with built-in F12 DevTools
```

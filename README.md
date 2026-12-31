# RgbLite — 二次开发与 AI Agent 上下文说明文档

> 本文件供开发者与各类 AI 编程工具（Cursor / Claude Code / Codex / Antigravity 等）快速理解 `RgbLite` 的整体架构、编译方式、硬件协议、存储格式、UI 规范与安全红线。

---

## 1. 项目定位与核心特点

`RgbLite` 是一款替代 SignalRGB 的**超轻量级原生 Windows 11 RGB 灯光同步中枢**：
- **技术栈**：Windows 系统内置 `.NET Framework 4.8` WPF + 原生 Win11 DWM Mica 材质 + 自研 Fluent Design 样式 + WebView2 渲染引擎（无 `.NET 8/9` 依赖、无 WinUI 3、无第三方硬件库）。
- **体积与内存**：主程序 `RgbLite.exe` 约 **360 KB**；纯色/关灯模式下延迟不启动 WebView2（常驻约 ~20 MB），动态 HTML 灯效模式下托盘后台流畅运行。
- **完全解耦的硬件插件架构**：`RgbLite.exe` 宿主本身**零硬编码任何具体硬件协议**，所有外设驱动放在 `Plugins\*.cs`，启动时使用 `CSharpCodeProvider` 内存热编译加载。
- **原生兼容 SignalRGB 生态**：直接渲染 SignalRGB HTML 灯效（`320×200` 逻辑画布）、支持导入 SignalRGB 注册表设备与社区标准 `Components\*.json` 组件模型。

---

## 2. 编译与验证命令（必读！）

### 2.1 编译器与语法限制
- 本机通过系统内置 **`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`** 编译（目标 `.NET Framework 4.8`，`x64`）。
- **严禁使用 C# 6+ 语法**：只能使用 **C# 5** 语法！禁止 `$""` 字符串插值、`?.` 空传播、表达式体属性/方法（`=>` 仅用于 lambda）、`nameof(...)`、模式匹配、局部函数、目标类型 `new()`、`var` 元组等。

### 2.2 编译主程序 `RgbLite.exe`
在 `RgbLite\` 目录下使用 Windows PowerShell 执行（若 `RgbLite.exe` 正在运行触发写锁 `CS0016`，脚本会先将其安全重命名为 `RgbLite.old_*.exe`）：

```powershell
Set-Location 'd:\Development\Antigravity_Workspace\RGB\RgbLite'

if (Test-Path 'RgbLite.exe') {
    try {
        $fs = [System.IO.File]::Open('RgbLite.exe', 'Open', 'Write', 'None')
        $fs.Close()
    } catch {
        $bak = 'RgbLite.old_' + (Get-Date -Format 'HHmmss') + '.exe'
        Rename-Item 'RgbLite.exe' $bak -Force
    }
}

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

& $csc /nologo /target:winexe /platform:x64 /optimize+ `
  /win32manifest:app.manifest /win32icon:rgblite.ico /out:RgbLite.exe `
  /r:"$wpf\PresentationFramework.dll" /r:"$wpf\PresentationCore.dll" /r:"$wpf\WindowsBase.dll" `
  /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
  /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.Wpf.dll `
  App.cs DeviceManagerWindow.cs ThemeManager.cs ColorPickerDialog.cs `
  SignalRgbLayout.cs EffectCatalog.cs RgbSettingsStore.cs `
  HidDeviceTransport.cs DeviceManager.cs KeyboardReactiveMonitor.cs
```

### 2.3 验证外部驱动插件 `Plugins\*.cs` 编译
修改任何 `Plugins\*.cs` 后，建议用以下命令预检编译（同样必须是 C# 5 语法）：

```powershell
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Get-ChildItem .\Plugins\*.cs | ForEach-Object {
    $tmp = Join-Path $env:TEMP ($_.BaseName + '_check.dll')
    & $csc /nologo /target:library /platform:x64 /out:$tmp `
      /r:.\RgbLite.exe /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll $_.FullName
    Write-Host "$($_.Name) => EXIT=$LASTEXITCODE"
    if (Test-Path $tmp) { Remove-Item $tmp -Force }
}
```

---

## 3. 源码目录与模块职责

### 3.1 宿主源码（`RgbLite\*.cs`）
| 文件 | 职责与核心类 |
| :--- | :--- |
| `App.cs` | 入口 `App` 与主窗口 `MainWindow`：3 栏 Fluent UI、WebView2 虚拟主机映射 (`https://effects.local/`)、SignalRGB JS Shim 注入、320×200 像素采样与高清 Overlay 绘制（框选/Ctrl多选/刚性平移/16:10锁定）、多套布局预设与预设联动、后台硬件分发线程 (`HardwareWorkerLoop`)、系统托盘离屏保活、休眠/唤醒与退出流程 |
| `DeviceManager.cs` | 插件接口契约（`IRgbDevice`、`IOnboardLightingDevice`、`IFixedGeometryDevice`）与 `DeviceManager`（热编译加载 `Plugins\*.cs`、固定几何组件同步、帧分发、单类设备纯色写入 `SetKindSolidColor`、休眠/唤醒调度） |
| `DeviceManagerWindow.cs` | 独立 Win11 Mica「设备管理」窗口：YICO 8 通道定位与增删改序/换模型/重载模型 JSON、内存条管理、内存「退出与睡眠行为」卡片（退出保留纯色 + 睡眠保持常亮）、内存分条板载 Flash 预览与写入、外置插件组件管理 |
| `HidDeviceTransport.cs` | 通用 Win32 HID 传输封装（`SetupAPI` + `hid.dll`）：支持按 `VID/PID/路径子串/UsagePage/Usage/minFeatureReportLen` 精准枚举打开（基于 `HidP_GetCaps`），支持异步超时 `WriteReport`/`ReadReport` 及 `SendFeatureReport`/`GetFeatureReport` |
| `KeyboardReactiveMonitor.cs` | 按需启停的全局键盘联动监听：基于 Windows Raw Input (`RIDEV_INPUTSINK` + `WM_INPUT`)，无输入延迟、不拦截按键、托盘后台可用、自动过滤长按连发；内置 `LeobogHI8` 65×25 错位键位表，实时按画布变换映射到 `320×200` 调用 `onCanvasTapped(x, y)` |
| `SignalRgbLayout.cs` | 3 层持久化模型（`LedComponent`、`DeviceConfigFile`、`CanvasLayoutFile`、`ChassisLayout`）、标准 SignalRGB `Components\*.json` 读写 (`ComponentLibrary`)、SignalRGB 注册表导入（含同名模型冲突策略 `ModelConflictPolicy`）、便携整包导出/导入 (`RgbPortableConfig`, `.rgblite.json`) |
| `EffectCatalog.cs` | 递归扫描 `EffectsFolder` 下的 `.html` 灯效，解析 SignalRGB `<meta property>` 参数定义（color/number/boolean/combobox），并附加内置「纯色」与「一键关灯」 |
| `RgbSettingsStore.cs` | `RgbAppSettings` (`settings.json`，含相对路径 `Effects` 解析、退出纯色与睡眠常亮配置)、`EffectPreset` & `PresetStore` (`presets.json`，支持绑定布局 ID)、`LayoutPreset` & `LayoutPresetStore` (`layouts.json`)、`RgbAutoStartManager`（计划任务自启） |
| `ThemeManager.cs` | Win11 原生 DWM Mica 背景 (`DWMWA_SYSTEMBACKDROP_TYPE=2`)、深浅色与系统强调色实时读取与热切换、完整 Fluent Design 控件模板（Button/Toggle/Slider/ComboBox/TextBox/ScrollBar/ListBoxItem） |
| `ColorPickerDialog.cs` | 独立 Win11 Mica 调色盘窗口 (`FluentColorPickerWindow`)：HSV 饱和度/明度色盘 + 色相条 + HEX/RGB 实时双向同步 |
| `app.manifest` | UAC `requireAdministrator` 清单（ENE 内存走 PawnIO 需要管理员权限）与 DPI/Win11 兼容性声明 |

### 3.2 外置硬件驱动插件（`RgbLite\Plugins\`）
| 文件 | 硬件设备 | 通信方式与协议摘要 |
| :--- | :--- | :--- |
| `YicoDriver.cs` | YICO 08 ELITE 控制器 | USB HID (`VID 0x1368`, `PID 0x6077/6078/6079`)，8 通道，单通道上限 132 灯，总上限 1024 灯 |
| `EneRamDriver.cs` | 光威 DDR5 内存 ×2 (ENE V2) | Intel PCH SMBus `0x71`/`0x73`（官方签名 PawnIO + `Modules\SmbusI801.bin`）；每条 8 灯，颜色顺序 **R, B, G**，~15 FPS 节流（65ms）；直控 `0x8020=1` + `0x8100`；实现 `IOnboardLightingDevice` 支持分条独立预览/写板载 Flash (`0x80A0=0xAA`)；唤醒时 `OnResume` 自动重申直控模式 |
| `LeobogHI8Driver.cs` | LeobogHI8 75% 旋钮键盘 | USB HID (`VID 0x258A`, `PID 0x010C`, `MI_01`, `UsagePage 0xFF00`, `Usage 0x0001`, **`FeatLen >= 520`**)；520 字节 Feature Report（帧头 `06 08 00 00 01 00 7A 01` + 90×RGB）；实现 `IFixedGeometryDevice` 内置 80 键精确错位布局（`65×25`，空灯标 `(0,0)`） |
| `MchoseMagDockDriver.cs` | MCHOSE MagDock 充电底座 | USB HID (`VID 0x3837`, `PID 0x1012`, `UsagePage 0xFF00`, `Usage 0x0001`, 65 字节 Output Report)；官方 M HUB `base-dock-rgb` 协议：`CMD 0x07` 捕获原状态、`CMD 0x27` 进/退 LightSync、`CMD 0x29` 实时推 12×RGB（最高 20 FPS，纯内存不写 Flash，退出/休眠自动恢复原灯效） |
| `GigabyteGpuDriver.cs` | 技嘉 RTX 5060 Ti GAMING OC 16G 显卡 | 系统自带 `nvapi64.dll`（零外部 DLL），GPU 内部 I2C `port=1`、7-bit 地址 `0x75 (0xEA)` 官方 `LedEx` 协议；默认严格锁定实测型号（`PCI 2D0410DE` / `SUBSYS 41911458` + 官方三家 Holtek/Nuvoton/Sonix 固件 + SSID `0x4191` 全校验通过才发帧，自动适配 64B 定长与变长），日常同步发纯内存 `Sync [0x16, 0x01, 0x00, 0x06, 0x00, R, G, B]`（~20 FPS 节流 + 静态帧去重）；实现 `IOnboardLightingDevice` 支持设备管理中纯内存预览与二次确认写入开机默认 Flash (`0x13 0x01`)，退出自动纯内存恢复板载灯效 |
| `ExampleHidDevice.cs.template` | 插件开发示例模板 | 供新增 HID 硬件驱动参考，后缀为 `.template`，运行时不会被编译加载 |

---

## 4. 数据存储架构（完全便携，零注册表写入）

所有配置文件均位于当前运行的 `RgbLite.exe` 同级目录：

1. **`Components\*.json`**（层 1 · 硬件灯珠几何）：100% 兼容 SignalRGB 组件模型格式（`Width / Height / LedCount / LedCoordinates / LedMapping`）。
2. **`devices.json`**（层 2 · 硬件接线与通道）：记录各设备的 `Id / Name / Kind / Channel / SmbusAddr / ModelFile / LedCount / Brightness / Enabled`。
3. **`layout.json`**（层 3 · 当前生效画布）：仅记录每个组件 ID 在 `320×200` 画布上的 `X / Y / Scale / Rotation / Flipped`。
4. **`layouts.json`**：多套命名画布布局预设（与 `devices.json` / `Components\` 解耦，可一键热切不重载 WebView2）。
5. **`presets.json`**：收藏的灯效预设（含灯效路径、所有参数键值、亮度、帧率，以及可选绑定的 `LayoutPresetId` 实现一键双切）。
6. **`settings.json`**：全局设置。默认 `"EffectsFolder": "Effects"`（支持相对路径自动解析到 `RgbLite.exe` 同级 `Effects\`，便于整包迁移）；同时保存 `RamExitSolidEnabled`、`RamExitSolidHex`、`RamKeepLitOnSleep`、`SilentStart` 等。
7. **`Effects\`**：存放 SignalRGB `.html` 灯效（每个灯效一个子目录或直接放 `.html`）。
8. **`Modules\SmbusI801.bin`**：从 PawnIO 官方发布包复制的数字签名 SMBus 内核模块，**严禁修改任何字节**。

---

## 5. 渲染、采样与交互机制

- **逻辑画布与预览比例**：
  - 所有 SignalRGB 灯效和布局坐标均基于 `320×200`（`16:10`）逻辑坐标系。
  - 中间预览容器 `viewportSlot.SizeChanged` 严格锁定 `320:200` 等比缩放，不随主窗口拉伸变形；叠加层 `<canvas id="__rgbOverlay">` 按实际像素分辨率高清绘制灯珠点、选中框与拉框选区。
- **零闪烁预设参数注入**：
  - 在灯效 HTML 脚本执行前（`AddScriptToExecuteOnDocumentCreatedAsync`），通过 `Object.defineProperty(window, propName, ...)` 锁定并注入 `<meta property>` 预设值，避免灯效源码顶部默认 `var color = ...` 覆盖导致首帧闪默认色；`DOMContentLoaded` 后解锁并触发 `on<Prop>Changed()`。
- **多 Canvas 防抢占**：
  - Hook `HTMLCanvasElement.prototype.getContext` 强制启用 `willReadFrequently: true`（2D）或 `preserveDrawingBuffer: true`（WebGL），并且禁止未挂载到 DOM 的离屏 `document.createElement('canvas')` 抢占 DOM `#exCanvas` 的采样目标（双区灯效依赖此修复）。
- **WebView2 ↔ C# 消息协议**（`OnWebMessageReceived`）：
  - `F:<base64>`：采样后的全设备 RGB 帧数据。
  - `S:<id>` / `SM:<count>`：单选 / 多选设备通知。
  - `M:<id>:<x>:<y>` / `MM:<json>`：单设备拖动 / 多选刚性整体拖动落盘。
  - `K:1` / `K:0`：检测当前灯效是否定义 `window.onCanvasTapped`，按需开启/关闭 `KeyboardReactiveMonitor`（不跑按键灯效时 Raw Input 完全注销，0% CPU 占用）。
- **托盘后台保活**：
  - 最小化到托盘时不调用 `Window.Hide()`，而是切换 `WS_EX_TOOLWINDOW` 并将窗口移至屏幕外 `(-32000, -32000)`，同时伪装 `document.hidden = false` 并以 `setTimeout` 替代 `requestAnimationFrame`，确保 WebView2 在托盘中持续流畅渲染。

---

## 6. 关联工具与发布流程

- **灯光布局可视化编辑器**：`..\LedLayoutEditor\LedLayoutEditor.exe`
  - 可直接打开并回写 `Components\*.json`、`Plugins\*.cs`（如 `LeobogHI8Driver.cs`、`MchoseMagDockDriver.cs`）与 `.js`，内置 75% 旋钮键盘模板和实体单灯高亮定位（LeobogHI8 + MagDock）。
- **精简发布包**：`..\RgbLite_Portable\`
  - 仅包含运行必需文件：`RgbLite.exe` + 3 个 WebView2 DLL + 5 个 `.json` 配置 + `Components\` + `Modules\` + `Plugins\*.cs` + `Effects\`（无宿主 `.cs` 源码与临时文件）。
- **本机日常部署目录**：`C:\Tools\RgbLite_Portable\`（Windows 计划任务 `RgbLite` 以 `--silent` 开机自启；覆盖部署时注意保留该目录 `settings.json` 中的 `"SilentStart": true`）。

---

## 7. 开发红线与常见踩坑（修改代码前必看）

1. **只写 C# 5 语法**：`csc.exe` (Framework 4.8) 不支持 C# 6+ 语法糖。
2. **`.NET 4.8 JavaScriptSerializer` 嵌套数组陷阱**：`Deserialize<Dictionary<string, object>>` 返回的 JSON 数组类型为 `System.Collections.ArrayList`，不是 `object[]`，强转必须用 `as IList`。
3. **WebView2 Airspace 遮挡**：禁止在主窗口 WebView2 上方叠加 WPF 浮层弹窗；所有弹窗必须使用独立 Win11 Mica `Owner` 窗口，内联输入条必须放在独立的 Grid Row 中（位于 `viewportSlot` 之外）。
4. **HID 多集合精确匹配**：部分外设（如 `LeobogHI8`）在同一个 `MI_01` 上暴露多个同 `UsagePage/Usage` 集合（如 `FeatLen=6` 与 `FeatLen=520`），打开设备时必须通过 `HidDeviceTransport.OpenFirst(..., minFeatureReportLen)` 精准过滤。
5. **ENE 内存硬件安全红线**：
   - 日常直控、退出保留纯色、睡眠处理均**严禁写入 Flash (`0x80A0 = 0xAA`)**，仅用户点击「写入开机默认 (Flash)」并二次确认时才允许写入。
   - 所有 SMBus 访问必须持有进程内锁 + 系统全局互斥锁 `Global\Access_SMBUS.HTP.Method`。
   - 退出/睡眠写最终纯色前，必须先停止/暂停 `HardwareWorkerLoop` 并避开 `EneRamDriver` 的 65ms SMBus 节流，防止尾帧覆盖或丢包（已在 `ExitApp()` 和 `DeviceManager.SetKindSolidColor()` 中处理）。
6. **技嘉显卡 I2C 安全红线**：`GigabyteGpuDriver.cs` 默认开启 `StrictVerifiedModelOnly = true`，必须完整通过 PCI `DevId=0x2D0410DE` + `SubVendor=0x1458` + `SubSys=0x4191` + 只读 `[0x10, 0x01]` 官方 LedEx 固件（`Holtek / Nuvoton / Sonix`）+ `[0x11, 0x01]` SSID=`0x4191` 全部校验后才允许发送任何灯光指令（换其他型号/品牌显卡自动跳过零写入）；日常同步、预览、退出恢复均**严禁调用 `0x13 0x01`（`LedSave`）**，仅在用户于设备管理点击「写入开机默认 (Flash)」并二次确认时才触发。
7. **合规性**：仅使用官方签名 PawnIO 驱动与官方签名 `Modules\*.bin`，不绕过 UAC。

---

## 8. 后续扩展方向参考

- **声音律动灯效（`engine.audio`）**：用户灯效库中有 30+ 款音频可视化灯效，均仅读取 `engine.audio.freq`（长度 200）、`engine.audio.level`（dB）、`engine.audio.density`（0~1）。后续可通过原生 Windows Core Audio **WASAPI Loopback**（COM P/Invoke，零外部 DLL）+ 轻量化 Radix-2 FFT 实现，并参考 `K:1/K:0` 机制做**按需启停**。
- **新增外设插件**：在 `Plugins\` 新增一个实现 `IRgbDevice`（固定布局外设再实现 `IFixedGeometryDevice`，支持板载灯效再实现 `IOnboardLightingDevice`）的 `.cs` 文件即可免改宿主热加载。

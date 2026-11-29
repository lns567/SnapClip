# SnapClip — 轻截剪贴板

一款专为 Windows 11/10 打造的 **极轻内存、清透简约浅色风** 桌面效率工具，将 **QQ 手感截图 + 屏幕贴图 + 融合剪贴板历史** 合二为一。

再也不用仅仅为了截图而常驻动辄数百 MB 内存的聊天软件。

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-18191C?style=flat-square)
![Framework](https://img.shields.io/badge/.NET-10%20WPF%20%2B%20Win32-E03E2D?style=flat-square)
![Dependencies](https://img.shields.io/badge/3rd--Party%20Deps-0-525866?style=flat-square)
![License](https://img.shields.io/badge/License-MIT-6E7585?style=flat-square)

---

## 界面预览（Gallery Optical 精密光学浅色风）

| 光学取景截图 & 矢量标注（`Ctrl + Alt + A`） | 画廊通栏浅色剪贴板（`Win + V` / `Alt + V`） |
| :---: | :---: |
| <img src="./docs/capture-preview.png" alt="SnapClip 截图与标注预览" width="560" /> | <img src="./docs/clipboard-preview.png" alt="SnapClip 剪贴板历史预览" width="290" /> |

---

## 核心特性

### 1. 极致轻量与低内存
- **零第三方依赖**：纯 C# / .NET 10 原生 WPF + Win32 API 构建，不套用 Electron / Chromium。
- **超低常驻内存**：托盘待机物理工作集低至 **~10 MB 以内**，程序主体不到 **300 KB**。
- **冷热分离机制**：截图窗口按需创建、关闭即销毁全屏位图并自动整理工作集；剪贴板图片原图哈希去重落盘，列表仅按需加载轻量缩略图。

### 2. QQ 手感截图 & 屏幕贴图（`Ctrl + Alt + A`）
- **无初始蒙层、零闪屏**：按下快捷键时屏幕保持 100% 原始清晰明亮，仅在鼠标悬停窗口边缘显示蓝色细框，开始框选后才优雅压暗选区外部。
- **智能窗口吸附 & 像素放大镜取色**：未拖拽时单击即选中下方窗口；11×11 实时像素放大镜显示坐标与 `HEX / RGB`，按 **`C`** 一键复制色值。
- **全套矢量标注 & 真实马赛克**：支持矩形、椭圆、箭头、画笔、真实像素块化马赛克、自动递增序号（①②③）、选区内原地文字输入；6 色 + 3 档粗细，支持 `Ctrl + Z` 撤销。
- **屏幕贴图置顶（Pin）**：按 **`T`** 在选区原位无缝钉在屏幕最上层，支持滚轮缩放、`Ctrl + 滚轮` 调透明度、右键复制/保存/二次标注、双击或 `Esc` 关闭。
- **多显示器 + 高 DPI 精准适配**：声明 `PerMonitorV2` 感知，高分屏与多屏下截图清晰无模糊、坐标不错位。

### 3. 融合剪贴板历史（`Win + V` / `Alt + V`）
- **无侵入接管 `Win + V`**：通过 Win32 低级键盘钩子（`WH_KEYBOARD_LL`）接管 `Win + V` 且自动抑制开始菜单误弹；退出软件自动恢复系统原版，托盘右键可随时开关（同时提供 `Alt + V` 备用键）。
- **静默记录与持久化**：自动捕获文字、图片（包含每次截图）和文件路径，本地持久化至 `%LocalAppData%\SnapClip\`，重启不丢失。
- **清透简约浅色浮窗**：呼出即自动聚焦搜索，支持 **全部 / 文字 / 图片 / 收藏** 筛选；方向键选择后按 `Enter` 或双击自动隐藏并粘贴回原输入框。
- **截图与剪贴板深度联动**：剪贴板历史中的任意图片均可一键 **📌 贴图置顶** 或 **✏️ 二次标注**。

---

## 快捷键速查

| 场景 | 快捷键 / 操作 | 功能说明 |
| :--- | :--- | :--- |
| **全局** | `Ctrl + Alt + A` | 开始截图 |
| **全局** | `Win + V` / `Alt + V` | 打开/隐藏剪贴板历史 |
| **截图（选区前）** | 单击窗口 / 拖拽 | 选中悬停窗口 / 自由框选 |
| **截图（选区前）** | `C` | 复制放大镜准星处 `HEX` 色值 |
| **截图（选区后）** | `1` – `7` | 切换 矩形 / 椭圆 / 箭头 / 画笔 / 马赛克 / 序号 / 文字 |
| **截图（选区后）** | `Ctrl + Z` | 撤销上一步标注 |
| **截图（选区后）** | `Enter` / 双击选区 | 完成并复制到剪贴板（自动入库历史） |
| **截图（选区后）** | `T` | 将选区钉在屏幕贴图置顶 |
| **截图（选区后）** | `Ctrl + S` | 另存为 PNG / JPG |
| **截图** | 鼠标右键 / `Esc` | 已选区时右键重选，未选区或 `Esc` 退出 |
| **贴图窗口** | 滚轮 / `Ctrl + 滚轮` | 缩放（20%–400%）/ 调节透明度 |
| **贴图窗口** | 双击 / `Esc` | 关闭贴图 |
| **剪贴板浮窗** | `↑` `↓` + `Enter` | 选择条目并自动粘贴回原窗口 |

---

## 快速开始

### 方式一：直接下载（推荐）
前往右侧 [Releases](../../releases) 页面下载最新 `SnapClip-v*.zip`，解压后双击运行 `SnapClip.exe` 即可（需已安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)）。

### 方式二：从源码编译

环境要求：Windows 10/11 + [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
git clone https://github.com/lns567/SnapClip.git
cd SnapClip
dotnet build -c Release
.\bin\Release\net10.0-windows\SnapClip.exe
```

---

## 项目结构

```text
SnapClip/
├── Native/
│   └── Win32.cs                 # Win32 API 封装（热键、低级键盘钩子、剪贴板监听、DWM 圆角、自动粘贴）
├── Models/
│   └── ClipItem.cs              # 剪贴板条目模型与按需轻量缩略图
├── Services/
│   ├── ClipboardService.cs      # 剪贴板静默监听、SHA256 去重与本地 JSON+PNG 持久化
│   ├── HotkeyService.cs         # 全局热键与 Win+V 低级键盘钩子状态机
│   ├── ScreenCaptureService.cs  # 多屏物理像素抓取与可见窗口边界枚举
│   ├── PasteHelper.cs           # 还原焦点并自动回填 Ctrl+V
│   └── StartupService.cs        # 开机自动启动（HKCU Run）
├── Styles/
│   └── LightTheme.xaml          # 清透简约浅色主题样式
├── Views/
│   ├── CaptureWindow.xaml/.cs   # 截图、窗口吸附、放大镜取色、矢量标注与马赛克合成
│   ├── ClipboardWindow.xaml/.cs # 清透浅色剪贴板历史浮窗
│   └── PinWindow.xaml/.cs       # 屏幕贴图置顶窗口
└── App.xaml/.cs                 # 单实例守护、动态矢量托盘图标与内存自动整理
```

---

## 说明与已知边界
- 受 Windows UIPI 安全机制限制，当焦点位于**管理员权限窗口**（如任务管理器、管理员终端）时，普通权限进程无法拦截 `Win + V`；如需在管理员窗口内同样生效，可右键以管理员身份运行 `SnapClip.exe`，或使用 `Alt + V`。

## License

[MIT License](./LICENSE)

# Web Music Island · 网页音乐灵动岛悬浮窗

[![Build & Release](https://github.com/todaroroad/web-music-island/actions/workflows/release.yml/badge.svg)](https://github.com/todaroroad/web-music-island/actions/workflows/release.yml)
[![Latest Release](https://img.shields.io/github/v/release/todaroroad/web-music-island?label=release)](https://github.com/todaroroad/web-music-island/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20(x64)-0078D4)](https://github.com/todaroroad/web-music-island)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](./LICENSE)

专为 **Windows 10 / 11** 打造的桌面全局置顶网页音乐灵动岛（Dynamic Island）悬浮控制器。  
原生对接 Windows SMTC（System Media Transport Controls）系统媒体总线，自动识别 **Chrome、Edge、Firefox、Brave、Arc、Vivaldi、Opera、Zen** 等网页浏览器的在线音乐/视频播放（如 YouTube、YouTube Music、Bilibili、Spotify Web、网易云网页版、汽水音乐网页版等），并在桌面顶部呈现 **120fps 满帧丝滑形变 + 三引擎自动/手动同步歌词**。

---

## 核心特性

- **120fps 满帧双层 GPU 灵动岛形变**
  - **胶囊态（默认收窄）**：网页播放音频时自动浮现，展示迷你封面/旋转黑胶、歌名、单行实时滚动歌词与 `scaleY` 四柱动态频谱；未播放或关闭网页后自动淡出隐藏。
  - **展开态（悬停展开 / 可图钉固定）**：鼠标移入顺滑展开完整专辑封面、播放源浏览器角标、双行时间轴同步歌词、可拖拽进度条、上一首 / 播放暂停 / 下一首、音量控制条。
  - **零掉帧渲染管线**：针对 Windows 分层透明窗口（`AllowsTransparency` + `WebView2CompositionControl`）深度优化——双层预尺寸面板全程仅动画 `transform: translate3d/scale3d` 与 `opacity`，进度条与频谱纯 GPU 合成，SMTC 会话轮询运行于独立后台 MTA 线程，窗口拖拽直调原生 Win32 `SetWindowPos` 物理像素移动。
- **三引擎在线搜词 & 面板内手动同步**
  - **繁简自动转换 + 三源并发匹配**：内置 Win32 `LCMapStringEx` 繁转简与多语种/DJ 标题清洗，自动并发检索 **酷狗音乐 + 网易云音乐 + LRCLIB** 同步时间轴歌词，并联合校验核心歌名重合度与音频总时长，防止同名歌手串词。
  - **面板内手动搜词抽屉**：遇到冷门改版或想切换原版/DJ 版歌词时，点击右上角**放大镜按钮**、歌词框右侧 **`搜词`** 或无歌词提示行，即可直接在灵动岛内搜索候选歌词（时长误差 `≤ 6s` 的版本自动绿色高亮），一键应用并按曲目持久化缓存。
  - **`±0.5s` 歌词偏移微调**：悬停歌词框点击 `-0.5s` / `+0.5s` 实时对齐视频前奏偏差，偏移量按歌曲自动记忆；点击歌词行可直接跳转至对应播放时间点。
- **物理级鼠标穿透 & 永不抢焦点**
  - 胶囊四周透明区域 **100% 物理鼠标点击穿透（`WS_EX_TRANSPARENT`）**；日常点击切歌、拖拽进度或滚轮调音均保持 `WS_EX_NOACTIVATE`，**绝不打断当前全屏应用、编辑器或游戏焦点**（仅在打开手动搜词输入框时临时启用键盘输入焦点）。
- **直觉化桌面快捷控制**
  - **任意位置滚轮调音**：鼠标悬停在胶囊或卡片上滚动滚轮即可 `±2%` 调节系统音量。
  - **一键跳回源浏览器窗口**：点击右上角跳转图标（或双击系统托盘图标），自动唤醒并切回正在播放该音乐的浏览器窗口。
  - **三套精致主题**：内置 **Apple 液态暗黑**、**冰晶浅色**、**星尘黑胶唱机（含唱针落盘动画）**，支持一键循环切换与开机静默自启。

---

## 快速开始

### 方式一：直接下载免编译云端打包版（推荐）

1. 前往 [**GitHub Releases**](https://github.com/todaroroad/web-music-island/releases/latest) 下载最新的 `WebMusicIsland-win-x64.zip`（由 GitHub Actions 云端自动编译打包，附 `SHA256SUMS.txt` 校验值）。
2. 解压到任意固定目录，直接双击运行 **`WebMusicIsland.exe`** 即可。
3. 右键系统托盘中的音符图标，可随时开关 **「开机后台静默自启」**、切换主题、固定展开面板或重置位置。

> **运行环境要求**：Windows 10（1809+）/ Windows 11 x64（系统自带 `.NET Framework 4.8` 与 `Microsoft Edge WebView2 Runtime`，Win11 默认已预装）。

### 方式二：从源码一键本地编译（零 Visual Studio 依赖）

本项目无需安装庞大的 Visual Studio，直接调用 Windows 系统自带的 `.NET Framework 4.8` 编译器（`csc.exe`）并在首次构建时自动从官方 NuGet 拉取 `Microsoft.Web.WebView2` 组件：

```powershell
git clone https://github.com/todaroroad/web-music-island.git
cd web-music-island

# 一键编译生成 bin\WebMusicIsland.exe
powershell -ExecutionPolicy Bypass -File .\Build-WebMusicIsland.ps1

# 启动 / 重启 / 停止 / 查看运行状态
powershell -ExecutionPolicy Bypass -File .\Manage-WebMusicIsland.ps1 -Action Start
powershell -ExecutionPolicy Bypass -File .\Manage-WebMusicIsland.ps1 -Action Status
powershell -ExecutionPolicy Bypass -File .\Manage-WebMusicIsland.ps1 -Action EnableAutostart
powershell -ExecutionPolicy Bypass -File .\Manage-WebMusicIsland.ps1 -Action Stop
```

---

## 性能优化架构对照

| 模块 | 传统透明悬浮窗常见瓶颈 | Web Music Island 方案 |
| :--- | :--- | :--- |
| **收窄 ↔ 展开过渡** | 过渡 `width` / `height` + `backdrop-filter` 触发逐帧重排与离屏回读 | 双层预尺寸图层仅过渡 `transform: translate3d/scale3d` + `opacity` |
| **动态频谱 & 进度条** | `@keyframes` 动画 `height`、高频修改 `style.width` | 频谱使用 `scaleY`，进度条与音量条使用 `scaleX`，时间读数按整秒节流 |
| **SMTC 媒体轮询** | UI 线程定时拉取 WinRT 会话与封面流造成微卡顿 | 独立后台 MTA 线程轮询，仅在状态变化或时间漂移 `> 0.65s` 时推送 IPC |
| **自由拖拽移动** | 修改 WPF `Window.Left` / `Top` 触发托管布局计算 | 原生 Win32 `SetWindowPos` 物理像素直驱，松手时自动吸附屏幕顶部居中 |

---

## 目录结构

```text
web-music-island/
├── WebMusicIsland.cs            # C# 原生宿主（SMTC 后台监听、三源搜词引擎、透明穿透与托盘管理）
├── ui/
│   └── index.html               # 120fps 双层 GPU 灵动岛界面与面板内搜词/同步交互
├── Build-WebMusicIsland.ps1     # 零外部 IDE 依赖自动拉取 NuGet 并编译脚本
├── Manage-WebMusicIsland.ps1    # 进程启停、状态检查与开机自启管理脚本
├── Start-WebMusicIsland.vbs     # 无黑框静默启动辅助脚本
└── .github/workflows/
    └── release.yml              # GitHub Actions 云端自动编译与 Release 打包工作流
```

## 数据与缓存位置

所有配置与歌词缓存均存放在本地 `%LOCALAPPDATA%\WebMusicIsland\` 下（卸载时直接删除该目录即可，零注册表残留）：

- `settings.json`：主题、是否固定展开、窗口坐标与仅浏览器过滤开关
- `LyricsCache\*.json`：已自动或手动绑定的时间轴歌词及每首歌独立的 `offset` 时间偏移量

## License

基于 [MIT License](./LICENSE) 开源。

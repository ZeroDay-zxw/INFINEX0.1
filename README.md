<p align="center">
  <img src="src/Infinex/Assets/infinex-logo.png" width="96" height="96" alt="INFINEX Logo" />
</p>

# INFINEX 0.0.1

轻量、简洁、参考 macOS 视觉美学设计的 Windows 实时硬件传感器监测工具。

## 核心特性

- **全传感器自动发现 + 按需监测**：首次启动时全量扫描 Windows 可采集到的所有硬件传感器（CPU、显卡、内存、风扇、主板、存储、电源、网络等）并缓存；后续仅启用与轮询用户勾选的传感器节点，将系统资源占用降至最低。
- **克制、简洁的 macOS 风格界面**：原生 Windows 11 圆角与亚克力磨砂质感，支持浅色 / 深色 / 跟随系统主题，数值采用等宽数字排版（Tabular Figures）防止刷新抖动。
- **两种纯正展示形式**：
  - **极简环形图（Donut / Ring）**：适用于 CPU / 内存 / 显卡占用等百分比指标（非实心饼图）。
  - **参数名：数据值列表**：整齐对齐的键值对列表，支持自定义重命名与自由排序。
- **全场景窗口置顶悬浮**：通过 Win32 `HWND_TOPMOST` + 非抢焦点 Z-Order 守护，可在桌面及无边框全屏游戏上方稳定悬浮；支持窗口不透明度调节、精简模式，以及 `Ctrl + Shift + T` 一键鼠标穿透。
- **可调刷新频率**：内置 `0.5s`、`1s`（推荐）、`2s`、`3s`、`5s` 与暂停档位，标题栏一键切换。
- **最高管理员权限 + 免 UAC 启动**：清单声明管理员权限以读取完整底层传感器；设置页内置一键配置 Windows 任务计划程序（`HighestAvailable`），可生成免 UAC 桌面快捷方式与开机静默自启。

## 技术栈

- `.NET 8` + `WPF`
- `LibreHardwareMonitorLib`

## 构建与运行

```powershell
dotnet build INFINEX.sln -c Release
```

构建产物位于 `src/Infinex/bin/Release/net8.0-windows/INFINEX.exe`。

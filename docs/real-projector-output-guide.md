# 真实投影设备输出与四角校准指南

更新：2026-11-28。适用 Unity 6000.3.24f1（Built-in 渲染管线）、Windows 扩展第二屏模式，同时支持 **Unity 编辑器 Play 模式** 与 **Windows 打包 Player（`Brick2Life.exe`）**。

## 原理与链路

真实投影输出直接复用虚拟投影仪 `SimulationProjectedLight` 生成的黑底纯内容纹理（`OutputTexture`），不再重新绘制场景积木或 UI，并自动与 `ProjectionCaptureGate` 同步：

```text
确认布局 / 战斗动画
  → SimulationProjectedLight.RenderOutputForExternalDisplay()（黑底纯投影内容）
  → SimulationRealProjectorOutput（3×3 逆单应性矩阵 + 方向变换 + 10×10 对齐网格）
  → ProjectorWarpOutput.shader（四边外纯黑无杂散光）
  → 编辑器 Play 模式：SimulationRealProjectorWindow（无边框全屏到扩展屏）
  → Windows Player：Display.displays[1] 专用相机全屏输出
```

- **默认对齐 10×10 棋盘**：虚拟投影仪的 `OutputTexture` 默认涵盖 `12×12` 世界单位（四周各留 1 格余量）。`SimulationRealProjectorOutput` 默认开启 `CropToBoard`，将四角校准框直接对应到 `10×10` 棋盘边界；如需投射完整 `12×12` 画幅，可在面板切换为 `范围：全幅`。
- **与暂停识别同步消隐**：在暂停识别期间 `ProjectionCaptureGate.IsSuppressed` 为真时，真实投影输出自动切换为全黑，确认完成后自动恢复。
- **校准参数持久化**：保存路径为 `Application.persistentDataPath/real-projector-calibration.json`，编辑器与 Player 使用同一 JSON 格式。

## Windows 系统准备

1. 用 HDMI（或支持 DP Alt Mode 的 USB-C 转 HDMI）将投影仪接入电脑，确保投影仪信号源切到 HDMI 并关闭自动梯形/自动避障/屏保。
2. 在 Windows 按 `Win + P`，选择 **“扩展”**（不要选“复制”）。
3. 打开 **设置 → 系统 → 显示**，确认能看到 2 块屏幕，并将投影仪设为目标分辨率（建议 `1920×1080@60`）。

## 使用步骤

### 1. Unity 编辑器 Play 模式

1. 打开 `Assets/Scenes/Brick2LifeSimulation.unity` 并点击 **Play**（无需重跑安装菜单，运行时自动挂载真实投影组件；如需写入场景可运行 `Brick2Life/Simulation/Install feedback and save scene`）。
2. 在主窗口左上角点击 **`真实投影 · F9`**（或按 `F9`）展开控制面板，或使用顶部菜单：
   - `Brick2Life/Projector/Fullscreen on second display`：一键在 Windows 扩展第二屏弹出无边框全屏纯黑底投影窗口。
   - `Brick2Life/Projector/Open real projector window`：打开可自由拖动/缩放的投影窗口（可先拖到投影屏，再点工具栏 **“全屏当前屏”**）。
   - 全屏模式下按 **`Esc`** 可退出全屏回到普通窗口。

### 2. Windows 打包程序（`Brick2Life.exe`）

1. 通过菜单 `Brick2Life/Build/Windows x64` 或 `Tests/BuildWindows.ps1` 构建。
2. 运行 `Brick2Life.exe` 时，若 Windows 已处于扩展双屏模式，程序会自动激活 `Display 2` 并全屏输出黑底投影画面；主屏保持编辑、识别与控制面板。
3. 如接入了多块外接屏，可在 `真实投影 · F9` 面板中点击 `目标：屏 2` 切换目标显示器。

## 四角对齐与快捷键

按下 **`F10`**（或在面板点 **`校准：开`**）进入对齐校准模式，投影画面会叠加 10×10 棋盘网格、白色外框、绿色左下原点 `(0,0)` L 型角标与 4 个角点标记：

| 操作 | 作用 |
| --- | --- |
| `F9` | 展开 / 收起真实投影控制面板 |
| `F10` | 开启 / 关闭校准模式（关闭后无边框全屏不显示任何提示或角点） |
| 投影屏鼠标左键拖拽 | 直接拖动距离最近的角点对准真实棋盘四角 |
| `1` / `2` / `3` / `4` | 选中 左下(原点) / 右下 / 右上 / 左上 角点 |
| `↑` `↓` `←` `→` | 微调选中角点（按住 `Shift` 粗调，按住 `Ctrl` 极细调） |
| `G` | 校准模式下开关 10×10 对齐网格 |
| `Ctrl + S` | 保存校准参数到 `real-projector-calibration.json` |
| `Esc` | 编辑器无边框全屏模式下退出全屏 |

对齐建议顺序：
1. 先点 **`仅网格`**，打开 **`校准模式`**；如需更清晰边缘，可把 **`纹理`** 从 `512` 切到 `1024`。
2. 观察绿色 L 型角标确定棋盘原点 `(0,0)` 方向，必要时点击 **`旋转 90°`**、**`水平翻转`** 或 **`垂直翻转`** 匹配投影仪吊装/俯投姿态。
3. 拖动或微调 4 个角点，使白色外框与 10×10 网格严格落到真实底板格线上。
4. 点击 **`保存校准`**，关闭 **`仅网格`** 与 **`校准模式`**，即可开始实时交互投影。

## 文件与检查

- 纯逻辑单应性模型：`Assets/Scripts/Application/ProjectorWarpCalibration.cs`（检查：`Tests/ProjectorWarpChecks.cs`）
- 投影形变 Shader：`Assets/Resources/ProjectedLight/ProjectorWarpOutput.shader`
- 运行时输出与多屏激活：`Assets/Scripts/Feedback/SimulationRealProjectorOutput.cs`
- 运行时控制面板：`Assets/Scripts/Feedback/SimulationRealProjectorPanel.cs`
- 编辑器扩展屏枚举与输出窗口：`Assets/Editor/WindowsDisplayEnumerator.cs`、`Assets/Editor/SimulationRealProjectorWindow.cs`
- 编码前研究与对比：[真实投影输出检索记录](research/real-projector-output-github.md)

# 真实投影设备输出与四角校准指南

更新于 2026-12-07。适用 Unity 6000.3.24f1（Built-in 渲染管线）、Windows 扩展第二屏模式，同时支持 **Unity 编辑器 Play 模式** 与 **Windows 打包 Player（`Brick2Life.exe`）**。

## 原理与链路

真实投影输出复用 `SimulationProjectedLight` 的投影内容，并与 `ProjectionCaptureGate` 同步。启用顶面补偿后，实机画面会用镜头实测位置单独渲染底板和积木顶面的图案。

```text
确认布局 / 战斗动画
  → SimulationProjectedLight（黑底纯投影内容，可按真实镜头位置渲染）
  → SimulationRealProjectorOutput（底板四角映射、方向变换与 10×10 对齐网格）
  → ProjectorWarpOutput.shader（合成投影内容与校准辅助图案）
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

## 使用相机四角自动对齐

1. 在「USB 相机」中完成并保存相机标定。相机保持启用。清空实体棋盘，保持相机、投影仪和棋盘固定。
2. 在 `F9` 面板开启输出并在扩展屏全屏显示，确保原始投影光能覆盖整个棋盘。点击 **「使用相机四角对齐」**。
3. 等待 34 幅黑白测试图案采集完毕。程序对黑白参考连续取帧，逐幅条纹使用三帧的中值，再用相机四角确定底板。中心点通过复核后自动应用并保存到现有校准 JSON。
4. 可打开 10×10 网格核对四角和内部格线。若提示明暗不足，面板会显示五个采样区域各自的灰度差。只有局部偏低时优先查该处覆盖和底板反光，普遍偏低时可降低环境光或在「设备驱动参数」中锁定曝光。校准期间暂停积木识别，可用同一按钮取消。

这套映射适用于棋盘底板平面。校准前关闭投影仪的自动梯形和自动避障，以保持实际投影坐标稳定。相机视角改变后，先更新相机标定再执行投影对齐。

## 手动四角微调与快捷键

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

## 补偿 2 cm 积木顶面的偏移

1. 固定投影仪和棋盘，先在空底板上完成四角标定。按 `F9`，打开 **镜头位置 / 顶面补偿**。
2. 测量镜头中心到棋盘面的垂直高度，以及镜头在棋盘面上的垂足到棋盘中心的水平距离，均用厘米填写。
3. 输入投影光轴相对竖直向下的角度。直向下填 `0°`。输入从棋盘中心指向镜头垂足的方位角，以底板网格的原点为基准，沿原点到右下角为 `0°`，沿原点到左上角为 `90°`，反向分别为 `180°` 和 `270°`。
4. 棋盘外边长默认 `20 cm`，有实际格距或留边差异时，填写四角标定所覆盖的 10×10 正方形边长。点击 **应用补偿** 后会切到 10×10 棋盘范围。关闭 **仅网格** 后，在靠近棋盘中心和边缘各摆一块积木，观察图案是否落在顶面中心。
5. 点击 **保存校准** 保存镜头参数和四角数据。投影仪或棋盘移动后，重新测量和对齐。

底板四角已记录光轴倾斜、画面旋转和镜头偏移对平面的综合影响。实测光心和四角一起确定射向顶面的像素。面板按光轴朝棋盘中心方向倾斜来估算落点距棋盘中心的距离。当前补偿使用水平底板与单层 2 cm 顶面。

## 文件与检查

- 纯逻辑单应性模型：`Assets/Scripts/Application/ProjectorWarpCalibration.cs`（检查：`Tests/ProjectorWarpChecks.cs`）
- 镜头实测参数与表面映射见 `Assets/Scripts/Application/ProjectorMountPose.cs` 和 [编码前检索记录](research/real-projector-pose-github.md)。
- 投影形变 Shader：`Assets/Resources/ProjectedLight/ProjectorWarpOutput.shader`
- 运行时输出与多屏激活：`Assets/Scripts/Feedback/SimulationRealProjectorOutput.cs`
- 运行时控制面板：`Assets/Scripts/Feedback/SimulationRealProjectorPanel.cs`
- 编辑器扩展屏枚举与输出窗口：`Assets/Editor/WindowsDisplayEnumerator.cs`、`Assets/Editor/SimulationRealProjectorWindow.cs`
- 编码前研究与对比：[真实投影输出检索记录](research/real-projector-output-github.md)

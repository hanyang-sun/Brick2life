# 真实投影设备多屏输出与四角校准（编码前检索）

检索日期：2026-11-28。
检索关键词：`Unity projection mapping homography quad warp shader C#`、`Unity multi-display projector output keystone calibration 4-corner`、`Unity KeystoneCorrection OR ProjectionMapping OR CornerPin shader github`。

## 功能范围与验收条件

- 将当前 Unity 虚拟投影仪（`SimulationProjectedLight.OutputTexture`）生成的黑底纯投影内容输出到接入 Windows 扩展第二屏的真实投影设备。
- 同时支持 **Unity 编辑器 Play 模式**（独立可拖动窗口 + Windows 多显示器枚举后的无边框扩展屏全屏模式）与 **Windows 打包 Player（`Brick2Life.exe`）**（通过 Unity Multi-Display `Display.displays` 激活第二屏输出）。
- 内置 4 角透视校准（精确 3×3 逆单应性矩阵逐像素映射，避免四顶点网格仿射对角折痕）、10×10 棋盘对齐网格与原点角标、方向翻转/90° 旋转、亮度增益、校准 JSON 持久化，以及与 `ProjectionCaptureGate` 同步的黑场消隐。
- 不破坏现有虚拟投影仿真、顶置相机 RGB 识别、双窗口预览或纯逻辑检查；无外部第三方包依赖，核心单应性算法保持零 Unity 依赖（位于 `Brick2Life.Application`，兼容未来 Android 离线运行与纯 C# CI 检查）。

## GitHub 候选项目比较

| 候选仓库 | 实际阅读文件 | 许可证 | 匹配点 | 差异与限制 | 采用结论 |
| --- | --- | --- | --- | --- | --- |
| [fuqunaga/QuadWarp](https://github.com/fuqunaga/QuadWarp) | `README.md`、`Assets/QuadWarp.cs`、`Assets/QuadWarp.shader`（`master` 分支） | MIT | 闭式解析 4 点到单位正方形的 3×3 单应性求解（零外部数学库依赖）；片元着色器中用逆单应矩阵做逐像素透视除法采样纹理，完全消除四顶点 Quad 插值畸变。 | 直接用 `GL.QUADS` 在旧版单相机 `OnRenderImage` 绘制；未做退化/凹四边形校验、未裁剪 `[0,1]` 外部黑边、无多屏输出、无交互校准或持久化。 | **思路参考（机制借鉴）**：采用其“解析 3×3 逆单应矩阵 + 片元着色器逐像素映射”机制；数学求解、凸性/退化校验与 shader 均按本项目接口自行重新实现，不直接复制源码。 |
| [keijiro/MultiDisplayTest](https://github.com/keijiro/MultiDisplayTest) | `README.md`、`Assets/Scripts/DisplayActivator.cs`（`master` 分支） | 仓库无独立 LICENSE 文件 | 演示 Unity 6 下 `Display.displays` 遍历、`disp.Activate()` 激活第二屏、查询 `systemWidth/systemHeight` 与将专用 `Camera.targetDisplay` 绑定到目标屏的标准流程。 | 仅覆盖 Standalone Player 多屏基础展示，不包含编辑器 Play 模式第二屏全屏输出、单应性形变或校准界面；且无明确开源许可证。 | **仅作 Unity 6 API 用法参考**：遵循 Unity 官方 `Display.displays` 多屏激活模式，不复制其代码，不引入依赖。 |
| [doukasd/Unity-Components](https://github.com/doukasd/Unity-Components) | `DigitalKeystone/Assets/Scripts/Mapping/Keystone.cs`（`master` 分支） | 仓库无独立 LICENSE 文件 | 提供运行期选角 + 方向键微调 + Shift 加速及本地持久化校准参数的交互思路。 | 使用已废弃且不安全的 `BinaryFormatter` 持久化；基于网格顶点偏移而非真单应性透视变换；无独立许可证。 | **仅作交互思路参考**：借鉴键盘选角/方向键微调与保存思路，改用安全 JSON 持久化与纯数学 3×3 单应性；不采用其代码。 |
| [sugi-cho/ProjectionMapping-unity](https://github.com/sugi-cho/ProjectionMapping-unity) | `README.md`、`Assets/ProjectionMapping/Scripts/ProjectionUVEditor.cs`（`master` 分支） | MIT | 面向 Unity 的投影映射 UV 编辑工作流，并在 README 中印证了平面四角形变应采用单应性矩阵（引用 fuqunaga 方法）。 | 面向复杂 3D 网格 UV 通道编辑，而非将现有 2D `OutputTexture` 投射到平面棋盘/扩展屏。 | **放弃直接采用**：场景形态不匹配，不引入代码。 |

> 以上候选均未直接复制或引入第三方源码/包，因此无需在 `THIRD_PARTY_NOTICES.md` 新增第三方代码声明。

## 整合与适配方案

1. **纯 C# 单应性与校准模型（`Brick2Life.Application`）**
   - 新增 `Assets/Scripts/Application/ProjectorWarpCalibration.cs`（`noEngineReferences: true`）：定义 `WarpPoint`、`Homography3x3`、`ProjectorWarpConfig`，实现单位正方形 `[0,1]²` 与凸四边形之间的闭式 3×3 单应性正逆变换、严格凸性/退化检查、1:1 居中正方形预设、方向翻转/90° 旋转矩阵组合与四角微调操作。
   - 在 `Tests/ProjectorWarpChecks.cs` 补齐纯 C# 断言（四角精确回映、透视中心映射、逆矩阵精度、退化/凹四边形拒绝、翻转与旋转组合、居中 1:1 比例预设）并接入 `Tests/Brick2Life.Checks.csproj`。
2. **虚拟投影输出按需刷新（`SimulationProjectedLight.cs`）**
   - 增加 `OutputResolution` 属性（允许实机投影时按需提高清晰度，默认仍保持 `512` 不影响既有测试）和 `GetOutputTextureForFrame()` 方法：同帧内去重渲染 `VirtualProjectorContent`，确保在 Windows Player（无编辑器预览窗口、且 `TopCamera` 未逐帧渲染时）真实投影仍能流畅刷新，并自动遵循 `ProjectionCaptureGate.IsSuppressed` 与 `CalibrationPattern`。
3. **投影形变与对齐网格 Shader（`Assets/Resources/ProjectedLight/ProjectorWarpOutput.shader`）**
   - 放在 `Resources` 下保证 Player 打包不被裁剪。片元阶段通过 `_InvHomography` 将屏幕 UV 反算为棋盘归一化 UV，区域外输出纯黑 `(0,0,0,1)` 避免杂散光；区域内经 `_UvTransform` 采样投影纹理并乘亮度增益，开启对齐网格时叠加 10×10 棋盘线、外框、原点 `(0,0)` L 型角标与选中角点高亮。
4. **运行时真实投影输出与控制面板（`Brick2Life.Feedback`）**
   - 新增 `SimulationRealProjectorOutput.cs`：统一管理校准配置、JSON 读写（`Application.persistentDataPath/real-projector-calibration.json`）、形变材质渲染、键盘快捷键（`F9` 面板、`F10` 校准、`1-4` 选角、方向键微调、`G` 网格）以及 Standalone Player 下的 `Display.displays` 多屏激活与专用输出相机（支持在 Display 2 上用 `Display.RelativeMouseAt` 直接拖拽四角）。
   - 新增 `SimulationRealProjectorPanel.cs`：在主屏左上角（`战斗面板` 右侧，不遮挡识别按钮）提供可折叠控制面板（`真实投影 · F9`），支持启用开关、目标屏选择、分辨率切换、四角选点与微调、翻转/旋转、亮度滑条、1:1 居中/铺满复位和保存/重载。
   - 由 `SimulationFeedbackBootstrap` 与 `SimulationFeedbackSetup` 自动挂载接线。
5. **Unity 编辑器第二屏输出窗口（`Brick2Life.Editor`）**
   - 新增 `WindowsDisplayEnumerator.cs`（`#if UNITY_EDITOR_WIN`，轻量 P/Invoke `EnumDisplayMonitors` + `GetMonitorInfoW` 读取真实物理扩展屏坐标）与 `SimulationRealProjectorWindow.cs`：在编辑器 Play 模式下直接复用 `SimulationRealProjectorOutput.BlitWarpedOutput`，支持普通可拖动窗口与“一键无边框全屏到第二屏”（`ShowPopup()`，按 `Esc` 退出全屏），并支持窗口内直接鼠标拖拽四角完成对齐。
6. **验证方式**
   - `dotnet run --project Tests/Brick2Life.Checks.csproj` 确认纯 C# 逻辑检查全量通过。
   - `pwsh -File Tests/RunSimulationDualWindowChecks.ps1 -CheckClass PhysicalProjectorChecks` 确认既有虚拟投影与安装检查无回归。
   - 新增 Unity 实机投影渲染检查，验证 `ProjectorWarpOutput.shader` 黑边裁剪、单应性四角像素落点、对齐网格绘制、消隐门同步变黑与校准持久化。

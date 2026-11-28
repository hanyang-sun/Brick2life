# Brick2Life

当前文档入口见 [文档导航](docs/README.md)，最后一次本地实跑与限制见 [验证摘要](docs/verification/current-simulation.md)。历史计划已移入 `docs/history/`，不作为当前操作要求。

Unity 中的积木交互与视觉反馈实验平台。当前实现 10×10 单层积木工作台、固定透视相机、可配置光照、RGB/真值配对采集，以及 RGB 识别、稳定确认、关卡反馈、塔防战斗和虚拟投影。真值仅用于评价，不参与视觉预测或开战正确性判断。

## 运行

使用 **Unity 6000.3.24f1**，Built-in 渲染管线、官方 uGUI 2.0.0。

```powershell
git clone https://github.com/hanyang-sun/Brick2life.git Brick2Life
```

在 Unity Hub 添加工程，打开默认场景 `Assets/Scenes/Brick2LifeSimulation.unity`，点击 Play。系统生成一个固定核心和 1–4 个出生点，玩家摆放绿色城墙、红色防御塔，暂不设数量配额。侧栏支持添加、删除、拖拽移动、清空玩家积木和保存 RGB + 标注。操作相机与实验相机彼此独立。

“光照”面板提供左右/双侧白光、亮度、左右强度比例、环境光倍数和阴影开关。默认双侧标准亮度、50:50、环境 1 倍。顶置实验相机使用 Perspective、FOV 50。

## 架构与分工

| 模块 | 当前职责 | 分工 |
| --- | --- | --- |
| Core | 固定棋盘定义、布局、不可变快照、观测与差异；无 Unity 依赖 | A 基础合同，B 差异 |
| Application | 确认会话、帧/标定校验、测试集计划与可复现系统目标；无 Unity 依赖 | 集成负责人 |
| Simulation | 独立棋盘会话、编辑界面、相机/光照采集和场景接线 | A |
| Vision | 固定格位识别：调色板色样、逐格顶面采样与归一化 RGB 分类、连续帧稳定与变化事件、与真值的准确率对照；无 Unity 依赖 | B |
| Feedback | 确认积木映射为墙/塔、合入固定系统目标、游戏对象与虚拟投影；玩家布局只消费 `BoardUpdate` | C |
| Battle | 关卡转 20×20 战斗格、A* 寻路、波次/塔/核心模拟与暂停重试；无 Unity 依赖 | 新管线 |

任务 B 与任务 C 已接线：识别面板持有唯一的 `BoardSyncSession`，确认后的 `BoardUpdate` 驱动关卡对象与投影，人工目标演示在识别接入后自动停用。自动识别启用时，点击开始后等待新 RGB 稳定确认；准备阶段、战斗、暂停和波次间隔均可编辑墙塔，确认后保留本局进度并从敌人当前位置重新寻路。堵路时提示并沿用完整旧路线，继续移动、出怪和更新塔；旧路线可能穿过新障碍。核心与出生点固定且不可编辑。编辑器 Play 模式打开原始布局与只读投影两个窗口，展示窗口可旋转缩放，并切换“积木＋投影／仅投影”。角色纹样与战斗动态效果均纳入投影采集开关。使用见 [新玩法指南](docs/generated-defense-round-guide.md)、[实时交互指南](docs/live-battle-editing-guide.md) 和 [双窗口指南](docs/editor-dual-window-guide.md)。Core 的 `Contracts/` 是公共合同唯一来源。接入方式见 [架构说明](docs/architecture.md)。

全局通路有效、只是新积木压住个别旧敌人时，新敌人立即使用新路线；受影响旧敌人各自沿原路线脱离后自动重寻路，提示随脱离完成清除。完整旧入口路线回退仅用于入口确实无路的情况。

正常路线经过空格中心，优先选择远离城墙和塔的通道；一格宽的空通道仍可通行。敌人与投影道路共用路线，动态更新时保留敌人的连续位置。

识别仅保留两种模式，顶部按钮/F8 切换。默认“连续识别”直接处理 C 的带投影 RGB，采样不关闭展示；“暂停识别”在点击暂停后持续关闭投影并采集独立 RGB，暂停期间可调整积木，点击继续后等待最新布局确认，再恢复投影和战斗。准备阶段也可暂停采集，开始战斗前会取得新确认。运行时已删除周期性消隐。稳定/候选采样间隔仍为 0.8/0.12 秒，但暂停模式只在暂停采集期间工作。详见 [投影与识别](docs/physical-projector-guide.md)。

投影通过固定虚拟投影仪照到表面，复用原图案与动画，加入物体本色反射和投影方向的遮挡。内容按已确认的单层布局放在目标表面，并从投影仪视角生成预校正输出，减少积木顶面的高度偏移；固定校准图片仍按普通幻灯片投射。搭建视图仍无投影，展示与顶置 RGB 看到表面投影光。参数、调用链与当前近似边界见 [固定投影仪仿真](docs/physical-projector-guide.md)。

Windows 实机联调可在右上角打开「USB 相机」，用真实棋盘驱动 Unity 内的塔防关卡和显示。标定和操作步骤见 [实体相机接入指南](docs/physical-board-quickstart.md)。

## 采集数据

编辑器输出到根目录 `SimulationCaptures/`；Player 输出到 `Application.persistentDataPath/SimulationCaptures/`。每次写入同名 PNG/JSON，JSON 最后发布，包含全部 100 格、帧 ID、布局版本、棋盘四角、相机与光照配置。JSON 顶层 schema 3、相机 schema 1、光照 schema 2 保持兼容。

`gridX/gridY` 对应 Unity 世界 `X/Z`，高度为世界 `Y`；当前 `layer=0`、格长 1 仿真单位。图像原点在左上，数组按 `cells[y*width+x]` 排列。颜色与玩法角色独立。

GT 仅用于导出和评价。B 接收图像与约定公开配置，C 消费视觉确认状态。遮挡/未知不视为空格，相同布局不会产生新的确认版本。详见 [相机元数据](docs/task-a-camera-metadata-guide.md)、[光照控制](docs/task-a-lighting-guide.md)。采集数据及 Unity 验证缓存保存在本机。

菜单 **Brick2Life → Dataset Generator** 可自动生成日常识别测试集，默认 **20 个不同布局 × 5 种光照 = 100 张**，支持数量、种子、布局类型和取消。后台使用独立采集工程；配对图像、GT 及运行清单输出到 `SimulationCaptures/Datasets/`。也可执行 `pwsh -File Tests/GenerateDataset.ps1`。详见 [测试集生成指南](docs/task-a-dataset-generation-guide.md)。

## 检查与构建

纯 C# 检查需要 .NET 10 SDK，包含布局、快照、确认会话、数据集计划、视觉、关卡投影及战斗规则（共 1216 项断言）：

```powershell
dotnet run --project Tests/Brick2Life.Checks.csproj
```

GitHub Actions 在推送和 PR 时自动执行同一组检查，也支持手动触发；检查名称为 `Logic checks`。本地可运行 `pwsh -File Tests/RunLogicChecks.ps1`，默认日志保存在 `Tests/obj/logic-checks/`。CI 日志以 `logic-checks-logs` 附件保留 14 天。自动检查范围为 Core、Application、Vision、Battle 的纯 C# 逻辑，不包含 Unity 场景、渲染或 Windows 构建。工作流见 [logic-checks.yml](.github/workflows/logic-checks.yml)，适用范围与门禁说明见 [CI 指南](docs/logic-ci-guide.md)。

Unity 检查在独立临时工程运行，可通过 `-UnityPath` 指定编辑器：

```powershell
pwsh -File Tests/RunSimulationCameraMetadataChecks.ps1
pwsh -File Tests/RunSimulationLightingChecks.ps1
pwsh -File Tests/RunSimulationDualWindowChecks.ps1 -CheckClass GeneratedDefenseRoundChecks
```

Windows x64 构建可用菜单 `Brick2Life/Build/Windows x64`，或关闭当前工程编辑器后执行：

```powershell
pwsh -File Tests/BuildWindows.ps1
```

构建入口检查程序集和缺失脚本，输出 `Builds/Brick2Life/Brick2Life.exe`。本次验证结果见架构说明。

## 历史与授权

验证结论、资料分类和历史证据入口见 [验证资料索引](docs/verification/README.md)。`.scratch/` 保留需求、任务和小型文字记录，完整截图、扫描中间数据与隔离工程默认仅保存在本地；必要测试输入放入 `Tests/Fixtures/`。旧资料的范围按原验证日期和版本判断，不代表当前主线能力。

旧源码、场景、测试和专属算法已归档到 [Archive/BrickDefense](Archive/BrickDefense/INDEX.md)，退出 Unity 编译和默认检查。重构前基线 `b47a6ed` 已推送；恢复完整旧工程可使用该提交。旧算法按需求单独审查迁入。

字体和 uGUI 的来源及授权见 [第三方声明](THIRD_PARTY_NOTICES.md)。

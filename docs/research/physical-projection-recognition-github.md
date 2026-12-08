# 实体相机投影补偿与抗阴影识别：GitHub 检索与复用方案

检索日期：2026-12-07。关键词：`projector camera photometric radiometric compensation calibration`、`shadow invariant color classification Lab chromaticity board grid`。

## 功能范围与验收条件

- **范围**：修复实体 USB 相机在真实投影仪常亮、投影画面不均匀、相机支架/积木阴影、积木高度视差与色温漂移场景下识别率低或 `Unknown` 过多的结构性缺环：
  1. 实体相机接入实时投影输出命令（`SimulationRealProjectorOutput` -> `CellProjection`）并区分桌面层（`y=0`）与积木顶面层（`y=1`）；
  2. 将光度模型从“全局单标量环境光/增益”扩展为“100 格逐格空盘基准（黑场/全黑投影/参考白投影）”，吸收投影暗角、热点与固定暗斑；
  3. 引入线性光解码 + CIE $L^*a^*b^*$ 对立色度空间与双假设（动态阴影下空盘 vs 受阴影积木）判别，收紧格心采样（`5×5`，`inset = 0.32`）；
  4. 在实体相机窗口提供一键「投影光度校准」并持久化，未执行光度校准时也可退化到逐格均匀底色的 Lab 抗阴影分类。
- **验收**：纯 C# 逻辑测试覆盖强彩色投影叠加、投影暗角/局部暗斑、动态投影阴影遮挡空盘、动态阴影下红/绿积木、过曝未知拒绝、双层高度命令差异；既有 `Brick2Life.Checks` 与 Unity 实体相机接口保持兼容。

## 候选比较（实际阅读后筛选）

| 候选仓库 | 实际阅读范围与许可证 | 匹配点 | 差异与决定 |
| --- | --- | --- | --- |
| [microsoft/RoomAliveToolkit](https://github.com/microsoft/RoomAliveToolkit) | 阅读 `README.md`、`LICENSE`（MIT）及 `ProCamCalibration/ProCamEnsembleCalibration/ProjectorCameraEnsemble.cs` | C# 实现多投影仪-相机系统的联合标定与辐射/投影坐标映射概念 | 依赖 Kinect 深度流与 Direct3D/WCF 服务端，无法直接用于单目 USB RGB 相机与 Unity 跨平台逻辑层；**仅借鉴投影-相机逐格空间响应映射思路，不复制源码** |
| [taketwo/radical](https://github.com/taketwo/radical) | 阅读 `README.md`（MIT 授权声明，引用 IROS'16 论文） | 通过逆相机响应函数（CRF）与空间渐晕场（vignetting）校正将非线性像素还原到线性辐射照度 | C++ 库且强依赖 OpenCV/Ceres；**仅借鉴先线性化再校正空间亮度不均的思路，自编纯 C# 逐格空间基准** |
| [hbrandon15/color-accuracy-toolkit](https://github.com/hbrandon15/color-accuracy-toolkit) | 阅读 `README.md`、`main.py`（MIT License） | 强调在固定白平衡/锁曝光下先将图像反解码为线性 RGB，再转 CIE XYZ / CIELAB 计算色度与 $\Delta E$ | Python 脚本且面向 RAW + ColorChecker24 离线分析；**借鉴线性 sRGB → D65 XYZ → CIE $L^*a^*b^*$ 转换与色度解耦思路，以纯 C# 实现** |
| [vbhavank/Shadow-detection-using-LAB-color-space](https://github.com/vbhavank/Shadow-detection-using-LAB-color-space) | 阅读 `README.md`、`lab.py`（无独立 LICENSE 文件） | 利用 Lab 空间将亮度通道 $L^*$ 与色度通道 $(a^*, b^*)$ 分离以识别阴影区域 | Python + OpenCV 航拍阴影分割且阈值硬编码数据集，且未明示完整授权；**仅作“$L^*$ 承接阴影衰减、$(a^*,b^*)$ 保持颜色”的原理参考，不复制代码** |
| [BingyaoHuang/CompenNet](https://github.com/BingyaoHuang/CompenNet) | 沿用既有研究 [连续识别记录](continuous-recognition-physical-projector-github.md) 中的 `README.md` 与学术非商业限制说明 | 证明必须结合相机观测与实时投影输入进行逐像素光度建模 | PyTorch GPU 神经网络且受非商业许可限制；**不引入、不复制** |

## 整合与适配方案

- **无外部依赖与零源码复制**：全部新算法以纯 C# 编写于 `Assets/Scripts/Vision/`（`LabColor.cs`、`SpatialPhotometricProfile.cs`、`PhysicalBoardRecognizer.cs`），兼容 .NET 10 测试工程、Unity Windows 实机与 Android 构建。
- **接口与兼容边界**：
  1. 保留现有 `FixedGridRecognizer` 与 `ProjectedLightRecognizer` 接口及行为不变，确保既有仿真与基准测试零回归。
  2. 新增 `IProjectedPhysicalBoardCamera`（继承 `IPhysicalBoardCamera`）与 `IRealProjectorCommandSource`（位于 `Brick2Life.Simulation`），使 `SimulationRealProjectorOutput` 实时提供桌面层与积木顶面层的投影命令 `CellProjection`，`SimulationVisionMonitor` 在使用实体相机时优先调用 `PhysicalBoardRecognizer`。
  3. 新增 `PhysicalPhotometricCalibration` 与 `WindowsCameraWindow` 的「投影光度校准」入口，锁曝光下自动采集全黑投影与参考白投影空盘基准并持久化到 `PlayerPrefs`。

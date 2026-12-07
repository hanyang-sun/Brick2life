# 真实投影仪位置与积木顶面补偿

2026-12-07 在 GitHub 检索 `projector camera calibration structured light`、`projector extrinsic projection 3D`、`projection mapping calibrated projector 3D geometry`。目标是将实测镜头高度和水平位置接入现有真实投影，在斜投时将图案对准 2 cm 积木顶面，并保留底板四角的对齐精度。

| 候选 | 阅读范围和授权 | 匹配点、接入成本与取舍 |
| --- | --- | --- |
| procam-calibration | [README](https://github.com/kamino410/procam-calibration/blob/main/README.md)、[标定脚本](https://github.com/kamino410/procam-calibration/blob/main/calibrate.py#L128)、[MIT 许可证](https://github.com/kamino410/procam-calibration/blob/main/LICENSE)、[提交历史](https://github.com/kamino410/procam-calibration/commits/main/) | 用局部单应性取得投影像素对应，再以多姿态棋盘和 OpenCV 求内外参，棋盘尺寸决定平移量的单位。适合离线全量标定。Windows 需单独部署 Python 与 OpenCV，Android 未提供运行入口。借鉴统一物理单位和先确定底板像素对应的做法。 |
| SLStudio | [README](https://github.com/jakobwilm/slstudio)、[标定实现](https://github.com/jakobwilm/slstudio/blob/master/src/CalibrationWorker.cpp#L456)、[投影矩阵与三角化实现](https://github.com/jakobwilm/slstudio/blob/master/src/triangulator/Triangulator.cpp#L22)、[GPLv3 或商业授权](https://github.com/jakobwilm/slstudio/blob/master/LICENSE)、[提交历史](https://github.com/jakobwilm/slstudio/commits/master/) | 从投影内参和外参构造 3×4 投影矩阵，结合标定的投影光线恢复三维位置。项目有 Windows 桌面构建，README 将 Windows 投影输出列为需要更多硬件验证的功能。C++ 和 OpenCV 桌面链路需要额外的 Unity 接入层，Android 未列在支持矩阵内。借鉴投影像素、光心和空间表面之间的光线模型。 |

## 集成方案

用现有底板四角校准确定物理平面到投影像素的单应性。镜头高度与水平偏移都以厘米测量，水平偏移同时需要棋盘平面内的方向。以镜头光心为 `C=(cx,H,cz)`，积木表面点为 `P=(x,h,z)`。沿 `C→P` 延长至棋盘平面，交点的平面坐标为 `(H·(x,z) − h·(cx,cz)) / (H − h)`。该交点与 `P` 对应同一投影像素，经现有单应性即可求出顶面目标的像素坐标。这是针孔模型在已标定平面已知、光心实测条件下的推导。 [OpenCV 透视投影模型](https://docs.opencv.org/4.x/d9/d0c/group__calib3d.html)

四角标定记录实际投影方向和可由单应性表达的画幅偏移。用实测光心和相对竖直倾角设置独立的真实投影渲染相机，再按已标定光线推导输出像素坐标。用已确认的积木布局提供表面高度，每层按 2 cm 换算。真实投影复用现有图案及配置流程，底板网格和校准图案继续使用现有输出通道。桌面实时运行只需要 Unity C# 和 Shader。上述来源作为几何与标定流程参考，项目独立实现。

验收覆盖底板同一点、光心居中及偏置的一层顶面、翻转和旋转后的棋盘方位，以及旧校准配置加载。用 Unity 渲染检查投影像素随高度和镜头偏置移动。实机以四角校准后的格线和多位置 2 cm 积木顶面为对照。

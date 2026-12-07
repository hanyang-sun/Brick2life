# 相机辅助棋盘投影校准

检索日期为 2026-12-04。关键词为 projector camera calibration、structured light Gray code、planar projector alignment。目标是复用已保存的相机棋盘四角，在单台 Windows 投影仪上自动得到用于现有投影 Shader 的四角。验收使用合成透视变换检查解码、四角求解、覆盖和拒绝路径，再检查 Unity 投影输出。

| 候选 | 阅读范围和授权 | 采用的思路 |
| --- | --- | --- |
| [procam-calibration](https://github.com/kamino410/procam-calibration) | 阅读 README、[图案生成](https://github.com/kamino410/procam-calibration/blob/main/gen_graycode_imgs.py)、[标定脚本](https://github.com/kamino410/procam-calibration/blob/main/calibrate.py)及 [MIT LICENSE](https://github.com/kamino410/procam-calibration/blob/main/LICENSE)。Python、OpenCV 依赖，面向多组棋盘姿态与内外参。 | 用已知明暗条纹建立像素对应。项目已有棋盘平面和单应性矩阵，直接用少量平面样点，无需多姿态拍摄。 |
| [OpenCV structured_light](https://github.com/opencv/opencv_contrib/tree/4.x/modules/structured_light) | 阅读 [GrayCodePattern 实现](https://github.com/opencv/opencv_contrib/blob/4.x/modules/structured_light/src/graycodepattern.cpp)及文件内 BSD 授权声明。C++ 模块，Unity 接入需要额外原生包。 | 用正反二值条纹和黑白参考判断投影覆盖与位码可信度。采用简单格雷码原理，独立编写 C# 平面校准。 |

由 Unity 第二屏直接投图案，从现有 USB 相机预览采集。用局部高对比样点建立相机到投影坐标的单应性，并用第五个点复核。成功后写入现有 ProjectorWarpConfig 和校准 JSON。以上仓库仅用于思路参考，未导入第三方源码或依赖。Android 沿用现有路径，相机辅助校准在支持实机 USB 相机的 Windows 编辑器和 Player 提供。

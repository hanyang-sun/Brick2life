# 实体相机、投影时序与遮挡保护

2026-12-12。检索 GitHub 和公开源码，关键词为 `ROS2 message_filters timestamp cache getElemBeforeTime`、`projector camera measure latency black white frames`、`OpenCV foreground shadow detection MOG2`。依据 README、架构和全项目改进建议，目标是让相机只使用对应时刻已经输出的画面，丢帧、遮挡和断线期间不提交布局，恢复后重新累积有效观测。

| 仓库与阅读范围 | 许可证和维护方式 | 取舍 |
| --- | --- | --- |
| [ros2/message_filters](https://github.com/ros2/message_filters) 的 README、LICENSE、[cache.hpp](https://github.com/ros2/message_filters/blob/rolling/include/message_filters/cache.hpp) | BSD-3-Clause，随 ROS 2 分支维护 | 按时间查找前驱消息，缺失时返回空。采用有界时间缓存，匹配时包含相等时间并检查最大间隔。C++ 与 ROS 消息依赖不适合 Unity。 |
| [joshuabardwell/fpv-latency-tool](https://github.com/joshuabardwell/fpv-latency-tool) 的 README、[core/detection.py](https://github.com/joshuabardwell/fpv-latency-tool/blob/main/core/detection.py)、pyproject.toml | 版本 0.2.2，项目元数据声明 MIT，未找到独立 LICENSE | 通过亮度跃迁估计画面延迟。这里直接利用已有黑白校准的稳态亮度定位过半时刻，排除弱响应及断帧。无需离线双屏录像、Python 或 Qt。 |
| [opencv/opencv](https://github.com/opencv/opencv) 的 README、LICENSE、[bgfg_gaussmix2.cpp](https://github.com/opencv/opencv/blob/5.x/modules/video/src/bgfg_gaussmix2.cpp) | Apache-2.0，OpenCV 主线维护 | MOG2 通过亮度衰减和色差分离阴影与背景。已有逐格色彩补偿，继续使用其未知格结果，冻结大范围不确定观测并清除候选，不引入逐像素模型，避免静止积木被学习成背景。 |

只借鉴机制，无外部代码、服务或运行时依赖。时序与过滤逻辑用离线 C#，可用于 Android；第二屏、驱动重连和真实光度校准按现有 Windows 接口接入。复用项目的相机新帧序号、单调时钟、黑白采集、投影坐标映射与稳定确认。通过纯逻辑测试覆盖时序边界和遮挡，通过 Unity 隔离工程检查投影缓存及断帧恢复。实际延迟与阴影误判率需用设备复测。

## 同日补查战斗异常提示

检索 `Unity RTS unit selection ring highlight` 和 `Unity tower defense blocked path indicator`。目标是逐个标明堵塞的入口或正在脱离积木的敌人，恢复时撤下标志。

| Unity C# 方案 | 阅读与取舍 |
| --- | --- |
| [Unity-RTS-Selection](https://github.com/lexonegit/Unity-RTS-Selection) | README、LICENSE（MIT，2022）和 [RTSSelection.cs](https://github.com/lexonegit/Unity-RTS-Selection/blob/master/RTS/Assets/RTS/RTSSelection.cs)。沿用按对象状态选中和取消的思路，状态来自已有寻路快照，无需物理射线选择。 |
| [QuickOutline](https://github.com/chrisnolet/QuickOutline) | Readme.md、License.txt（MIT，2018）和 [Outline.cs](https://github.com/chrisnolet/QuickOutline/blob/master/QuickOutline/Scripts/Outline.cs)。参考按可见性启停世界空间标识。额外轮廓材质不适合平面投影，改用现有环形贴图与对象池。 |

两者均为可离线运行的独立组件，不引入外部版本维护或 Android 插件依赖。仅借鉴思路。通过既有关卡和局部脱离检查验证标记数量、清除与暂停状态。

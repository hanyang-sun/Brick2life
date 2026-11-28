# 实体棋盘闭环的实现参考

2026-11-26。按调整后的范围实施 Windows USB 相机 → RGB 识别及稳定确认 → 现有关卡与战斗。以下包含最初一并检索的 HDMI 资料，实体投影接入暂缓。

| 候选与阅读依据 | 授权、关系与采用范围 |
| --- | --- |
| [gpvigano/VidStreamComp](https://github.com/gpvigano/VidStreamComp)，README、WebcamStream.cs 和 LICENSE 的既有实机接口检索 [记录](hardware-interface-probe-github.md) | MIT。WebCamTexture 生命周期与更新检查适用 Windows/Android。本次参考机制，直接复用项目探针实测过的原生 Unity 接口，不引入网络层或第三方代码。 |
| [UnityCsReference](https://github.com/Unity-Technologies/UnityCsReference)，README、LICENSE.md、Runtime/Export/Graphics/Display.bindings.cs | Unity Reference-Only License。原 HDMI 调研确认 Display.Activate 等接口。此次相机接入无需采用。 |
| [keijiro/KlakSpout](https://github.com/keijiro/KlakSpout)，README、SpoutSender 源与许可证已见 [既有比较](screenberry-spout-github.md) | Unlicense，现有可选编辑器实验出口，不参与当前相机输入。 |

相机图像用四点单应性标定棋盘，从实拍样块取色，连续读取新帧并沿用布局确认和关卡数据链。仅使用原生 Unity 相机接口，无新增第三方依赖。

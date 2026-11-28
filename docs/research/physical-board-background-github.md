# 实体棋盘底色标定

2026-11-26。检索固定棋盘、空格背景参照与逐格取色。验收为从真实 RGB 点击空格取得底色，存入现有本地标定，并用于识别三个候选：空格、红积木、绿积木。

| 来源与阅读内容 | 采用范围 |
| --- | --- |
| [Chess-Board-Analyzer](https://github.com/Canberk350/Chess-Board-Analyzer)，README、chess_board_analysis.py 中空盘参考、absdiff 和格心区域占用判定 | 该方案对比分格灰度和整张空盘。本项目借鉴空盘作为显式观测参照，只采一个均匀空格颜色。未找到许可证，不复制代码。 |
| [kaya-go/moku](https://github.com/kaya-go/moku/blob/76131c7e/src/moku/grid.py)，[已有检索](fixed-grid-recognition-github.md)读取 grid.py、README 及 AGPL-3.0 | 棋盘几何与检测结果分离；此处复用本项目已有四角映射和取样，不引入其他项目代码或模型。 |

使用现有归一化 RGB 距离、置信间隔和格内投票。已保存但缺少底色的标定先沿用旧规则，可单独补采底色；仿真仍沿用既有低饱和度规则。只基于相机像素，无额外依赖。

2026-11-27，补查 `fixed grid color threshold empty board occupancy`。已阅读 Chess-Board-Analyzer 的参考图和阈值调节实现，以及[既有固定格检索](fixed-grid-recognition-github.md)中的 tangram analyzer 格心取样说明（MIT）。前者将占用参照和颜色阈值分开，后者依赖 Lab 与另一种网格。此次沿用现成的 C# 颜色距离、棋盘底色和格内投票，仅对 USB 相机使用更宽的积木色样距离。使用偏色红绿、底色和容易混淆的样本作对照，不引入算法库或复制源码。

# 独立 USB 相机窗口

2026-11-26。检索 Unity Windows secondary window、Win32 CreateWindowEx 和 StretchDIBits。窗口需在现有 Unity 6.3 编辑器 Play 模式和 Windows x64 Player 才运行，预览随大小变化，关闭窗口仍可继续使用相机识别。

| 来源与阅读内容 | 采用决定 |
| --- | --- |
| [Windows-classic-samples](https://github.com/microsoft/Windows-classic-samples)，README、MIT LICENSE、[LearnWin32 HelloWorld 主程序](https://github.com/microsoft/Windows-classic-samples/blob/main/Samples/Win7Samples/begin/LearnWin32/HelloWorld/cpp/main.cpp) | C++ 样例演示原生可缩放窗口、消息路由和绘制生命周期。只参考机制，用 C# 声明系统调用，并使用 Unity 主线程已有消息泵。 |
| [MicrosoftDocs/win32](https://github.com/MicrosoftDocs/win32)，仓库许可证、GDI 位图文档和 Microsoft Learn 的 [StretchDIBits 实参说明](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/nf-wingdi-stretchdibits) | 参考系统接口说明，使用 32 位位图等比例预览；不复制外部实现。 |
| [Brick2Life](https://github.com/hanyang-sun/Brick2life) 现有 SimulationDualWindowSession 和 SimulationProjectionWindow | 现有 EditorWindow 只在编辑器编译，无法复用到 Windows Player。沿用独立窗口操作习惯，共用现有相机流和标定逻辑。 |

Windows 使用系统窗口，无新增包或独立进程。Unity 主线程处理标定动作，通过归一化画面坐标保持缩放后的点选一致。测试检查真实系统窗口、不同大小下的预览坐标、关闭后保留采集会话；其他平台不编译桌面窗口。

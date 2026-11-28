# USB 相机驱动属性

2026-11-26。检索 DirectShow capture filter property pages、ISpecifyPropertyPages、IAMCameraControl 和 IAMVideoProcAmp。范围是在现有相机窗口打开选定设备自己的驱动调节页。

| 来源与阅读内容 | 采用范围 |
| --- | --- |
| [AForge.NET](https://github.com/andrewkirillov/AForge.NET)，README、LGPL v3 许可、VideoCaptureDevice.DisplayPropertyPage、FilterInfo 的 FriendlyName 和设备绑定 | 参考区分正在取流的设备与用于属性页的独立 filter，不引入库、代码或新取流路径。 |
| [MicrosoftDocs/win32](https://github.com/MicrosoftDocs/win32/blob/docs/desktop-src/DirectShow/displaying-a-filters-property-pages.md)，仓库许可证及系统枚举、属性页调用示例 | 采用系统设备枚举和属性页 API，通过 Windows COM 显示驱动所支持的控制，包括自动/手动模式。实现使用独立 STA 线程，按设备名匹配，管理 COM 引用和窗口生命周期。未复制示例实现。 |
| [Windows-classic-samples](https://github.com/microsoft/Windows-classic-samples)，README、MIT 根许可证、AmCap 样例 | 原型设备已有 AMCap 属性页证据。该样例还包含完整捕获图，项目继续使用 Unity WebCamTexture，只加入属性设置入口。 |

驱动页打开前暂释 Unity 数据流，关闭后恢复原采集请求。读取标准硬件控制的前后值以提示重新标定。设备未公开的项目由驱动禁用或隐藏，仍可使用原系统相机设置入口。无新增包。

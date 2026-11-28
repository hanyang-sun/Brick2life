# USB 相机参数页

2026-11-26。检索 WebCamTexture 分辨率与帧率请求、Windows 相机属性、桌面位图缩放。

| 来源与阅读内容 | 采用范围 |
| --- | --- |
| [VidStreamComp](https://github.com/gpvigano/VidStreamComp)，README、WebcamStream.cs、MIT 许可，原始比较见[接口复测](hardware-interface-probe-github.md) | 沿用 WebCamTexture 的参数与帧更新机制，只在停止或新建时应用采集组合。[Unity 构造函数文档](https://docs.unity.com/en-us/engine/6000.5/script-reference/unityengine/webcamtexture/ctor)说明实际模式由设备协商。 |
| [AForge.NET](https://github.com/andrewkirillov/AForge.NET)，README、LGPL v3 许可、VideoCaptureDevice.DisplayPropertyPage 与 FilterInfo | 支持独立的设备属性页，但依赖 DirectShow，属性对话框和重新占用设备会打断 Unity。此次不用其实现或引入取流依赖。 |
| [MicrosoftDocs/win32](https://github.com/MicrosoftDocs/win32)，许可证和 DIB 文档见[独立窗口比较](usb-camera-window-github.md)，[Windows 11 相机设置](https://learn.microsoft.com/en-us/windows/apps/develop/camera/launch-camera-settings) | 用系统入口设置设备支持的光学与图像控件，保留 Unity 采集；原生窗口降采样使用 GDI HALFTONE。 |

项目内实现请求参数、独立预览限速与实测接收率。预览消费新帧并复用像素缓冲，只有识别采样才生成独立 RGB 数据。Windows 下验证原生参数页；其他平台不新增桌面界面。未引入第三方代码和依赖。

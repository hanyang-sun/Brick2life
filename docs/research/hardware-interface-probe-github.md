# USB 与 HDMI 接口独立复测

检索日期为 2026-11-23。本次仅验证 GF100 的 Windows/Unity 连续取流入口、实际帧尺寸及图像内容，并枚举 HDMI 扩展显示器，不接入识别器、不改变主项目场景及曝光/白平衡。

检索关键词为 `Unity WebCamTexture camera preview`、`Unity webcam WebCamTexture MIT license`、`Unity multi display projector`。已阅读项目 README、架构文档和当前取流实现；当前没有 `docs/brick2life-development-plan.md`。

| 候选与实际阅读文件 | 授权 | 匹配点及差异 | 采用决定 |
| --- | --- | --- | --- |
| [alumican/realtime-subtitles-camera](https://github.com/alumican/realtime-subtitles-camera)，README、`Assets/Scripts/WebCamController.cs` | 源文件明确声明 MIT，作者 Yukiya Okuda，2020 | 按设备名称构造并启动 WebCamTexture；附带字幕、翻译和 Unity UI，不提供实际新帧计数、超时和完整释放 | 只参考设备选择与启动机制，不引入原代码及其他功能 |
| [gpvigano/VidStreamComp](https://github.com/gpvigano/VidStreamComp)，README、`UnityProject/VidStreamComp/Assets/VidStreamComp/Scripts/WebcamStream.cs`、`LICENSE.txt` | MIT，Giovanni Paolo Viganò，2018 | 对设备名称、纹理尺寸、更新状态及启停封装，支持 Windows/Android；整体包含本次不需要的网络流层，源项目要求 Unity 2017.1+，不能据此宣称已验证 Unity 6 | 参考生命周期与纹理更新分离，不新增插件依赖 |
| [asus4/TextureSource](https://github.com/asus4/TextureSource)，README、`Packages/com.github.asus4.texture-source/Runtime/WebCamTextureSource.cs`、根 LICENSE 指向的路径 | README 声明 MIT；本次未读取包内完整许可，不复制代码 | 处理初始小纹理、更新标志和旋转/镜像，UPM 插件成本高于一次性接口复测 | 仅作思路参考 |

GitHub API 查询受到速率限制；已通过公开 raw 文件读取上表明确列出的实现。没有复制或改编第三方实现，也没有新增第三方依赖，因此无需修改第三方声明。

## 实施及验收

在 `output/hardware-interface-test/unity-probe` 建立独立的最小 Unity 项目，使用本仓库已有归档相机的原生 `WebCamTexture` 机制重写一次性探针。通过严格设备名 `USB Camera` 避免自动打开内置相机。仅在 `Update` 的 `didUpdateThisFrame` 为真且纹理尺寸有效时计数；请求 1280×720/60 fps，与实际传入的帧率分开记录。保存实际帧、亮度范围及黑帧比例，不把驱动接受请求当成验收通过。测得帧率为 Unity 主循环收到的更新率，不作为传感器扫描周期或硬件时序证明。

探针在独立进程运行，不加载 Brick2Life 主场景。记录 Unity 可见显示器，第二屏缺失时如实保留未测状态。HDMI 显示测试必须有实际投影画面及现场确认；显示器枚举本身不足以证明投影成像。超时及正常结束均释放相机。

## 2026-11-23 实测进展

最初 DirectShow 测试出现约 1 fps 的黑帧，Unity 测试只有启动阶段更新、随后超时。MJPG、720p/60 fps 的请求本身不能证明实际收到有效图像，降至 640×480/30 fps 也曾失败。

用户随后提供 AMCap2 属性截图 `D:/下载/QQ20261123-110719.png`，确认其正常出图设置为 1280×720、60.000 fps、MJPG。关闭 AMCap2 后，以相同设置再次测试，DirectShow 8.012 秒读取 479 帧，约 60.03 fps，读取失败 0 次，保存的图像经检查包含正常桌面与棋盘。

随后 Unity 原生 WebCamTexture 请求 1280×720/60 fps，实际返回 1280×720。预热后约 10.05 秒收到 600 次新帧更新，约 59.86 fps，抽样黑帧 0 次；保存图像经检查可以看到真实棋盘与绿色积木。WebCamTexture 没有在该探针中公开实际像素压缩格式，不能把 DirectShow 的 MJPG 协商结果视作 Unity 格式证明。

初次黑帧原因尚未定位。成功复测说明当前接口可以取流，不能反推是修改压缩格式、关闭 AMCap2 或某次设备状态变化单独修复了问题。记录保留早期失败与后续成功，复测报告统一在 `output/hardware-interface-test/`。用户明确暂不连接 HDMI，本轮不进行投影验收。

关闭相机及独立 Unity 进程后，以相同设置再次启动，预热后约 10.05 秒收到 598 次新帧更新，约 59.69 fps，抽样黑帧 0 次；第二次保存图像同样通过查看确认。本轮结论为 USB 与 Unity 相机接口短时测试通过，尚未接入持续识别和几何标定。汇总结果见 `output/hardware-interface-test/interface-summary.json`。

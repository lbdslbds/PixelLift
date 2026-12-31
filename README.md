# PixelLift

面向 Windows 的本地图像超分工具。使用 WinUI 3、.NET 11 与 Windows ML，在本机以 SPANV2 ×4 将图片宽高分别放大四倍。

模型由用户在设置中下载，便携压缩包不包含模型权重。程序按 NPU、GPU、CPU 的顺序尝试推理，保存为保留透明通道的 PNG。

权重来自 [NTIRE 2026 Efficient Super-Resolution · Team XiaomiMM](https://github.com/Amazingren/NTIRE2026_ESR/blob/4592ce6db68b395699f13e7e2a4e3baf317ef1c6/INSTALL_team22_xiaomiMM.md)。

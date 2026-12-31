# PixelLift

适用于 Windows 的本地图像超分软件。使用 WinUI 3、.NET 11 和 Windows ML，搭配 SPANV2 ×4 把图像宽高分别放大 4 倍。图片在本机处理，无需上传。

[下载 x64 便携版](https://github.com/lbdslbds/PixelLift/releases/latest/download/PixelLift-win-x64-portable.zip) · [下载 ARM64 便携版](https://github.com/lbdslbds/PixelLift/releases/latest/download/PixelLift-win-arm64-portable.zip) · [所有版本与 SHA-256 校验值](https://github.com/lbdslbds/PixelLift/releases)

![PixelLift 深色模式下的图片对比视图](docs/preview.png)

## 第一次使用

1. Intel 和 AMD 电脑通常选择 **x64**。搭载骁龙等 ARM 处理器的 Windows 电脑选择 **ARM64**。完整解压到有写入权限的文件夹，运行 `PixelLift.exe`。保留同目录中的 DLL、资源和子文件夹。
2. 打开 **设置 → 模型管理 → 下载模型**。便携包不包含 SPANV2 ×4 权重，程序也不会在启动时自动下载。下载约 552 KiB，校验通过后保存到 `Data\Models`。
3. 如需 NPU 加速，可在 **设置 → 硬件加速 → 配置加速** 中让 Windows ML 获取与本机匹配的认证组件。已安装的兼容组件会自动注册。
4. 拖入一张图片或按 **Ctrl+O** 选择文件。点击 **开始超分**，指定 PNG 保存位置。完成后可拖动对比滑块查看左右差异。拖入多张图片或文件夹会自动进入批量模式。

程序目录中的 `Data\theme.txt` 保存跟随系统、浅色或深色的选择。升级时可将旧目录的 `Data` 文件夹复制到新版目录。模型可以在设置中删除或重新下载。

<details>
<summary>查看模型下载与硬件加速设置</summary>

![PixelLift 设置页面](docs/settings.png)

</details>

## 批量超分

1. 将多张图片、整个文件夹或两者一起拖到主界面。也可以用 **选择图片** 多选，或点击 **选择文件夹**。程序递归扫描子文件夹，跳过不支持的格式和已在队列中的路径。点击标题栏的 **批量处理** 可将当前单图加入空队列。
2. 在右侧点 **选择目录**，再点 **开始批量超分**。未预选目录时，开始前会弹出选择器。所有结果保存到所选目录，不复制目录层级。例如两张不同的 `海岸.jpg` 会依次保存为 `海岸_4x.png` 和 `海岸_4x (2).png`，已有文件不会被覆盖。
3. 左侧逐张显示处理状态、百分比和结果文件名。右侧显示总进度及成功、失败数量。每张图权重相同，失败项也计入已处理数量。单张失败后队列继续，修复文件后可单独重试失败项。
4. **取消处理** 会保留已完成的 PNG，删除正在写入的临时文件。在本次会话中点击 **继续处理** 会跳过成功项。**清空队列** 只移除任务。点击 **打开输出目录** 可查看结果。

![批量超分队列、输出目录选择和总进度](docs/batch.png)

## 设备与图像

- 目标系统为 Windows 10 2004（内部版本 19041）及更高版本。NPU 的动态组件获取需要 [Windows 11 24H2 或更新版本、受支持的设备和兼容驱动](https://learn.microsoft.com/windows/ai/new-windows-ml/supported-execution-providers)。
- 按 **NPU → GPU → CPU** 逐个尝试。加速设备不能完整运行模型，或者执行中出错时，会从头改用下一个设备。界面显示实际完成任务的设备和推理后端。没有独立显卡也可以使用。
- 支持单帧 PNG、JPEG、BMP 和 WebP 输入，解码能力取决于 Windows 已安装的图像编解码器。原图上限为 6400 万像素，单边不超过 32768 像素。输出为 8 位 sRGB RGBA PNG，处理 EXIF 方向，透明通道使用双线性插值，不复制原始元数据。
- 例如 1920 × 1080 会得到 7680 × 4320。像素总量变为 16 倍，建议预留足够磁盘空间。预览长边最多 4096 像素，不影响保存的分辨率。导出时先写入同目录临时文件，完成后再替换目标文件，取消时保留原文件。

## 模型来源

使用 [NTIRE 2026 Efficient Super-Resolution · Team XiaomiMM](https://github.com/Amazingren/NTIRE2026_ESR/blob/4592ce6db68b395699f13e7e2a4e3baf317ef1c6/INSTALL_team22_xiaomiMM.md) 的 [team22_spanv2_c2.pth](https://github.com/Amazingren/NTIRE2026_ESR/blob/4592ce6db68b395699f13e7e2a4e3baf317ef1c6/model_zoo/team22_spanv2_c2.pth)，固定到具体提交并验证 SHA-256。

```text
FCA2743272B8A7FB32931ED3287454173C7D209F204CB2F58084EE868414D371
```

程序仅从已验证的权重中读取 26 个原始浮点张量，在内存构建 ONNX 图。无需 Python 或 PyTorch，不执行 Pickle。图像按最大 192 × 192 分块推理，内部边界各保留至少 16 像素上下文，按行写入 PNG。上游许可见 [第三方声明](THIRD-PARTY-NOTICES.txt)。

## 从源码构建

需要 Windows、[.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) 和 PowerShell 7。发布 Native AOT 版本还需 Visual Studio 或 Build Tools 的 C++ 桌面开发工具、对应架构的 MSVC 编译工具和 Windows SDK。

```powershell
dotnet run --project PixelLift/PixelLift.csproj -p:Platform=x64
dotnet run --project tests/EngineChecks.csproj -p:Platform=x64
./build/portable.ps1 -Arch x64
./build/portable.ps1 -Arch arm64
```

集成测试会把模型下载到测试输出目录，检查校验失败、参考张量、设备回退、分块边界、透明度和取消写入。批量测试覆盖 Windows 拖放数据、递归导入、去重、进度、同名输出和单张失败后的继续处理。便携包输出到 `artifacts`，构建脚本检查运行库、资源与模型排除规则。依赖版本由两个 `packages.lock.json` 文件锁定。可用下面的命令检查直接与间接依赖的稳定版更新。

```powershell
dotnet package list --project PixelLift/PixelLift.csproj --outdated --include-transitive
dotnet package list --project tests/EngineChecks.csproj --outdated --include-transitive
```

[推理测试](https://github.com/lbdslbds/PixelLift/actions/workflows/checks.yml) · [双架构 Native AOT 构建](https://github.com/lbdslbds/PixelLift/actions/workflows/portable.yml)

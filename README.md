# BILE Studio

面向 EasyTech 风格 BILE 动画资源的 Windows 编辑工作台。打开 BIN、配套 XML 和图集，就能检查动画层级与时间线、预览素材，并对支持的字段做修改。导出的是独立的候选 BIN，原始文件不会被覆盖。

[**下载中文版 Windows x64 便携包（rc.3）**](https://github.com/hellow0rld-lyh/BILE-Studio/releases/download/v0.1.0-rc.3/BILEStudio-WPF-Windows-x64-zh-CN.zip) · [SHA-256 校验文件](https://github.com/hellow0rld-lyh/BILE-Studio/releases/download/v0.1.0-rc.3/BILEStudio-WPF-Windows-x64-zh-CN.zip.sha256) · [中文版操作教程](docs/USER_GUIDE.md) · [rc.3 发布说明](https://github.com/hellow0rld-lyh/BILE-Studio/releases/tag/v0.1.0-rc.3)

**rc.3 是未签名的 WPF 中文预发布。** ZIP 自带所需的 .NET 运行时，不用另装 .NET。自动构建、测试与启动检查已通过；人工桌面操作和目标游戏内验收尚未完成。

## 快速启动：中文版 WPF

1. 下载上面的 ZIP 和 SHA-256 校验文件，放在同一个文件夹里。可用 PowerShell 比对：

   ```powershell
   Get-FileHash .\BILEStudio-WPF-Windows-x64-zh-CN.zip -Algorithm SHA256
   Get-Content .\BILEStudio-WPF-Windows-x64-zh-CN.zip.sha256
   ```

2. 两个哈希一致后，完整解压 ZIP。打开解压后的文件夹，双击 **`WC4.AnimationStudio.Editor.exe`**。不要在压缩包里直接运行，也不要只把 EXE 单独拖出来。
3. 想拿一张 PNG 做动画，或打开已有 BIN 做受限编辑，按[中文版教程](docs/USER_GUIDE.md)里的实际中文按钮操作。

## 选哪个入口？

| 入口 | 适合做什么 |
| --- | --- |
| **WPF 中文编辑器（rc.3 便携包）** | 整理图集、图层和关键帧，在时间线中制作和预览动画工程。工程编辑不等于可写回任意游戏 BIN。 |
| **PySide6 工作台** | 打开现有 BILE 资源，检查图集、轨道和关键帧，修改已支持的字段，生成并验证候选 BIN。 |
| **CLI / .NET Core** | 运行项目检查、采样及受支持的导出流程，也可供 PySide6 调用。 |

rc.3 便携包不包含独立 CLI 或 PySide6。需要它们时可按[源码构建说明](RELEASE_PROCESS.md)准备环境，或参考[旧 rc.2 多入口预览包](https://github.com/hellow0rld-lyh/BILE-Studio/releases/tag/v0.1.0-rc.2)及其中的 START-HERE.md。旧包的安装 .NET、运行 DLL 步骤不适用于 rc.3 的中文便携包。

## 第一次编辑现有 BILE

1. 复制资源文件备用。把同名的 BIN、XML 和图集放在一起，例如 unit.bin、unit.xml、unit.webp（也可以是 unit.png）。
2. 在 PySide6 工作台打开 BIN，检查图集是否加载正确，再预览动作和时间线。
3. 只修改界面开放的字段，例如支持的颜色、变换或锚点。建立工程后，修改按顺序记录，工程引用外部资源，不会把原始素材复制进去。
4. 预检、生成候选 BIN，再用独立验证重放这批修改并比较输出字节。确认离线结果后，再用副本做目标游戏内验证。

**目前的边界：** BILE v2 只读；v3/v4 只支持已验证字段的保守编辑，未知字节保留原样。暂不支持任意结构增删或无模板生成通用 BILE。Spine 3.8/4.1 仅支持文档覆盖范围内的只读审阅和部分预览，不支持写回。离线预览与校验不等于游戏兼容。

## 文档与开发

- [使用及技术文档](docs/README.md)：文件格式、编辑操作、工程模型和候选验证。
- [从源码构建与测试](RELEASE_PROCESS.md)：Windows 构建、测试与打包。
- [源码来源与依赖许可](docs/PROVENANCE.md)：.NET 工具链、导入代码和第三方依赖。

## 许可证与旧项目

BILE Studio 以 [GPL-3.0-only](LICENSE) 发布，复用的前端代码保留[原 MIT 声明](LICENSES/MIT.txt)。[旧版 BILE Workbench](https://github.com/hellow0rld-lyh/EasyTech-BILE-PySide6-Desktop) 是独立项目，保留自己的 MIT 版本和发布；使用 BILE Studio 不需要安装旧项目。

本项目不附带游戏原始资源或私有测试样本，也不代表 EasyTech 官方。

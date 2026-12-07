# BILE Studio

面向 EasyTech 风格 BILE 动画资源的 Windows 编辑工作台。打开 BIN、配套 XML 和图集，就能检查动画层级与时间线、预览素材，并对支持的字段做修改。导出的是独立的候选 BIN，原始文件不会被覆盖。

[**下载 Windows x64 预览包**](https://github.com/hellow0rld-lyh/BILE-Studio/releases/download/v0.1.0-rc.2/BILEStudio-Windows-x64-preview.zip) · [SHA-256 校验文件](https://github.com/hellow0rld-lyh/BILE-Studio/releases/download/v0.1.0-rc.2/BILEStudio-Windows-x64-preview.zip.sha256) · [v0.1.0-rc.2 发布说明](https://github.com/hellow0rld-lyh/BILE-Studio/releases/tag/v0.1.0-rc.2)

**当前是未签名的预发布。** ZIP 包含 WPF 和 CLI 的 .NET 程序集、PySide6 前端源码及构建源码，不是免依赖的便携 EXE。Windows 自动测试和打包已通过；人工桌面验收和目标游戏内验收尚未完成。

## 选哪个入口？

| 入口 | 适合做什么 |
| --- | --- |
| **PySide6 工作台** | 打开现有 BILE 资源，检查图集、轨道和关键帧，修改已支持的字段，生成并验证候选 BIN。 |
| **WPF 编辑器** | 整理图集、图层和关键帧，在时间线中制作和预览动画工程。工程编辑不等于可写回任意游戏 BIN。 |
| **CLI / .NET Core** | 运行项目检查、采样及受支持的导出流程，也可供 PySide6 调用。 |

## 快速启动

下载 ZIP 和校验文件，比较以下输出中的 SHA-256；一致后完整解压，并进入解压目录。

~~~powershell
Get-FileHash .\BILEStudio-Windows-x64-preview.zip -Algorithm SHA256
Get-Content .\BILEStudio-Windows-x64-preview.zip.sha256
~~~

**WPF / CLI：** 安装 Windows x64 .NET 8 Desktop Runtime。启动 WPF，或用第二条命令检查 CLI 是否可用：

~~~powershell
dotnet .\Wpf\WC4.AnimationStudio.Editor.dll
dotnet .\Cli\WC4.AnimationStudio.Cli.dll sprite-api
~~~

**PySide6：** 安装 Python 3.11–3.13，在解压目录执行：

~~~powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e .\Source
.\.venv\Scripts\bile-workbench.exe
~~~

如需在 PySide6 中使用包内共享 Core，启动前设置下方变量。更多说明见包内 START-HERE.md。

~~~powershell
$env:BILE_CORE_CLI = (Resolve-Path .\Cli\WC4.AnimationStudio.Cli.dll).Path
.\.venv\Scripts\bile-workbench.exe
~~~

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

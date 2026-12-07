# BILE Studio Windows x64 中文快速开始

预览包源码提交：`SOURCE_COMMIT_PLACEHOLDER`。解压后的 Source 文件夹包含与该版本对应的源码和构建脚本。请选择下面一个入口，不需要安装旧版 Workbench。

## 第一步：校验并解压

从 [GitHub 发布页](https://github.com/hellow0rld-lyh/BILE-Studio/releases) 下载 Windows 预览 ZIP 和同名 .sha256 文件。在下载目录打开 PowerShell：

~~~powershell
Get-FileHash .\BILEStudio-Windows-x64-preview.zip -Algorithm SHA256
Get-Content .\BILEStudio-Windows-x64-preview.zip.sha256
~~~

确认两个 SHA-256 一致后完整解压。下面的启动命令都在解压后的目录运行；不要直接在 ZIP 里运行。

## 启动 WPF 或 CLI

安装 Windows x64 的 **.NET 8 Desktop Runtime**。第一条命令打开 WPF 编辑器；第二条确认 CLI 能正常返回接口信息。

~~~powershell
dotnet .\Wpf\WC4.AnimationStudio.Editor.dll
dotnet .\Cli\WC4.AnimationStudio.Cli.dll sprite-api
~~~

在 WPF 主窗口可通过 **Import BILE as project** 检查已有 BIN，或点「通用动画制作…」用自己的 PNG 制作动画工程。

## 启动 PySide6 工作台

安装 Python 3.11–3.13，再运行下面三条命令。pip 会从你配置的软件源安装依赖。

~~~powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e .\Source
.\.venv\Scripts\bile-workbench.exe
~~~

如果要在 PySide6 中使用包内的 .NET Core 功能，先装好上述 .NET 运行时，再在同一个 PowerShell 窗口启动：

~~~powershell
$env:BILE_CORE_CLI = (Resolve-Path .\Cli\WC4.AnimationStudio.Cli.dll).Path
.\.venv\Scripts\bile-workbench.exe
~~~

第一次编辑请使用资源副本。将同名 BIN、XML 和图集放在一起，打开 BIN、预览动作，再尝试改一个支持的字段。候选 BIN 要另存为，不能覆盖原文件。

## 本预览版的边界

预览包未签名，不包含游戏原始资源。BILE v2 只读；v3/v4 仅支持已验证字段的受限编辑。暂不支持无模板生成任意 BILE。通过离线或自动化验证不等于通过人工桌面或游戏内验收。

[使用手册](https://github.com/hellow0rld-lyh/BILE-Studio/blob/main/docs/USER_GUIDE.md) · [CLI 参考](https://github.com/hellow0rld-lyh/BILE-Studio/blob/main/docs/CLI_GUIDE.md)

---

# BILE Studio Windows x64 preview

Source revision `SOURCE_COMMIT_PLACEHOLDER`. The full source and build
scripts for the assemblies in this preview are in `Source`.

## Start WPF and the CLI

Install the Windows x64 .NET 8 Desktop Runtime. Open PowerShell in this
directory and run:

```powershell
dotnet .\Wpf\WC4.AnimationStudio.Editor.dll
dotnet .\Cli\WC4.AnimationStudio.Cli.dll sprite-api
```

## Start PySide6

With Python 3.11, 3.12 or 3.13 installed, run the following from this
directory. Pip installs the dependencies from its configured upstream index.

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e .\Source
.\.venv\Scripts\bile-workbench.exe
```

To enable shared Core features, opt in to the included CLI and then launch
PySide6. The frontend uses the installed dotnet host for the managed assembly.

```powershell
$env:BILE_CORE_CLI = (Resolve-Path .\Cli\WC4.AnimationStudio.Cli.dll).Path
.\.venv\Scripts\bile-workbench.exe
```

The pre-release is unsigned. Existing-BILE byte preservation and the
restricted overlay workflow apply. General new BILE generation remains NoGo.

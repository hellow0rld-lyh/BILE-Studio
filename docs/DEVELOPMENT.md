# BILE Studio 开发与测试

在 BILE-Studio 仓库工作，不需要克隆旧 Workbench 或 WC4 工程。Windows 开发环境为 Git、.NET 8 SDK 和 Python 3.11–3.13；运行 WPF 另需相应的 Windows Desktop Runtime。

## 目录

| 路径 | 用途 |
| --- | --- |
| dotnet/src/Core | 格式模型、播放、工程与编译组件 |
| dotnet/src/Cli | CLI 入口及协议 |
| dotnet/src/Wpf | WPF 主编辑器与精灵制作窗口 |
| src/bile_workbench | Python/PySide6 工作台和 Core 桥接 |
| dotnet/tests/Core、tests | 托管测试与 Python 测试 |
| packaging、.github/workflows | Windows 构建、预览包和 CI |

## 从干净 checkout 验证一次

在仓库根目录执行。需要第三方依赖时，由包管理器从已配置来源安装。

~~~powershell
py -3.11 -m venv .venv
$python = ".\.venv\Scripts\python.exe"
& $python -m pip install -e .
dotnet restore BILE.Studio.sln
dotnet build BILE.Studio.sln -c Release --no-restore
dotnet test dotnet/tests/Core/WC4.AnimationStudio.Tests.csproj -c Release --no-build --no-restore
$env:QT_QPA_PLATFORM = "offscreen"
$env:WC4_ANIMATION_TEST_CLI = (Resolve-Path dotnet/src/Cli/bin/Release/net8.0/WC4.AnimationStudio.Cli.exe).Path
& $python -m pip check
& $python -m unittest discover -s tests -v
& $python tools/validate_repository_boundary.py
git diff --check
~~~

每步都应成功退出再进入下一步。保留 WC4_ANIMATION_TEST_CLI 设置，否则依赖真实 CLI 的测试可能被跳过。缺少外部私有夹具的测试会标为 Skip；记录通过、失败和跳过各自的数量。

## 改动时怎样验证

- **格式或字段**：先用自制小样本写正、负例，记录允许变动的字节。对不认识的字段保持原值，不得因为解析器能读取就打开写入。
- **编辑或保存**：除了 API 测试，走一次「修改 → 保存 → 完全退出 → 重开 → 预览」；若涉及候选 BIN，再独立验证。无桌面条件时明确记为没验。
- **打包**：本地 one-folder 构建和公开 Windows 预览 ZIP 是两种产物。按[发行流程](../RELEASE_PROCESS.md)分别核验入口、压缩包、对应源码和 SHA-256。不要用本地临时构建替换已发布附件。
- **游戏兼容**：单独记录游戏版本、样例和可复现的结果。CI、包内 CLI、人工桌面和游戏运行时是四种不同的证据。

只提交可公开、可复跑的代码和合成测试。不要提交游戏资源、内部抓取或私有测试素材；提交前跑仓库边界检查。报告问题时提供具体版本、入口、最小复现和错误，优先用自己有权公开的最小样例。

[产品和发布边界](../PRODUCT_GOVERNANCE.md) · [源码来源与许可](PROVENANCE.md)

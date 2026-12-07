# BILE-Studio

**BILE-Studio** 是面向 EasyTech 系列游戏动画资源的 Windows 桌面工作台与动画工程工具。它保留 BILE Workbench 的 PySide6 检查、预览、诊断和受限编辑能力，并在独立的 GPL-3.0-only 产品边界内接入 Animation Studio Core 的 .NET Core、CLI 和 WPF 工作流。

> [BILE Studio v0.1.0-rc.2](https://github.com/hellow0rld-lyh/BILE-Studio/releases/tag/v0.1.0-rc.2) 提供 Windows 预览包与 SHA-256 校验文件。包内包含 .NET 程序集与完整源码，PySide6 依赖按 `START-HERE.md` 安装。

> **Legacy Workbench baseline：** [v0.1.0-rc.1（旧版 MIT 公开预发布）](https://github.com/hellow0rld-lyh/EasyTech-BILE-PySide6-Desktop/releases/tag/v0.1.0-rc.1)
> BILE Studio 当前源码采用 GPL-3.0-only。随附旧版 MIT 通知。

[Legacy Workbench Windows x64 download](https://github.com/hellow0rld-lyh/EasyTech-BILE-PySide6-Desktop/releases/download/v0.1.0-rc.1/BILEWorkbench-Windows-x64.zip) · [SHA-256 校验文件](https://github.com/hellow0rld-lyh/EasyTech-BILE-PySide6-Desktop/releases/download/v0.1.0-rc.1/BILEWorkbench-Windows-x64.zip.sha256) · [Legacy Releases](https://github.com/hellow0rld-lyh/EasyTech-BILE-PySide6-Desktop/releases)

> 上方下载对应旧版 MIT 预发布。桌面交互及目标游戏兼容性需要独立验收。请先使用副本和实验文件，不要把唯一原始资源作为编辑目标。

## 能做什么

| 模块 | 当前能力 | 边界 |
|---|---|---|
| BILE 解析 | 严格读取 v2、v3、v4 容器、记录、引用和时间线结构。 | v2 只读；版本与字段语义按证据范围区分。 |
| 动画预览 | 动画层级、精灵/子动画引用、离散时间线、图集区域与参考点预览。 | 离线画面不代表游戏运行时画面完全一致。 |
| 保守编辑 | v3/v4 已验证字段的暂存编辑、撤销/重做、补丁导出和预检。 | 不开放任意增删元素、帧、Track 或字符串重排；playback_mode 不写回。 |
| Project Model / Edit Set | 以外部资源引用建立工程，记录有序、可审计的字段变更。 | Reference-only：工程不会把原始游戏资源复制进项目。 |
| Overlay Compiler | 顺序重放 Edit Set、逐步验证并生成独立候选 BIN。 | 不原位覆盖源 BIN。 |
| Canonical Validation | 独立重放变更并逐字节核对候选文件，输出验证结果。 | 离线验证不能证明目标游戏接受候选。 |
| Spine 只读审阅 | 对文档明确覆盖的 Spine 3.8/4.1 资源进行静态结构审阅与预览。 | 不是通用 Spine 编辑器；不提供 Spine 写回。 |
| 诊断与回归 | 结构诊断、候选差异、轨道影响范围和实验记录。 | 游戏内结论必须由独立人工/设备证据支持。 |
| 主题插件 | 加载外部 QSS 主题插件，支持文件夹和压缩包导入。 | 插件主题资源不等于可执行 Python 扩展。 |

详细的功能状态、格式约束与证据边界见[文档索引](docs/README.md)、[能力矩阵](CAPABILITY_MATRIX.md)和[来源与许可证记录](docs/PROVENANCE.md)。

## 下载与安装

1. 从 legacy [v0.1.0-rc.1 Release](https://github.com/hellow0rld-lyh/EasyTech-BILE-PySide6-Desktop/releases/tag/v0.1.0-rc.1) 下载 ZIP 和 .sha256 文件。
2. 校验 ZIP 的 SHA-256。
3. 将 ZIP **完整解压**到一个目录。
4. 运行解压目录中的 BILEWorkbench.exe。

这是 PyInstaller one-folder 便携包，不是安装程序。不要把 EXE 单独移动出来；Qt 和应用资源位于同一目录。当前构建未签名，Windows SmartScreen 或杀毒软件可能显示未知发布者提示。项目不提供自动更新器。

PowerShell 校验示例：

    Get-FileHash .\BILEWorkbench-Windows-x64.zip -Algorithm SHA256
    Get-Content .\BILEWorkbench-Windows-x64.zip.sha256

比较两处输出的哈希值；一致后再解压运行。

## 第一次打开资源

BILE 资源通常由同名文件组成：

    example.bin
    example.xml
    example.webp   # 有些资源使用 .png

将三件套放在同一目录，从工作台打开 BIN。程序会按同名资源查找 XML 和图集图像；缺少 WebP 时会尝试 PNG。建议：

- 首次操作前备份原始三件套；
- 优先使用副本或单独实验目录；
- 编辑后先运行预检、导出候选并做独立验证；
- 记录候选文件哈希和对应游戏版本；
- 只有完成目标游戏内回归后，才把某个效果标记为游戏内确认。

BILE v2 只支持读取、诊断和预览。v3/v4 也只能使用工作台明确开放的保守字段编辑能力。

## 从源码运行

推荐使用 Python 3.11。Windows PowerShell：

    py -3.11 -m venv .venv
    .\.venv\Scripts\Activate.ps1
    python -m pip install --upgrade pip
    python -m pip install -e .
    bile-workbench

也可以直接运行模块：

    $env:PYTHONPATH = "$PWD\src"
    python -m bile_workbench.app

## 开发验证

    python -m compileall -q src tests
    python -m pip check
    dotnet restore BILE.Studio.sln
    dotnet build BILE.Studio.sln --configuration Release --no-restore
    dotnet test dotnet/tests/Core/WC4.AnimationStudio.Tests.csproj --configuration Release --no-build --no-restore
    $env:WC4_ANIMATION_TEST_CLI = "$PWD\dotnet\src\Cli\bin\Release\net8.0\WC4.AnimationStudio.Cli.exe"
    $env:BILE_CORE_CLI = $env:WC4_ANIMATION_TEST_CLI
    python tools/validate_repository_boundary.py
    python -m unittest discover -s tests -v

GitHub Actions 对 Python 3.11、3.12、3.13 执行公开测试，并在 Windows 上构建 x64 one-folder 包；每个 Python 作业先构建并测试完整 .NET 8 solution，再通过 WC4_ANIMATION_TEST_CLI 运行真实 CLI 集成测试。启动本地 Core authoring workflow 时可显式设置 BILE_CORE_CLI；没有隐式远程或目录搜索。依赖原版游戏资源、私有样本或本地素材的测试不会随公开仓库分发；缺少素材时应标记为 Skip/NotRun，而不是计为通过。

Windows 打包：

    .\packaging\build_windows.ps1

产物位于 dist\BILEWorkbench\。当前脚本只构建保留的 PySide6 one-folder 桌面包；BILE-Studio 的独立 Windows 发布包在完成源代码、依赖和许可证复核前不宣称合规。构建成功不代表真实桌面交互验收通过。

组合候选包（仅 CI/本地审阅，不代表已发布合规包）：

    .\packaging\build_studio_windows.ps1 -Python python

该脚本把 PySide6、CLI 和 WPF 输出放入 dist\BILEStudio\，并随包保留 GPL 与旧版 MIT 通知。

## 文档与研究

- **普通用户：** [文档索引](docs/README.md)、[Project UI 工作流](docs/BILE_Project_UI_Workflow.md)、[主题插件安装](docs/主题插件开发与安装.md)。
- **格式与编辑：** [BILE 格式技术说明](docs/BILE_动画格式技术说明.md)、[安全写入契约](docs/BILE_安全写入与事务契约.md)、[专业轨道编辑指南](docs/专业轨道编辑与取证指南.md)。
- **工程化工作流：** [Project Model / Edit Set](docs/BILE_Project_Model_与_Edit_Set.md)、[Overlay Compiler](docs/BILE_Overlay_Compiler.md)、[Canonical Candidate Validation](docs/BILE_Canonical_Candidate_Validation.md)、[Workflow Service](docs/BILE_Project_Workflow_Service.md)。
- **AI 与场景提案：** [AI 动画中转格式](docs/AI_动画中转格式使用说明.md)、[AI Motion DSL 只读契约](docs/AI_Motion_DSL_只读提案契约_v1.md)、[Scene Interchange](docs/BILE_Scene_Interchange_v1_只读场景契约.md)。
- **Spine 与跨游戏：** [Spine 静态工作区说明](docs/Spine_新引擎静态工作区技术说明.md)、[跨游戏兼容性报告](docs/跨游戏BILE兼容性报告.md)、[跨代资源格式边界](docs/跨代资源格式边界报告.md)。
- **项目规则：** [产品治理](PRODUCT_GOVERNANCE.md)、[来源与许可证记录](docs/PROVENANCE.md)、[发布流程](RELEASE_PROCESS.md)、[变更日志](CHANGELOG.md)。

## 项目边界与许可

合并后的 BILE-Studio 发行内容和新变更采用 [GPL-3.0-only](LICENSE)。旧版 BILE Workbench 在公开交接提交 4b5210459f6b5b13ee8fff54d13867292dc4a7b0 之前的 MIT 通知以字节一致副本随附于 [LICENSES/MIT.txt](LICENSES/MIT.txt)，不改变新代码的 GPL 边界。仓库不提供原始游戏 BIN/XML/图集、APK/SO/DEX、私有测试素材或用户工程。EasyTech、Spine、Qt 及其他第三方名称和商标归其各自权利人所有；BILE-Studio 是非官方社区工具，不代表任何厂商背书。

请自行确认你对输入、修改和分发的游戏资源拥有相应权利。产品范围、证据等级和发布验收要求见 [PRODUCT_GOVERNANCE.md](PRODUCT_GOVERNANCE.md)。

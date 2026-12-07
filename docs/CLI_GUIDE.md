# CLI 快速参考

示例从 Windows 预览包解压目录执行。预览包使用 DLL；如果是从源码构建，把变量改成该次构建的 CLI 路径。先准备有权使用的资源副本和一个单独的输出目录。

~~~powershell
$cli = (Resolve-Path .\Cli\WC4.AnimationStudio.Cli.dll).Path
dotnet $cli help
dotnet $cli sprite-api
~~~

sprite-api 返回 JSON：检查 schema 是否为 WC4AnimationStudioCli/v1，再查看 commands 和 editCapabilities。前端可以据此控制哪些命令可用，不要只按版本号猜测。

## 检查现有 BIN

~~~powershell
dotnet $cli inspect .\samples\unit.bin
dotnet $cli validate-roundtrip .\samples\unit.bin
dotnet $cli compare .\samples\unit.bin .\out\candidate.bin
~~~

- inspect 读取版本、区段和结构摘要。
- validate-roundtrip 检查无编辑往返；通过不表示任意字段都能改写。
- compare 比较已有的输入与候选；它不会把候选登记成已通过游戏验收。

需要工程式编辑时，用 import、plan-edit、build-existing，先查 help 和 [Existing-BILE 编译契约](BILE_Overlay_Compiler.md)。源资源仍是外部引用，输出用新文件。

## 检查和搬运动画工程

假设已经通过编辑器保存了 demo.wc4anim.json，且图集仍可访问：

~~~powershell
dotnet $cli sprite-preflight .\demo.wc4anim.json
dotnet $cli sprite-validate .\demo.wc4anim.json
dotnet $cli sprite-plan .\demo.wc4anim.json .\out\demo.plan.json
dotnet $cli sprite-pack-project .\demo.wc4anim.json .\out\demo.wc4anim.zip
dotnet $cli sprite-unpack-project .\out\demo.wc4anim.zip .\out\demo-unpacked
~~~

预检与验证面向项目和素材；计划 JSON 不等于 BIN。可移植工程 ZIP 用来搬运工程与图集，不等于实验导出的资源 ZIP。需要检查具体帧时，可用 sprite-sample，按顺序传工程、动作名和从 0 开始的帧号。

## 自动化约定

- 先检查退出码：0 表示命令完成；1 可能是用法错误；2 表示输入、文件或数据等错误；4 表示能力门禁拒绝。仍应读取输出报告，不要把退出码 0 当成游戏兼容证明。
- 为每轮生成指定新输出文件或目录。记录 CLI 版本或提交、输入和输出哈希、命令、退出码及报告。错误时保留原始输入。
- 实验 sprite-bin / sprite-zip 不是通用生成器：需要准确匹配的外部 donor 或已获支持的配置，且原生兼容性仍未知。公开发行包不分发 donor 或私有样本。

[返回文档索引](README.md) · [构建与测试](DEVELOPMENT.md)

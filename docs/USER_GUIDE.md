# BILE Studio 使用手册

适用于 [v0.1.0-rc.2](https://github.com/hellow0rld-lyh/BILE-Studio/releases/tag/v0.1.0-rc.2) Windows x64 预览版。安装与启动见[项目首页](../README.md#快速启动)，也可以直接看包内 START-HERE.md。

## 先选一种工程

| 目标 | 从哪里开始 | 保存什么 |
| --- | --- | --- |
| 改现有 BILE 的颜色、变换或锚点 | PySide6 的「文件 → 打开 BILE」 | .bileproj 工程、编辑记录和单独的候选 BIN |
| 检查现有 BILE 的结构或走 WPF 的条件编辑 | WPF 主窗口 Existing-BILE Editor | .wc4anim 工程目录和单独的候选 BIN |
| 从自制 PNG 做一段动画 | WPF 主窗口的「通用动画制作…」 | .wc4anim.json 动画工程，或含图集的 .wc4anim.zip |

三种保存物不要混用。保存工程不等于写回 BIN；导出的预览计划也不是游戏资源。

## 用 PySide6 改一份已有动画

1. 把有权使用的 BIN、XML 和图集复制到测试目录，保留原件。三份资源同名，例如 unit.bin、unit.xml、unit.webp；也可以用同名 PNG 图集。
2. 选择「文件 → 打开 BILE」。先在预览里确认图集、动作和帧正常，再选一个已开放字段做醒目的小改动，例如改一个支持的颜色。v2 仅可查看；v3/v4 也只允许已验证字段。
3. 选择「工程 → 从当前 BILE 新建 Project」，然后「同步暂存编辑到 Project」。工程记录引用、源文件身份和编辑操作，不复制三件套。重开用「工程 → 打开 Project」，并确认该动作恢复到改后的预览。
4. 选择「工程 → 设置候选 BIN 路径」，输出到工程目录之外、与输入不同的文件。执行「编译 Project 候选 BIN」，再执行「验证 Project 候选 BIN」。路径不会随工程保存，重开后要重新设置。
5. 只有候选与当前工程、源资源和编辑记录匹配，才继续做目标游戏测试。Current 表示离线验证通过，Stale 表示候选已过期，不能拿旧候选代替当前结果。

详见[工程菜单和状态说明](BILE_Project_UI_Workflow.md)。建议首次只改一个字段，先验证候选，再增加修改。

## 用 WPF 查看或有条件地修改现有 BILE

1. 在 Existing-BILE Editor 主窗口选择 External source BILE，点 **Import BILE as project**，选择新工程的父目录。再次打开时使用 **Open project**。此工程仍引用外部 BIN。
2. 用 **Sections**、**Clips** 和 **Read-only timeline** 检查记录及帧；用 **Preview selected frame** 查看可用预览。不要把只读时间线当自由结构编辑器。
3. 若样本和目标字段满足条件，在 **Conditional field editor** 中点 **Load fields**，核对原值，点 **Add Conditional operation**。从 **Project edit operations** 确认记录。
4. 用 **Choose output…** 指定另一份 BIN，再点 **Build RepositoryValidated output**。按钮不可用或验证失败时，先看诊断，不要改原件或强行输出。
5. 退出后用同一工程目录重开，核对修改记录。预览结果或 RepositoryValidated 状态表示工具侧检查，不表示已经通过人工桌面或目标游戏验收。

## 用 WPF 从自制精灵做一段动画

1. 进入「通用动画制作…」，点「打包PNG」，选两张自制的静态 PNG，把图集存到测试目录。已有配套 XML/PNG 的图集可用「从图集新建」。
2. 在动作列表用「+」加一个动作，设置帧数后点「应用」。在动作中添加精灵图层，选对应帧，调整位置或颜色，再点「设置当前关键帧」。在另一帧重复一次，点「播放」看变化。
3. 点「另存为」保存 .wc4anim.json，再用「打开工程」重开检查。JSON 引用图集，挪动文件后可用「重新定位图集」指定正确资源。要连图集一起搬运，用「打包工程」生成 .wc4anim.zip；在 WPF 用「解包工程」打开。
4. 「导出JSON」用于导出动画计划。实验 BIN 和资源 ZIP 只适用于满足相应约束的样本；从 PNG 做好动画工程，不等于能生成任意游戏可读的 BIN。

## 常见问题

| 现象 | 先检查什么 |
| --- | --- |
| WPF 打不开 | 确认装的是 Windows x64 .NET 8 **Desktop Runtime**，ZIP 已完整解压，并在正确目录用 dotnet 启动 DLL。 |
| PySide6 找不到 Core | 启动前设置 BILE_CORE_CLI 到包内 CLI 的完整路径；用 sprite-api 检查，配置后重启 PySide6。 |
| 图集空白或错位 | 先核对 BIN、XML、图集是否来自同一份资源，以及名称、尺寸和图片是否匹配。 |
| 重开提示源文件或图集改变 | 找回原版本，或显式重新定位并检查哈希。不要把另一版本的同名资源当成原件。 |
| 候选被拒绝或游戏不显示 | 区分输出路径非法、字段不受支持、候选过期和目标游戏不兼容。先保留原件，记录版本、输入与输出哈希和错误。 |

更多格式边界和技术说明见[文档索引](README.md)。

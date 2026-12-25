# ClientTune <img src="docs/assets/app.ico" width="48" height="48" alt="ClientTune 图标">

![ClientTune 品牌图](docs/assets/ClientTune-1280x640.png)

ClientTune 是一个本地离线的 Windows 桌面工具，用于维护《英雄联盟》客户端与 WeGame 环境：清理日志、缓存、旧备份和可选组件，并提供可还原的保护机制、游戏调优与本地诊断。当前版本 1.0。非官方第三方工具，与 Riot Games、腾讯及 WeGame 无关联。

## 功能特性

- **本地清理**：自动识别并校验游戏根目录，也可手动更换位置。英雄联盟内置 29 个条目：Tier 0 日志／临时文件 8 个、Tier 1 缓存／旧备份 5 个、Tier 2 可选附加组件 10 个与受保护研究项 2 个、Tier 3 可执行／外部组件 4 个；WeGame 内置 19 个日志、缓存与旧备份条目。推荐项默认勾选；可选与可执行组件默认不选，首次勾选需逐项确认；受保护研究项仅展示、不执行。
- **保护与还原**：图形界面在清理前提供预览并再次确认；清理把文件移入恢复中心，并为文件记录原始路径与 SHA-256，而不是直接删除。受保护项不进入计划；执行时被占用、越界、为重解析点等不符合策略的目标会跳过或拒绝，并逐项报告，可中途停止。还原文件时校验大小与 SHA-256，空目录则校验其存在性；不覆盖同名内容，图形界面在原位置冲突时可另存到备用路径或跳过。恢复中心里只有「永久清空…」会永久删除隔离内容。
- **全屏优化**：为局外 4 个、局内 2 个目标程序中实际存在的程序关闭全屏优化并回读，可恢复默认；只写当前用户的兼容性标记，不改 exe。
- **设置锁定**：将实际存在的 `game.cfg`、`input.ini`、`PersistedSettings.json` 设为只读并回读，可解锁恢复可写；只改文件属性，不改设置内容。
- **设置与诊断**：可调整保管位置、开关操作日志、查看或筛选本机日志、导出诊断报告，以及清除本工具自身产生的日志与记录缓存（不清理设置、恢复中心和游戏文件）。
- **界面与命令行**：中文 WPF 图形界面与 CLI 共用同一可执行文件；CLI 支持只读预演、Tier 0/1 清理、还原、读取最近一次报告，以及禁用全屏优化和锁定设置。

## 环境要求

- **运行**：Windows 10 及以上，默认目标为 win-x64。发布版是自包含单文件，无需另装 .NET 运行时；默认以普通权限运行，处理受保护目录时可按需以管理员身份启动。
- **构建与测试**：需要能加载 `.slnx` 并面向 `net8.0`、`net8.0-windows` 的 .NET SDK（已在 10.0.400 验证），首次还原测试依赖需访问 NuGet。构建与发布脚本可在 Windows PowerShell 5.1 或 PowerShell 7 中运行。

## 构建、发布与启动

本项目**只发布、只上传自包含单文件版本**：`artifacts\publish\win-x64\ClientTune.exe`。同一个 exe 同时提供图形界面与命令行，无需附带其他 DLL 或安装 .NET 运行时。

### 获取源码、构建并测试

```powershell
git clone https://github.com/chisboy/ClientTune
cd ClientTune
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

`build.ps1` 默认以 Release 构建并运行全部 xUnit 测试；开发时也可加 `-Configuration Debug` 或 `-SkipTests`。

### 发布单文件

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\publish.ps1
.\artifacts\publish\win-x64\ClientTune.exe --version
```

预期输出：`ClientTune 1.0`。交付的发布产物就是上述单个自包含 exe。首次运行会把原生库解压到临时目录；若 `TEMP` 不可写，可把环境变量 `DOTNET_BUNDLE_EXTRACT_BASE_DIR` 指向可写目录。

### 启动

双击 `ClientTune.exe` 启动图形界面；带参数运行则进入命令行，例如 `--help`、`--version`。核心功能在本机离线运行，无需登录或联网。

## 使用说明

1. **确认位置**：启动后进入「附加组件」页，核对自动识别的游戏位置。位置不对时点「更换位置…」；若检测到另一平台，可点「改为 WeGame」或「改为英雄联盟」切换。
2. **选择清理项**：推荐项默认勾选，可用「全选推荐」「取消全选」调整；可选组件与可执行组件默认不选，首次勾选需逐项确认。检测到客户端或平台运行时，高风险项不可选；受保护研究项只展示。
3. **预览并清理**：点「先看预览」核对计划，再点「清理所选内容」查看本次条目、路径和影响；若包含高风险项，需勾选「我已了解，继续清理」，再点「开始清理」。受保护项不会进入计划，被占用等不符合条件的目标会跳过或拒绝。执行中可点「停止」，已移入恢复中心的文件仍可还原。
4. **还原**：在「恢复中心」用「还原这一项」或「全部还原」取回已隔离的文件或空目录。原位置已有同名内容时不覆盖，可选择「还原到备用路径」或「保留跳过」。确认不再需要时才使用「永久清空…」，届时需再次确认，永久删除后无法恢复。
5. **调优**：在「全屏优化」点「开始优化」写入禁用标记，点「关闭禁用全屏优化」只移除该标记；在「设置锁定」点「立即锁定」或「解锁」。界面默认目标位于 `D:\Game\WeGameApps\英雄联盟`：全屏优化使用 `LeagueClient` 与 `Game` 目录，设置锁定使用 `Game\Config` 目录。锁定只改只读属性，不备份或改写设置内容；只读保护期间，游戏内调整可能无法保存。
6. **设置与排查**：在「设置」调整保管位置、勾选是否保存操作日志，修改后点「保存更改」；可展开「记录与排查」查看日志，必要时勾选「仅看错误」，也可导出诊断报告或点「清除日志与缓存」。数据默认位于 `%LOCALAPPDATA%\ClientTune\`；保管位置默认为程序同目录的 `ClientTune-Quarantine`，该位置不可写时回退到 `%LOCALAPPDATA%\ClientTune\Quarantine`。清除日志与缓存不会删除设置、恢复中心或游戏文件。

### 命令行常用示例（完整参数见 `--help`）

```powershell
ClientTune.exe --dryrun --json                  # 只读预演，不创建隔离区
ClientTune.exe --apply --wegame                # 仅对 WeGame 执行 Tier 0/1
ClientTune.exe --restore=操作Id --apply --json # 不带 --apply 只预览
ClientTune.exe --report --json                 # 最近一次执行报告
ClientTune.exe --disable-fullscreen-optimizations --json
ClientTune.exe --lock-game-settings --json
```

CLI 不执行 Tier 2/3。`--disable-fullscreen-optimizations` 与 `--lock-game-settings` 是独立模块，须分别单独调用，只能搭配各自的目录参数和 `--json`，不能与清理、还原、报告、预演等参数混用。CLI 只支持禁用全屏优化和锁定，不支持恢复默认或解锁；高风险项清理由图形界面逐项确认。实际退出码：0 成功或无需处理，1 部分失败或一般错误，2 参数错误，3 未找到游戏根或校验失败，4 权限不足或隔离区不可用，6 还原冲突。当前命令行不会返回 5；该值仅表示用户取消，出现在 `--help` 文案中。

## 项目结构

```text
ClientTune/
├─ ClientTune.slnx                 解决方案
├─ Directory.Build.props           统一构建属性与版本号
├─ build.ps1                       还原、构建、运行测试
├─ publish.ps1                     发布自包含单文件
├─ src/
│  ├─ ClientTune.Core/             条目目录、根校验、路径策略、扫描、清理执行、隔离与还原
│  ├─ ClientTune.Infrastructure/   Windows 适配、日志与诊断、CLI、调优模块
│  └─ ClientTune.App/              WPF 界面、视图模型、主题、服务与资源
└─ tests/
   └─ ClientTune.Tests/            xUnit 测试
```

`bin/`、`obj/`、`.tmptest/`、`artifacts/` 由构建、测试或发布生成，无需提交。

## 技术栈

C#、.NET 8、WPF、MVVM 风格的数据绑定与命令、System.Text.Json、SHA-256、Windows 注册表与文件属性 API、PowerShell、xUnit。项目分为 Core、Infrastructure、App 三层并配有测试项目；生产项目不引用第三方 NuGet 包，统一启用可空引用类型、确定性构建与 `TreatWarningsAsErrors`。

## 贡献与反馈

欢迎通过仓库 Issues 反馈问题，也欢迎提交 PR。较大改动建议先开 Issue 说明使用场景与预期行为；保持改动聚焦，不绕过路径策略、隔离校验或权限检查。新增或修复行为请补充 `tests/ClientTune.Tests` 中的 xUnit 测试，提交前运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Configuration Release
```

反馈缺陷请附版本、Windows 版本、运行方式、复现步骤、预期与实际结果；提交日志、报告或其他材料前请先脱敏。请勿提交 `bin`、`obj`、`.tmptest`、`artifacts`、个人设置、日志、隔离文件或含个人信息的内容。

参考项目：

- [isxulong/LOL-WeGame-Cleanup-Tool](https://github.com/isxulong/LOL-WeGame-Cleanup-Tool)
- [gyynmd/lol-optimize-tool](https://github.com/gyynmd/lol-optimize-tool)
- [ZM95/LOLClear](https://github.com/ZM95/LOLClear)

仓库地址：https://github.com/chisboy/ClientTune

## 许可证

本项目拟采用的开源许可证：<开源许可证类型>。当前仓库未包含 `LICENSE` 文件，正式许可证文本待补充。

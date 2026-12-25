# ClientTune

ClientTune 是一个本地离线的 Windows 桌面工具，用于维护《英雄联盟》客户端与 WeGame 环境：安全清理日志、缓存、旧备份和可选组件，并提供可还原的保护机制、游戏调优与本地诊断。
## 功能特性

- **本地清理**：自动校验游戏根目录，也可手动更换位置。英雄联盟内置 29 个条目（日志／缓存、可选附加组件、可执行组件、受保护研究项），WeGame 内置 19 个日志、缓存与旧备份条目。推荐项默认勾选，高风险项默认关闭并需逐项确认，受保护项仅展示、不执行。
- **保护与还原**：清理前可预览并再次确认；文件先移入恢复中心并记录原始路径与 SHA-256，而不是直接删除。占用、受保护、越界或重解析点会跳过，支持取消并逐项报告。还原时校验大小与哈希，不覆盖同名文件，可另存到备用路径；只有「永久清空」会永久删除隔离内容。
- **全屏优化**：为局外 4 个、局内 2 个客户端程序关闭 Windows 全屏优化并回读结果，可随时恢复默认；只写当前用户设置，不改写 exe。
- **设置锁定**：将 game.cfg、input.ini、PersistedSettings.json 设为只读并回读，可解锁恢复可写；只改文件属性，不改设置内容。
- **设置与诊断**：可设置保管位置、开关操作日志、查看或筛选本机日志、导出诊断报告，以及清除本工具自身产生的日志与缓存（不清理恢复中心和游戏文件）。
- **界面与 CLI**：WPF 墨白风格中文界面与命令行共用同一可执行文件，支持只读预演、Tier 0/1 清理、还原、报告及独立调优。

## 环境要求

- **运行**：Windows 10 及以上（WPF 仅支持 Windows），默认发布目标为 win-x64。发布版为自包含单文件，无需另装 .NET 运行时；默认以普通权限运行，受保护目录可按需以管理员身份启动。
- **构建与测试**：需要可处理 ClientTune.slnx 的 .NET SDK 及 net8.0、net8.0-windows 目标包（当前在 .NET SDK 10.0.400 验证），首次还原测试依赖需访问 NuGet；脚本可在 Windows PowerShell 5.1+ 或 PowerShell 7 中运行。

## 构建与运行

本项目**只发布、只上传自包含单文件版本**：artifacts\publish\win-x64\ClientTune.exe。它同时包含图形界面与命令行入口，不需要附带其他 DLL 或安装 .NET 运行时。

### 获取源码并运行测试

```powershell
git clone https://github.com/chisboy/ClientTune.git
cd ClientTune
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

build.ps1 默认构建 Release 并运行全部 xUnit 测试；开发时也可加 -Configuration Debug 或 -SkipTests。

### 发布单文件版本

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\publish.ps1
.\artifacts\publish\win-x64\ClientTune.exe --version
```

预期输出版本：ClientTune 1.0。发布产物仅为上述单个 exe。首次运行会将原生库解压到临时目录；若 TEMP 不可写，可将环境变量 DOTNET_BUNDLE_EXTRACT_BASE_DIR 指向可写目录。

### 启动

双击 ClientTune.exe 启动图形界面；带参数运行即进入命令行模式，例如 --help、--version。程序只在本机读写执行所需的内容，不需要登录或联网。

## 使用说明

1. **确认位置**：启动后进入「附加组件」页，核对自动识别的游戏位置。位置不对时点「更换位置…」；需要处理另一平台时点「改为 WeGame」或「改为英雄联盟」。
2. **选择清理项**：推荐项默认勾选，可用「全选推荐」「取消全选」调整；可选组件与可执行组件默认不选，勾选时需逐项确认。客户端或平台运行期间高风险项不可选，受保护项只展示。
3. **预览并清理**：点「先看预览」核对计划，再点「清理所选内容」，在确认框检查条目、路径和影响后开始。被占用或受保护的内容会跳过；执行中可停止，已移入恢复中心的文件仍可还原。
4. **还原文件**：在「恢复中心」按批次逐项或全部还原。原位置有同名内容时选择「还原到备用路径」或跳过；确认不再需要时才使用「永久清空…」，该操作不可恢复。
5. **调优**：在「全屏优化」点「开始优化」或「关闭禁用全屏优化」；在「设置锁定」点「立即锁定」或「解锁」。界面默认使用 D:\Game\WeGameApps\英雄联盟 下的对应目录；锁定只改只读属性，不备份或改写设置内容。
6. **设置与排查**：在「设置」调整保管位置、保存操作日志、查看或筛选记录，按需导出诊断报告。数据默认位于 %LOCALAPPDATA%\ClientTune\，保管位置默认为程序同目录的 ClientTune-Quarantine（不可写时改用 %LOCALAPPDATA%\ClientTune\Quarantine）。清除本机日志与缓存不会删除设置、恢复中心或游戏文件。

命令行常用示例（完整参数见 --help）：

```powershell
ClientTune.exe --dryrun --json                  # 只读预演
ClientTune.exe --apply --wegame                # 仅执行 Tier 0/1
ClientTune.exe --restore=操作Id --apply --json # 不带 --apply 只预览
ClientTune.exe --report --json                 # 最近一次报告
ClientTune.exe --disable-fullscreen-optimizations --json
ClientTune.exe --lock-game-settings --json
```

CLI 不执行 Tier 2/3；调优模块不能与清理或还原参数混用，且仅支持禁用全屏优化和锁定。恢复默认、解锁及高风险组件请在图形界面操作。退出码：0 成功，1 失败，2 参数错误，3 未找到或根校验失败，4 权限／隔离区问题，5 用户取消，6 还原冲突。

## 项目结构

```text
ClientTune/
├─ ClientTune.slnx
├─ Directory.Build.props
├─ build.ps1
├─ publish.ps1
├─ README.md
├─ src/
│  ├─ ClientTune.Core/
│  ├─ ClientTune.Infrastructure/
│  └─ ClientTune.App/
└─ tests/
   └─ ClientTune.Tests/
```
## 技术栈

C#、.NET 8、WPF、MVVM 风格绑定与命令、分层架构（Core ← Infrastructure ← App）、System.Text.Json、SHA-256、Windows 注册表与文件属性 API、PowerShell、xUnit。生产项目不引用第三方 NuGet 包；启用可空引用类型、确定性构建与 TreatWarningsAsErrors。

## 贡献与反馈

欢迎通过 Issues 反馈问题，也欢迎提交 PR。较大改动建议先开 Issue 说明使用场景与预期行为；保持改动聚焦，不绕过路径策略、隔离校验或权限检查。新增或修复行为请补充 tests/ClientTune.Tests 中的 xUnit 测试，提交前运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Configuration Release
```

反馈缺陷请附版本、Windows 版本、运行方式、复现步骤、预期与实际结果；提交日志、报告或截图前请先脱敏。请勿提交 bin、obj、.tmptest、artifacts、个人设置、日志、隔离文件或含个人信息的内容。

参考项目：

- [isxulong/LOL-WeGame-Cleanup-Tool](https://github.com/isxulong/LOL-WeGame-Cleanup-Tool)
- [gyynmd/lol-optimize-tool](https://github.com/gyynmd/lol-optimize-tool)
- [ZM95/LOLClear](https://github.com/ZM95/LOLClear)

仓库与反馈地址：[github.com/chisboy/ClientTune](https://github.com/chisboy/ClientTune)

## 许可证

本项目采用的开源许可证：<MIT>。

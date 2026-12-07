# PCL2DownloadPatcher

## 项目概述

本项目是一款用于恢复 **Plain Craft Launcher 2（PCL2）** 游戏下载与整合包安装功能的辅助工具，适用于 `2.99.1.0` 及后续基于 `HasDeveloperKey` 运行时鉴权开关构建的 PCL2 二进制版本。

工具提供 **命令行（CLI）** 与 **WPF 桌面图形界面（GUI）** 两种使用形态，完全基于 .NET 9 基础类库（BCL）实现，不引入任何第三方 NuGet 依赖。其核心逻辑在不移动 PE 节区、不修改文件体积、不触碰资源与图标的前提下，通过原地重写目标方法的中间语言（IL）字节码恢复受限的下载入口。

---

## 技术背景与实现原理

### 1. 上游提交历史分析

根据 GitHub 上 `Meloong-Git/PCL` 仓库的提交记录，PCL2 下载限制机制经历了以下演进：

| 版本 | 代表提交 | 机制变更说明 |
| :--- | :--- | :--- |
| `2.99.0.0` | `e4b0489a22` | 在 `ModSecret.vb` 中引入编译期常量 `RestrictMcDownload = True`，在编译阶段裁剪正常下载分支并拦截原版游戏下载与整合包安装。 |
| `2.99.0.1` | `e3d1cffed5` | 在 `PageDownloadLeft`、`PageSelectLeft`、`PageSelectRight`、`PageLaunchLeft`、`PageInstanceModDisabled` 等界面模块中隐藏了下载相关入口。 |
| `2.99.1.0` | `c3c4e332a5` | 撤销了 `2.99.0.1` 中对 UI 入口的隐藏，并将条件判断替换为 `HasDeveloperKey`。 |
| `2.99.1.1` | `b3c46138bf` / `827f9a387e` | 延续 `2.99.1.0` 的 `HasDeveloperKey` 机制。 |

在公开源码中，`HasDeveloperKey` 以 `Const HasDeveloperKey = False` 占位；而在官方发布的编译产物（如 `2.99.1.1`）中，它被编译为运行时静态属性方法 `PCL.ModSecret::get_HasDeveloperKey() : System.Boolean`，全部正常下载逻辑的 IL 指令仍完整保留于程序集内部。

### 2. 原地 IL 修补机制

工具通过 `System.Reflection.PortableExecutable` 与 `System.Reflection.Metadata` 解析目标 `.NET` 程序集：

1. **方法定位与签名校验**：定位 `PCL.ModSecret::get_HasDeveloperKey`，校验其具备 `Static` 属性且 ECMA-335 方法签名字节精确匹配 `00-00-02`（无参静态方法，返回 `System.Boolean`）。若未找到该方法但检测到 `Literal` 字段 `RestrictMcDownload`，则判定为 `2.99.0.0` / `2.99.0.1` 编译期裁剪版本并终止修改，提示升级至 `2.99.1.0+`。
2. **原地 Tiny 方法头重写**：将 RVA 映射到 PE 原始文件偏移后，在原方法体起始位置原地写入 3 字节 ECMA-335 Tiny 方法体 `0x0A 0x17 0x2A`（`codeSize = 2`，对应指令 `ldc.i4.1; ret`），同时清除原有异常保护区引用，使所有运行时判断恒为 `True`。
3. **关联调用点解锁**：经二进制扫描，以下 6 处调用点均依赖 `PCL.ModSecret::get_HasDeveloperKey` 的返回值：
   - `PCL.PageDownloadInstall::LoaderInit`（Minecraft 原版与加载器下载页面初始化）
   - `PCL.ModModpack::ModpackInstall`（两处重载：整合包选择对话框与整合包安装执行流程）
   - `PCL.PageDownloadModify::LoadInstanceFinished`（已安装实例修改页面的 Minecraft 版本卡片显示）
   - `PCL.PageDownloadResourceDetail::InitializeStackResourceVersions`（社区资源详情页整合包一键安装按钮）
   - `_Closure$__25-0::_Lambda$__0`（拖拽整合包至主窗口触发安装）
4. **可选的更新禁用**：当启用禁用更新选项时，工具定位 `PCL.ModSecret::UpdateStart`（校验 `Static` 属性及签名 `00-01-01-02`，即 `(Boolean) -> Void`），将其方法体原地重写为 2 字节 `0x06 0x2A`（`ret`），避免官方自动或静默更新覆盖已修补的可执行文件。
5. **写入安全校验与备份保护**：
   - 在写入磁盘前，使用 `PEReader` 在内存中对修补后的完整字节数组进行二次反向解析，确认目标方法 IL 与异常区数目完全符合预期后才允许写入；
   - 默认在同目录生成 `.bak` 原始备份；若 `.bak` 已存在，后续重复修补或追加操作不会覆盖该初始备份；
   - 采用临时文件（`.patch.tmp`）写入后再覆盖目标文件的策略，降低写入中断导致文件损坏的风险。

---

## 项目结构与环境要求

### 目录结构

```text
PCL2DownloadPatcher/
├── PCL2DownloadPatcher.csproj            # 命令行版本项目配置 (net9.0)
├── PePatcher.cs                          # PE 元数据解析、IL 修补与备份还原核心逻辑
├── Program.cs                            # 命令行入口与参数解析
├── README.md                             # 项目说明文档
└── PCL2DownloadPatcher.Gui/              # WPF 桌面图形界面项目 (net9.0-windows)
    ├── PCL2DownloadPatcher.Gui.csproj
    ├── App.xaml
    ├── App.xaml.cs
    ├── MainWindow.xaml
    └── MainWindow.xaml.cs
```

### 运行与构建环境

- **操作系统**：Windows（GUI 版本依赖 WPF）
- **构建环境**：.NET 9.0 SDK（`net9.0` 与 `net9.0-windows`）
- **运行环境**：对应架构的 .NET 9.0 Runtime / .NET Desktop Runtime 9.0（或采用自包含发布）

---

## 构建方法

在仓库根目录执行以下命令进行 Release 编译：

```powershell
# 编译命令行（CLI）版本
dotnet build .\PCL2DownloadPatcher.csproj -c Release

# 编译桌面（GUI）版本
dotnet build .\PCL2DownloadPatcher.Gui\PCL2DownloadPatcher.Gui.csproj -c Release
```

默认编译产物位置：
- **CLI 可执行文件**：`bin\Release\net9.0\PCL2DownloadPatcher.exe`
- **GUI 可执行文件**：`PCL2DownloadPatcher.Gui\bin\Release\net9.0-windows\PCL2DownloadPatcher.Gui.exe`

---

## 使用说明

> 操作前请确保 `Plain Craft Launcher 2.exe` 未处于运行状态，以免文件被操作系统锁定。

### 方式一：桌面图形界面（GUI）

1. 运行 `PCL2DownloadPatcher.Gui.exe`（亦可将目标 `.exe` 或其所在目录直接拖放至本程序图标上启动）。
2. 通过界面中的**选择文件** / **选择目录**按钮，或直接将 `Plain Craft Launcher 2.exe` / 所在文件夹拖入窗口。
3. 工具将自动完成解析，并在界面中展示文件版本、大小、SHA-256、备份状态、自动更新状态、开关偏移信息及关联调用点。
4. 按需勾选以下选项：
   - **修补前自动创建原始备份 (.bak)**（默认开启）
   - **同时禁用自动/静默更新**（默认关闭）
5. 点击**应用补丁（恢复下载）**执行修补；如需回退至原始状态，可点击**从备份还原**。

### 方式二：命令行（CLI）

```powershell
# 查看帮助信息
.\PCL2DownloadPatcher.exe --help

# 仅检测目标状态、方法偏移及关联调用点（不修改文件）
.\PCL2DownloadPatcher.exe --check "E:\Minecraft\Default"

# 应用补丁恢复下载功能（默认自动生成 .bak 备份）
.\PCL2DownloadPatcher.exe "E:\Minecraft\Default"

# 恢复下载功能并同时禁用自动/静默更新
.\PCL2DownloadPatcher.exe --disable-update "E:\Minecraft\Default"

# 不生成 .bak 备份直接修补
.\PCL2DownloadPatcher.exe --no-backup "E:\Minecraft\Default\Plain Craft Launcher 2.exe"

# 从同目录的 .bak 备份还原原始文件
.\PCL2DownloadPatcher.exe --restore "E:\Minecraft\Default"
```

---

## 注意事项

1. **适用版本范围**：本工具依赖 `PCL.ModSecret::get_HasDeveloperKey` 运行时属性。对于早期采用编译期常量裁剪的 `2.99.0.0` / `2.99.0.1` 版本，正常分支已在编译期间被编译器移除，无法通过本方法恢复。
2. **更新与兼容性**：若未勾选 `--disable-update`，PCL2 后续触发官方更新后可能会覆盖已修补的二进制文件；若官方后续版本变更了 `get_HasDeveloperKey` 的结构、签名或重新启用编译期裁剪，工具会自动识别并拒绝盲目写入。
3. **备份保留**：建议保留首次生成的 `.bak` 文件以便随时还原原始程序。

---

## 免责声明（Disclaimer）

1. **AI 生成声明**：本项目（包括全部源代码、图形界面设计、构建配置及本说明文档）均由 **Google Gemini** 编写与生成，并非仓库发布者本人手工编写。仓库发布者不对 AI 生成内容的功能准确性、适用性或潜在缺陷作任何明示或默示的保证。
2. **仅限技术研究与学习**：本项目旨在展示 .NET PE 文件格式、ECMA-335 元数据解析与中间语言（IL）字节码分析等技术原理，仅供个人技术研究与学术交流使用，严禁将其用于任何商业用途、非法分发或违反法律法规的活动。
3. **无关联与无版权内容分发**：本项目为独立的第三方技术研究产物，与 Plain Craft Launcher 2（PCL2）原作者、Mojang AB 及 Microsoft 不存在任何关联、合作或官方授权关系；本仓库不包含、不托管亦不分发任何 PCL2 可执行文件或 Minecraft 游戏资产。
4. **合规义务与风险自担**：对本地二进制文件进行修补可能不符合目标软件的使用条款，亦可能触发安全防护软件的启发式告警。本项目按“现状（AS IS）”提供，使用者应自行核实所在司法管辖区的法律法规及目标软件的许可协议，并独立承担因下载、编译、修改、传播或运行本项目而产生的一切直接、间接、附带或衍生损失（包括但不限于数据丢失、系统异常、账号风险或法律纠纷），仓库发布者不承担任何责任。
5. **权利通知与处理**：如相关软件作者或版权权利人认为本仓库内容涉及侵权或存在不当之处，请通过 GitHub Issue 与仓库维护者联系，经核实后将第一时间予以修改或删除。

# HyperFluent 小米游戏盒子插件（REDMI G A7R）

[下载最新版](../../releases/latest) · [协议与实测记录](PROTOCOL.md) · [HyperFluent 上游项目](https://github.com/xiaobaiwud12/HyperFluent)

给 **HyperFluent** 用的独立机型插件，为 **TIMI A7R（主板 TM2101）** 上的原版小米游戏盒子 **1.4.1.858** 提供两项控制：

| 控制 | 选项 | 行为 |
| --- | --- | --- |
| 性能模式 | 静谧、均衡、极速 | 写入后立即读回核对；极速仅在接通交流电时可选 |
| 显卡模式（切换即重启） | 混合输出、独显直连 | 写入前弹出与 HyperFluent 同风格的确认对话框；确认后写入 MUX 标志并由插件触发重启，重启后读回新模式 |

![显卡模式确认对话框](confirmation.png)

这是**非官方第三方插件**，与小米/Redmi 及 HyperFluent 项目均无隶属或背书关系。它不包含小米二进制、图标或原始前端资源，安装包只包含本插件自己的代码和文档。

## 适用于

- Windows 10/11 x64。
- HyperFluent **0.6.3 与自建 0.6.4**（当前源码，含 `XiaomiModes` 型号排除）均已实机验证；编译时对齐上游 0.6.4 源码的 `HyperFluent.Hardware` 接口（固定于 `upstream-commit.txt`）。
- **TIMI A7R**：`SystemManufacturer=TIMI`、`SystemProductName=A7R`、`BaseBoardProduct=TM2101`。
- 原版 **小米游戏盒子 1.4.1.858** 已安装，且 `GamingBoxHost` 服务保留并可连接。`GamingBox.exe` 前端不需要运行。
- 需要管理员权限：**不需要**。插件复用原版 `GamingBoxHost` 的 `\\.\pipe\timi.player`，不改 WMI 权限、服务、驱动、BIOS 或 Windows 电源计划。

A7、A7S 及其他 GamingBox 机型的 EC 表未在本机验证，插件明确不声明支持。

## 安装

1. 从 [Releases](../../releases/latest) 下载 `XiaomiGamingBox-0.6.1.zip`。
2. 在 HyperFluent 主窗口打开「性能与硬件 → 机型插件」，选择「导入插件」并选中该 ZIP。
3. 重启 HyperFluent。应用会解压到 `%LOCALAPPDATA%\HyperFluent\Plugins\XiaomiGamingBox-0.6.1\`。
4. 重新打开「性能与硬件」，应看到「性能模式」和「显卡模式（切换即重启）」两项。

也可以手动把 ZIP 中的文件放到 `%LOCALAPPDATA%\HyperFluent\Plugins\XiaomiGamingBox-0.6.1\`。不要同时保留两份同 `id` 的插件目录：加载器按目录加载，不会按 `id` 去重。卸载时在「机型插件」移除或停用插件，或删除该目录后重启 HyperFluent。

## 使用与限制

- 仅匹配 `SystemManufacturer=TIMI`、`SystemProductName=A7R`、`BaseBoardProduct=TM2101`，并要求原版安装版本为 `1.4.1.858`；版本或宿主缺失时报告原因并停止写入。
- 性能模式对应 A7 命令 `0x0E`：`0=极速`、`1=均衡`、`2=静谧`。极速档在本机 BIOS 上读回为 `3`，插件规范化为同一个选项值 `0`。
- **外部工具设置的性能档位**：MiControl 通过 MIFS `0x08` 写入的 `Auto=9`、`Eco=10`、`FullSpeed=4` 等档位会被 GamingBox 的 `0x0E` GET 原样读回。0.6.1 起插件把 `9` 显示为「自动（外部设置）」、`10` 为「节能（外部设置）」、`4` 为「全速（外部设置）」，其它未知值显示为「外部模式 N」，不会让性能卡变成「不可用」。这些外部项只显示当前状态（点击不写入），「静谧/均衡/极速」仍可点击并把模式写回 GamingBox 的正常档位。若还在使用 MiControl，建议关闭 Smart Profiles 或把 AC 档位改选 Turbo，避免它再次写入 Auto。
- 电池供电时不提供从其他档位切入极速；在极速状态下拔电会保留并显示「极速（当前，需接电）」，仍可切回静谧、均衡。不修改 Windows 电源计划或亮度。
- 显卡模式对应 A7SR 命令 `0x11`：`0=混合输出`、`1=独显直连`。切到独显直连前会先读取 NVIDIA 健康状态；`1`（设备管理器中被禁用）或 `2`（其他错误）时拒绝写入，避免重启后黑屏。
- **显卡模式写入后需要重启，由插件在确认后请求 Windows 重启，全程不依赖 `GamingBox.exe` 前端。**
  - 写入前弹出与 HyperFluent 其他确认框一致的 Fluent 对话框：标题「切换显卡模式」，主按钮「继续并重启」，关闭按钮「取消」，默认焦点在「取消」。
  - 只有「继续并重启」才写入；点「取消」、Esc 或关闭对话框都不写 EC、不重启、不会请求重启，并显示信息提示「已取消切换，显卡模式仍为『混合输出』」。
  - 确认框通过当前 HyperFluent 窗口已有的 `Confirm` 路径创建，主题、字体和按钮布局继承自主程序；宿主窗口不可用时（例如脚本在后台调用）回退到原生确认框，默认「否」，只有明确确认才写入。
  - **为什么不需要前端**：实测 `GamingBoxHost` 的 `0x11` SET 会写入下一次启动的 MUX 标志；没有原版前端时 Host 在写入后不返回应答（10 秒超时）也不会自行重启，因此插件只发送一次 SET，把写后超时视为已写入，随后调用 Windows `shutdown.exe` 请求重启并保持界面忙碌。发送前失败（连接/校验错误）则不会请求重启。
  - **前端自启动保持关闭也没问题**：实测 0.6.0 在 `GamingBox.exe` 未运行、未自启动的状态下，从混合输出切换到独显直连；1074 事件为 `shutdown.exe`（注释 `HyperFluent: switch graphics mode`），重启后仅 NVIDIA 显示。切回混合输出同样不需要前端。
  - 重启后按实际硬件读回：独显直连时 Windows 只显示 NVIDIA；切回混合输出后 Intel 核显重新出现。不使用待生效缓存。
- **旧版 HyperFluent 的 8 秒卡顿**：0.6.3 内置的旧 `XiaomiModes` 仍把 `TM2101` 当作小米电脑管家机型，每次硬件刷新都会等待业务宿主约 8 秒超时，并多显示一张「性能档位 · 不可用」卡片。插件会在 A7R 匹配后对运行中的旧宿主做 best-effort 兼容清理，只移除内置 `XiaomiModes` 这一个条目；实测切档延迟从约 **8.3 秒降到约 0.3 秒**，旧卡片消失。清理失败时保持原样，不影响插件读写。**含 `XiaomiModes` 排除的自建 0.6.4 已验证**：不加载插件时无该卡片、首屏 313ms；安装后加载插件首屏 310ms、切档 305/263ms、Fluent 确认/取消正常。
- **重启后的首次请求超时**：Windows 冷启动后 `GamingBoxHost` 的首次硬件响应可能明显变慢，0.5.1 起插件加载后会后台预热一次只读查询；读取与性能模式写入（幂等）遇到超时会丢弃旧管道、重连并最多尝试 3 次；显卡切换写入仍只发送一次，写后超时转入上述重启流程。正常运行时请求约几十毫秒，不会触发重试。
- 兼容清理和确认框复用了 HyperFluent 0.6.3/0.6.4 的内部窗口/字段；如果未来宿主改动这些内部实现，插件会退化为原生确认框、保留旧卡片（但功能仍可用）。独立重写前请以「0.6.3/0.6.4 实测」为准。
- 反向工程来源和每项读写/重启实测见 [PROTOCOL.md](PROTOCOL.md)。完整 UI 对话框、取消提示和网卡状态以本机实测为准。
- 未实现键盘背光、灯效、风扇曲线、触控板/Win 键锁定等次要控制。`GamingBoxHost` 服务需要保留；卸载插件不会删除原版游戏盒子。

### 取消后的提示

HyperFluent 的通用流程会在 `SetAsync` 返回后按请求值重新读硬件，因此取消操作原本会被显示成「未切换到所选值，请检查供电和厂商服务」。插件在取消后用宿主信息栏替换为下面的信息提示（见 [cancelled.png](cancelled.png)）：

![取消显卡切换后的信息提示](cancelled.png)

## 构建与测试

需要 Windows x64、.NET 10 SDK、Git。插件只依赖 HyperFluent 的 `HyperFluent.Hardware` 接口项目（GPL-3.0-or-later），因此单独构建时需要拉取上游源码：

```powershell
git clone https://github.com/Ankali-Aylina/hyperfluent-plugin-xiaomi-gamingbox.git
cd hyperfluent-plugin-xiaomi-gamingbox
.\scripts\build.ps1 -FetchUpstream
```

`-FetchUpstream` 会把上游固定到 `upstream-commit.txt` 中的 commit 并放到 `.deps\HyperFluent`，然后运行测试（26 项）、构建插件，并在 `dist\XiaomiGamingBox-0.6.1.zip` 生成与 Release 相同的包。

如果本机已有 HyperFluent 源码：

```powershell
.\scripts\build.ps1 -HyperFluentRoot ..\HyperFluent
```

也可以直接构建测试：

```powershell
dotnet run --project tests\HyperFluent.GamingBoxTests.csproj -c Release --nologo -p:HyperFluentRoot=..\HyperFluent
```

`.github/workflows/build.yml` 会在 push/PR 时做同样的 Windows 构建和测试；推送 `v*` 标签时会把生成的 ZIP 发布到 GitHub Release。工作流会检出固定 commit 的 HyperFluent 源码，不依赖本机安装。

## 与上游 HyperFluent 的关系

按上游 [CONTRIBUTING](https://github.com/xiaobaiwud12/HyperFluent/blob/main/CONTRIBUTING.md)，独立机型插件可以单独发布，**不要求并入主程序**；因此发布本仓库不需要先向上游提 PR。

为了从根源消除 0.6.3 的 `XiaomiModes` 误认和 8 秒超时，已经向上游提交了一个只修改 `desktop/XiaomiModes.cs` 的 GamingBox 机型排除和对应测试的小 PR：[xiaobaiwud12/HyperFluent#8](https://github.com/xiaobaiwud12/HyperFluent/pull/8)。独立补丁也保存在 [contrib/upstream-xiaomi-modes-guard.patch](contrib/upstream-xiaomi-modes-guard.patch)，不属于本插件的运行依赖。插件对已安装旧版的兼容清理只是为了让当前已安装的 0.6.3 立即可用。

## 贡献者

- **Ankali-Aylina** — 项目作者与维护者：需求提出、实机验证、发布确认与仓库管理。
- **DeepSeek Agent** — AI 编码助手（DeepSeek Harness）：逆向分析、实现、测试、文档与发布流程协助。

详见 [CONTRIBUTORS.md](CONTRIBUTORS.md)。GitHub 的 Contributors 图按提交作者所关联的 GitHub 账号自动统计；DeepSeek 没有自己的 GitHub 账号，因此通过文档署名（`Co-authored-by` 不会计入该图）。

## 许可

[GPL-3.0-or-later](LICENSE)。插件基于 HyperFluent 的公开插件接口开发，沿用其 GPL-3.0-or-later 许可；运行时依赖由用户自行安装的原版小米游戏盒子及其 `GamingBoxHost` 服务，本仓库不分发这些原厂文件。

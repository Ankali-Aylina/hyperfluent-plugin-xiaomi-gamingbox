# 小米游戏盒子 A7R 协议与验证记录

本文件记录逆向依据和实测结果，便于后续维护。所有字节均来自本机小米游戏盒子 **1.4.1.858**（`GamingBoxHost.exe` 文件版本 1.0.0.1），BIOS `RMGTG6T0P0704`，主板 `TM2101`，系统内屏接 Intel UHD、独显 RTX 3050 Laptop GPU。

## 调用链

1. 原版 `dist/main.js` 的 `window.get_a7_system_performance_mode` / `set_a7_system_performance_mode`、`get_a7sr_graphic_mode` / `set_a7sr_graphic_mode`、`get_discrete_graphic_status` 由 CEF 原生绑定进入 `GamingBox.exe`。
2. `GamingBox.exe` 的 `ClientPipe` 通过消息模式命名管道 `\\.\pipe\timi.player` 把 protobuf 封装命令发给 `GamingBoxHost`。
3. `GamingBoxHost` 构造 `MICommonInterface` 的 32 字节 `InData`，经 WMI 发到 `ACPI\PNP0C14\MIFS_0`；回包 `OutData` 再转成管道事件。
4. HyperFluent 的普通权限插件进程只连接 `timi.player`。`GamingBoxHost` 是 `LocalSystem`，其服务安装版本和管道 ACL 都可从系统直接读取；普通 medium 用户直接 `Get-CimInstance` `MICommonInterface` 会被拒绝。

`GamingBoxHost` 的导入表没有 `ExitWindowsEx`、`InitiateSystemShutdown*` 等软件重启 API；旧版前端仍在运行时，写入显卡模式后的重启由前端/固件经 `winlogon.exe` 触发（事件 1074，原因代码 `0x500ff`）。**无前端时 Host 只写入下一次启动的 MUX 标志，不触发重启**；0.6.0 起插件在确认后自行调用 Windows `shutdown.exe`，见下文「0.6.0：去掉前端依赖」。

## 帧格式（宿主 1.4.1.858）

### 客户端 → 宿主

```text
00000000 01 08 0E                    GET 性能模式
00000000 01 08 0E 10 01 20 01        SET 性能模式 = 1（均衡）
00000000 01 08 11                    GET 显卡模式
00000000 01 08 11 10 01 20 01        SET 显卡模式 = 1（独显直连）
00000000 0C 08 03                    GET 独立显卡健康状态
```

- 前 4 字节为外层头。实测普通命令使用全零；宿主的请求解析器在 `byte[0]==1` 时把它识别为注册客户端名：`byte[2]` 是随后 ASCII 名称的长度，名称从偏移 4 开始。
- 后面是 `varint` 命令种类：`01` = `QuantaCommonPipeInfo`，`0C` = `SystemInfo`（直连状态查询）。
- `QuantaCommonPipeInfo` 字段（与宿主生成序列化器中的 tag 一致）：
  - field 1（`08`）：命令；`0E` 性能模式，`11` 显卡模式
  - field 2（`10`）：`isSet`，`0/缺省` 为读取，`1` 为写入
  - field 3（`18`）：保留的第二个布尔参数；本插件不使用
  - field 4（`20`）：写入值；缺省为 0
- `SystemInfo` 查询：field 1（`08`）= `3`，读取 NVIDIA 设备健康状态。宿主回包在 field 3（`18`）给出 `0/1/2`。

### 宿主 → 客户端

```text
00000000 01 08 0E 20 03              性能模式读回 3（当前固件下的“极速”）
00000000 01 08 11                    显卡模式读回 0（混合；proto3 省略零值）
00000000 01 08 11 20 01              显卡模式读回 1（独显直连）
00000000 0C 08 03                    独立显卡健康，状态 0（零值省略）
00000000 0C 08 03 18 02              独立显卡健康状态 2
```

宿主还会主动推送监控帧（种类 `04/05/06/07/08/0A` 等）。插件后台读取循环会持续排空这些帧，只把种类/命令匹配的当前请求交给调用方。`0A` 种类是产品/序列/BIOS 信息类推送，不是 A7 风扇状态，不能与 `QuantaCommonPipeInfo` 的命令号混用。

## 实测时间线（2026-12-23）

| 时间 | 操作 | 结果 |
| --- | --- | --- |
| 18:57 | 仅 GET 性能模式、显卡模式、下方向键小键盘模式 | `0E→3`、`11→0`、`0F→2`；内屏接 Intel，系统为混合输出 |
| 18:59 | GET `SystemInfo` selector 3 | 回 `0C 08 03`，按零值约定健康状态 0 |
| 19:00 | SET 性能模式 1（均衡），GET 读回，再 SET 0（极速），GET 读回 | 读回依次为 3 → 1 → 3；最终恢复原极速 |
| 19:01 | 经原宿主管道 SET 显卡模式 1（独显直连） | `winlogon.exe` 于 19:01:03 发起重启，约 19:01:28 启动完成；重启后 Intel UHD 从显示设备中消失，仅余 NVIDIA 与虚拟显示器 |
| 19:04 | 重启后 GET 性能模式 | 仍为 `0E→3`，即极速 |
| 19:05 | 重启后 GET 显卡模式 | 回 `01 08 11 20 01`，即 1=独显直连 |
| 19:18 | 在 HyperFluent「性能与硬件」点击插件「混合输出」按钮 | 插件 `SetAsync(0)` 写入；`winlogon.exe` 于 19:18:29 再次重启，19:18:56 启动完成；重启后 Intel UHD 重新出现，`11→0`、`0E→3`，与原状态一致 |
| 19:22 | 在插件实际进程中调用 `GamingBoxModes.SetAsync(1)` → 读回 → `SetAsync(0)` → 读回 | 均衡（1）读回一致；随后恢复极速（读回 3/规范化为 0）；显卡仍为混合输出 |
| 19:29 | 安装 0.2.0 后在 HyperFluent 点击「独显直连」，在确认框点击默认按钮「否(N)」 | 确认框关闭；页面仍显示「混合输出」，无报错提示；读回 `11→0`、`0E→3`，Intel UHD 仍存在，`LastBootUpTime` 保持 19:18:56，没有新增 1074 事件，即没有写入也没有重启 |
| 19:33 | 安装 0.3.0 后在 HyperFluent 点击「独显直连」，出现宿主同款 Fluent 确认对话框，点击默认的「取消」 | 对话框在同一 HyperFluent 窗口内关闭；仍显示「混合输出」「极速」，无报错；Intel UHD 仍存在，`LastBootUpTime` 保持 19:18:56，没有新增 1074 事件，即没有写入也没有重启 |
| 19:38–19:41 | 点击性能模式计时（旧行为，0.5.0 清理前） | 插件 `SetAsync` 本体 57ms；界面点击到刷新完成 8434ms（极速→均衡）/ 8281ms（均衡→极速）；旧「性能档位 · 不可用」仍在；见下节 |
| 19:42–19:50 | 0.4.0–0.5.0 兼容清理后复测 | 旧「性能档位」卡片消失；稳定后首屏 256–325ms，点击切档 281–307ms（此前 8.3s），弹框出现 263ms；取消后显示「已取消切换…」信息提示，不再出现失败警告 |

上表说明两次重启（19:01:03、19:18:29）都由固件/EC 在写入显卡模式后经 `winlogon.exe` 发起，HyperFluent 和插件都没有调用重启或关机 API；当时原版前端仍在运行。0.6.0 起改为插件在用户确认后显式调用 Windows 重启（前端无需运行，见下）。写入显卡模式前机器为 **混合输出**（`11→0`），写入 `1` 后重启成为 **独显直连**（`11→1`），点击「混合输出」后重启恢复 **混合输出**（`11→0`）；对应社区实测项目也确认 `0x0B00` 为 `0=混合、1=独显直连`（Redmi Helper、GamingBoxLite）。最终机器已恢复到最初状态：混合输出 + 极速，交流电接通。
HyperFluent 0.6.3 中自带的旧 `XiaomiModes` 仍把 `TM2101` 当作电脑管家机型，会同时显示一张「性能档位 · 不可用」卡片，并在每次硬件刷新时阻塞约 8 秒。0.4.0 起插件对旧宿主做 A7R 兼容清理（见下节）；上游仓库对 `XiaomiModes` 的型号排除修复和回归测试仍是正式修复（独立补丁见 `contrib/upstream-xiaomi-modes-guard.patch`），重新构建/更新 HyperFluent 后无需依赖清理。

## 显卡切换确认（0.3.0–0.5.0）

HyperFluent 的 `IHardwarePlugin` 没有确认接口。0.3.0 在写入前弹出**与 HyperFluent 其他确认框一致的 Fluent `ContentDialog`**，并且不改主程序、不要求重新编译已安装的 HyperFluent 0.6.3：

- `GamingBoxGraphics.SetAsync` 先读回当前模式、做完 NVIDIA 健康检查（目标为独显直连时），再调用 `GamingBoxConfirmation.ConfirmGraphicModeAsync(current, target)`；**确认发生在任何写帧之前**。
- 插件优先使用运行中的宿主自己的确认入口：从已加载程序集定位 `HyperFluent.Desktop.App`，通过 `Application.Current` 和 `App.window` 取得当前 `MainWindow`，找到它的私有 `Confirm(string title, object text, string action, XamlRoot owner)`，再通过窗口的 `DispatcherQueue.TryEnqueue` 在 UI 线程调用。`Confirm` 内部创建 `ContentDialog`，继承 `Root.RequestedTheme`、`Root.XamlRoot`，默认按钮为关闭按钮。因此标题字体、深色卡片、按钮形状与「重置快捷键」「卸载确认」等 HyperFluent 对话框一致。已用反射核对本机 0.6.3 的方法签名。
- 对话框标题为「切换显卡模式」，主按钮「继续并重启」，关闭按钮「取消」，默认按钮与默认焦点都是「取消」。正文为：即将切换到「目标」并立即重启电脑、当前/目标模式、切换后电脑会立即重启和未保存内容丢失的提示。
- 只有主按钮返回 `ContentDialogResult.Primary` 才继续写入。点「取消」/关闭、Esc、对话框异常关闭或任何非肯定结果都会取消：`SetAsync` 直接返回，不调用 `RequestGraphicModeAsync`，因此不写 EC、不触发重启。`SetAsync` 在 `Task.Run` 线程中执行，确认通过 UI DispatcherQueue 调度，不会阻塞 WinUI 线程。
- 取消后的提示（0.5.0）：HyperFluent 的通用 `Apply` 在 `SetAsync` 返回后仍调用 `LoadHardware(plugin, value)`，并因为当前值不等于请求值显示「未切换到所选值，请检查供电和厂商服务。」，这对主动取消具有误导性。插件在取消后约 350ms 通过宿主的 `Show(string, InfoBarSeverity)` 信息栏接口显示「已取消切换，显卡模式仍为『混合输出』。」，并在约 950ms 再次检查；若仍是上述失败警告则覆盖为信息提示。这样既不修改主程序，也不把取消误报成故障。截图见下方 `cancelled.png`。
- 若宿主入口不可用（例如脚本不在 HyperFluent 窗口中运行、未来版本改变私有方法签名），则回退到原生 `MessageBoxW`：`MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2`，默认「否」，正文额外说明「是」继续/「否」取消。仅 `IDYES` 继续；弹框失败也按取消处理。该回退不用于正常 HyperFluent 界面。
- 同模式点击不会弹框，也不会写入；NVIDIA 状态非 0 时直接报错，不会先弹出确认框。

实机截图（0.5.0，点击「独显直连」后；同一 HyperFluent 窗口内的 Fluent 确认框，默认焦点在「取消」）：

![与 HyperFluent 风格一致的切换显卡模式确认框](confirmation.png)

![取消后的信息提示：已取消切换，显卡模式仍为「混合输出」](cancelled.png)

自动化验证通过 `GamingBoxGraphics` 的内部构造器注入 `(current, target) => Task<bool>`，避免测试时真人弹窗。本仓库测试覆盖了：

- Fluent 文案同时包含当前/目标模式、「立即重启」「未保存」风险说明，且不混入 Yes/No 文案；
- 原生回退文案包含「是/否」说明；
- 取消不写入、不改变硬件状态；目标健康检查失败时不弹确认；
- 同模式不弹确认；确认后分别只对两个方向写一次，读回值不变时不重复提示。

## 性能模式点击延迟定位与旧宿主清理（0.4.0–0.5.0）

用户反馈切换性能模式较慢，实测把延迟拆开如下（2026-12-23 19:38–19:50）：

| 项目 | 改之前 | 清理后 |
| --- | --- | --- |
| 插件 `GamingBoxModes.SetAsync` 本体（读当前 → SET → 读回） | 56–57ms | 56–57ms |
| 宿主管道单次 GET | 7–14ms | 7–14ms |
| 宿主管道 SET 并等待应答 | 34ms | 34ms |
| 点击「均衡/极速」到页面刷新完成 | 8434ms / 8281ms | 281–307ms |
| 旧「性能档位 · 不可用」卡片 | 存在 | 消失 |
| 稳定后的首屏加载 | >8s | 256–325ms |

定位结论：**慢的不是 GamingBoxHost 或插件写入，而是已安装 HyperFluent 0.6.3 中内置的旧 `XiaomiModes`**。A7R（TM2101）被它误认成电脑管家机型；每次硬件刷新（包括按钮点击后的 `finally LoadHardware`）都会调用小米电脑管家业务宿主并等待 `BusinessReplyAsync` 的默认 8 秒超时，随后显示「性能档位 · 不可用 / The operation was canceled.」。插件自己的 3 次管道往返只占约 57ms，却被这次 8 秒超时掩盖。

上游 `desktop/XiaomiModes.cs` 的机型排除已修复并测试（本仓库只保存独立补丁，见 `contrib/`）；但 Program Files 下的 0.6.3 不能由普通权限进程替换。因此 0.4.0 加入兼容清理 `GamingBoxLegacyHostFix`：

- 仅在 `SystemManufacturer=TIMI`、`SystemProductName=A7R`、`BaseBoardProduct=TM2101` 匹配且原版版本符合时执行；其他机型的插件不会触发清理。
- 插件构造时启动后台重试（最长约 15 秒），等待 `App.window` 和 `MainWindow.hardware` 就绪；找到类型为 `HyperFluent.Desktop.XiaomiModes` 的内置条目后，从 `hardware` 数组中移除它，保留 ThinkBook、亮度与小米游戏盒子插件。
- 这是对旧宿主的 best-effort 兼容层；若字段或类型不存在、或任何反射异常，保持原样，后续由上游的正式型号排除修复处理。它不改注册表、文件、服务或 `XiaomiModes` 自身状态，不写 EC。
- 清理后还需注意：如果用户刚强制结束过 HyperFluent，GamingBoxHost 的连接清理可能让重启后的**首次**打开/建连稍慢（一次首屏测得 12.79s，随后首屏 256ms）；页面加载完成后的点击延迟稳定在约 0.3s。插件不重试写入；该首屏差异不属于点击切档路径。

`GamingBoxHostNotice` 是 0.5.0 的配套修正：取消后替换宿主因“当前值不等于请求值”显示的通用失败警告，避免把用户主动取消误报成切换失败。它同样只在宿主窗口可用时执行，失败则静默跳过。

## 0.6.4 构建与安装验证（2026-12-23）

插件在 HyperFluent 0.6.3 与自建 0.6.4 上均已实机验证。0.6.4 使用 .NET SDK 10.0.103、Rust 1.90.0 和 MSVC 从当前源码构建，并通过 MSI 升级安装；ZIP/MSI/安装目录的 818 个文件内容一致。

- 不加载插件时打开「性能与硬件」：313ms 完成，仅 ThinkBook 与内屏亮度，**没有「性能档位 · 不可用」**，说明 `XiaomiModes` 的 GamingBox 型号排除原生生效。
- 加载插件 0.5.0 后：安装版 0.6.4 首屏 310ms；性能模式「均衡」305ms、恢复「极速」263ms；点击「独显直连」后 Fluent 确认框 253ms 出现，取消提示与状态均正常。
- 最终仍为混合输出 + 极速、接电，Intel UHD 与 NVIDIA 正常，无新增重启事件。本次没有再次执行独显直连写入。

构建与安装只使用了当前 A7R 上的源码与备份；详细记录与截图见插件仓库发布者保留的本地 `verify/` 产物（不随插件发布）。

## 0.5.1：Windows 重启后的首次请求超时

2026-12-23 20:51:14 重启电脑后（GamingBox 前端自启动已禁用、GamingBoxHost 于 20:51:31 自动启动），HyperFluent 0.6.4 首次打开硬件页出现红色提示「GamingBoxHost 未在预期时间内返回状态。」，但两个控件仍显示「混合输出 / 极速」。

现场检查（20:55）：`GamingBoxHost` 服务 Running / Automatic，`\\.\pipe\timi.player` 存在，`GamingBox.exe` 没有自启动；新的客户端读取正常，重启 HyperFluent 后首屏 303ms、无错误。说明不是服务缺失或自启动设置问题，而是**重启后的首次响应超时**。

旧客户端的问题：

- 读取只重试一次（共 2 次尝试），且超时后没有丢弃旧管道；如果宿主第一次请求响应超过 10 秒，第二次仍可能落在同一未同步的连接上。
- 性能模式 SET 完全不重试；如果用户在 Host 尚未响应时点击切档，会直接显示超时错误。`SetAsync` 的 `finally LoadHardware` 随后成功时，页面就会呈现「控件正常但顶部红色超时提示」。
- 插件加载后不会主动预热到 Host 的连接，也没有吸收冷启动首次请求的延迟。

0.5.1 的处理：

- 插件构造后后台静默预热一次性能模式读取；错误只忽略，页面加载仍走正常读取和报错。
- 读取与**幂等的性能模式 SET** 统一重试：超时/管道错误时丢弃连接，等待 250ms、500ms 后重连重试，总共最多 3 次尝试。正常几十毫秒的请求不会进入重试。
- **显卡模式 SET 不重试**：其应答丢失时固件可能已经在重启，重复发送可能造成第二次重启。新增测试确认超时后只发送一次。
- 新增 3 项管道测试：超时后读取重连、性能 SET 超时重试、显卡 SET 超时不重试；GamingBox 测试共 24 项。

本次修复后仍需在**下一次完整 Windows 重启**后确认首次打开页面不再报错；Host 服务重启/连接失效路径由新的管道测试和后续实机操作覆盖。

## 0.6.0：去掉前端依赖（2026-12-23）

**修正此前判断**：之前看到前端运行时 SET 后 `winlogon.exe` 重启，误以为 Host 的 SET 可以直接触发重启。实测把依赖拆开：

| 场景 | 操作 | 结果 |
| --- | --- | --- |
| 前端运行 | `Launcher.exe /AutoRun` → GET 显卡=0 → SET 1 | 约 8.5 秒后 `winlogon.exe` 重启（1074，`0x500ff`），重启后独显直连 |
| 前端未运行 | GET 显卡=0 → SET 1 | 10 秒超时；15 秒后 GET 仍为 0；之后约 25 秒内没有重启 |
| 前端未运行 | 上述 SET 1 超时后，用 `shutdown.exe` **手动**重启 | 重启后 **独显直连**（Intel UHD 消失）→ SET 已经写入下次启动的 MUX 标志 |
| 前端未运行 | SET 0 → 等待 8 秒 → `shutdown.exe /r /t 1` | 重启后 **混合输出**（Intel UHD 回来）；1074 为 `shutdown.exe` |
| 前端未运行 | 0.6.0 插件界面：混合输出 → 独显直连 → 确认 | 写入后 10 秒超时；插件触发 `shutdown.exe`；1074 于 21:44:21 记录 `shutdown.exe`，注释 `HyperFluent: switch graphics mode`；21:44:57 启动后为独显直连，进程仅有 `GamingBoxHost.exe`，没有 `GamingBox.exe`/`Launcher.exe` |

结论：**Host 的 `0x11` SET 会写入 MUX 标志；没有前端时它不返回应答，也不触发重启。前端只是原来的重启触发器。** 因此完全不需要启动前端，插件在写入后自行请求 Windows 重启即可。

0.6.0 实现：

- 不启动前端，也不修改 GamingBox 的启动项，保持前端自启动禁用。
- `GamingBoxGraphics.SetAsync`：用户确认后只发送一次显卡 SET；收到成功应答或写后 `TimeoutException` 都进入重启流程；其他错误（连接、校验、数据错误）不请求重启。
- `GamingBoxReboot.RequestAndWaitAsync`：以当前用户调用 `%SystemRoot%\System32\shutdown.exe /r /t 1 /c "HyperFluent: switch graphics mode"`（无需管理员）；接受退出码 0/1115/1190；`SetAsync` 在重启前保持忙碌，90 秒未重启才报错。取消、同模式、NVIDIA 健康检查失败、发送前失败都不触发重启。
- Provider 改为「写入后重启」；确认框文字改为「切换后电脑会立即重启，未保存的内容可能丢失。」
- 测试：新增「确认→写入→请求重启，取消/快速失败不重启」「显卡 SET 超时仍请求重启」；移除前端启动测试，共 **26 项**（SDK 10.0.103 全部通过）。
- 实机：0.6.0 在 HyperFluent 0.6.4 上从混合输出切到独显直连，前端全程未运行；当前为独显直连 + 极速。

## 0.6.1：MiControl 的 Auto=9 等外部 MIFS 模式（2026-12-26）

用户报告硬件页显示「性能模式 · 不可用」/「GamingBoxHost 返回了未知的性能模式值 9。」，笔记本性能明显受影响；此前使用过 [braces157/MiControl](https://github.com/braces157/MiControl)。

- 现场（2026-12-26 20:08）：原始 `0x0E` GET = **9 (`0x09`)**；显卡 1=独显直连、NVIDIA 健康 0；`GamingBoxHost` 服务 Running/Automatic。MiControl 没有运行进程，也没有找到 MiControl 的计划任务或启动项；`%APPDATA%\MiControl\config.json` 记录 `last_perf_mode=Auto`、`smart_profiles_enabled=true`、`ac_perf_mode=Auto`、`battery_perf_mode=Auto`（最后修改 12-24）。另见其充电上限 80%、亮度 70%、刷新率 119Hz（这些不是性能卡错误的原因）。
- MiControl `src/protocol.rs` 的 MIFS `0x08` 枚举：**Balance=1、Quiet=2、Turbo=3、FullSpeed=4、Auto=9、Eco=10**；顺序为 Eco→Quiet→Balance→Auto→Turbo→FullSpeed（FullSpeed 需接电）。GamingBox 本机读到的 1/2/3 与它对齐，因此 **9 是 MiControl 写入的 Auto 档，不是损坏或乱码**；GamingBox 自己的 UI 只写 0/1/2，没有 Auto/FullSpeed 选项。
- 恢复：用 Host 管道 SET 性能 `0`，76ms 返回；随后 GET 原始值 `3` = 极速。安装 0.6.1 后硬件页显示「性能模式 · 极速」；均衡↔极速切换 348/345ms。GPU 仍为独显直连。
- 0.6.1 改动：新增 `TryNormalizePerformanceMode` / `ExternalPerformanceLabel` / `PerformanceDisplayLabel`；`ReadAsync` 改用 `BuildStateFromRaw`，对 `4/9/10` 显示「全速/自动/节能（外部设置）」，其它未知值显示「外部模式 N」，同时保留「静谧/均衡/极速」选项，不再让整张卡不可用；`SetAsync` 允许从外部档位写回 0/1/2，点击外部当前项是 no-op，其它未知目标仍拒绝；写后读回错误信息使用显示标签。
- 测试 26 项（更新）：外部标签与选项、未知值仍显示、Auto→极速写回并读回、外部当前项 no-op、未知目标不写入。
- 若仍使用 MiControl：它的 Smart Profiles 在插电时按 `ac_perf_mode` 写档；当前配置是 Auto。建议关闭 Smart Profiles，或把 AC/Battery 档位改为 Turbo/Quiet，避免再次写入 Auto。

## 寄存器/工具链旁证

- `GamingBoxHost` 在 `0x1400a5140` 对 `Gaming.SpecialPipeInfo` 只处理类型 2/3；A7 的 `QuantaCommonPipeInfo` 走 `0x1400a3e60`，其中命令 `0x0E` 调性能读写、`0x0F` 调小键盘/方向键读写、`0x11` 调显卡读写。
- `SystemInfo` 的 field 1 选择器在 `0x1400a53b0` 分派：`3` 调 `Win32_VideoController` 查询；`FUN_1400894d0` 发起 `SELECT * FROM Win32_VideoController`，结果按 NVIDIA 项的 `ConfigManagerErrorCode` 归为 `0/1/2`。
- 独立用户态项目 [GamingBoxLite](https://github.com/MaxCrazy1101/GamingBoxLite) 与 [Redmi Helper](https://github.com/Kc040321/redmi-helper) 对 A7S / A7R 的 `0x0B00` 及 `0x0800` 有相同结论：`0=混合、1=独显直连`，极速读回可为 3，显卡切换需重启。
- 原版前端把 `a7_fan_mode` 的 `0` 或 `3` 都映射到极速、`1` 均衡、`2` 静谧；旧版 UI 在电池下不写极速，并在接到断电通知时尝试写回均衡。插件保留相同档位编码，但对“已处于极速时拔电”的状态以当前值加注显示，不静默伪造当前档位。

## 未验证边界

- 未在 A7、A7S、A2、Diablo 上验证，插件明确不匹配这些机型。
- 未在禁用 NVIDIA 设备的真实机身上触发 status 1/2；该分支由 `Win32_VideoController` 逻辑反推并在单元测试/仿造管道的协议层覆盖。
- 未在电池下实际把极速切成其他档位；电源限制由 `GetSystemPowerStatus` 和选项生成逻辑测试覆盖。
- 未验证其他语言、重装系统或原版 1.4.1.858 以外的宿主；版本不匹配时插件会拒绝写入。

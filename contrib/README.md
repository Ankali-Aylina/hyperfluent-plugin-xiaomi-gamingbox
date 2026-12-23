# 给上游 HyperFluent 的可选补丁

`upstream-xiaomi-modes-guard.patch` 只包含 `desktop/XiaomiModes.cs` 和 `tests/Modes/Program.cs` 的型号排除修复，用于让上游不再把 GamingBox 机型（包括 A7R/TM2101）误认成需要小米电脑管家业务宿主的机型。

它不是本插件的运行依赖：

- 在已安装的 HyperFluent 0.6.3 上，插件会做 best-effort 兼容清理，让当前版本立即恢复约 0.3 秒的切档延迟并隐藏错误的「性能档位 · 不可用」卡片。
- 如果上游以后合入该补丁并发布新版，插件仍可工作，且不再需要依赖兼容清理。

## 建议的上游 PR

- 标题：`fix(hardware): stop claiming GamingBox models in XiaomiModes`
- 范围：只改 `desktop/XiaomiModes.cs`、`tests/Modes/Program.cs`；不夹带插件、构建产物或文档大改。
- 验证：`dotnet run --project tests/Modes/HyperFluent.ModesTests.csproj -c Release --nologo`（本机 18 项通过），以及说明该问题在 A7R/TM2101 的 HyperFluent 0.6.3 上实测会导致约 8 秒等待和「性能档位 · 不可用」。
- 公开 patch 的本地应用：

```powershell
git apply path\to\upstream-xiaomi-modes-guard.patch
```

是否提交以及如何表述由仓库维护者决定；本插件不要求先合入上游才能发布或使用。

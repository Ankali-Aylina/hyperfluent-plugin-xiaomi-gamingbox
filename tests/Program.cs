using System.Diagnostics;
using System.IO.Pipes;
using HyperFluent.Hardware;
using HyperFluent.XiaomiGamingBox;

namespace HyperFluent.GamingBoxTests;

internal static class Program
{
    private static readonly List<string> Failures = [];

    private static async Task<int> Main()
    {
        Run("model matching is scoped to TIMI A7R / TM2101", () =>
        {
            Require(GamingBoxA7R.IsSupportedHardware("TIMI", "A7R", "TM2101"), "A7R should match");
            Require(GamingBoxA7R.IsSupportedHardware(" timi ", "a7r", "tm2101 "), "matching should trim and ignore case");
            Require(!GamingBoxA7R.IsSupportedHardware("LENOVO", "21LF", "21LF"), "ThinkBook must not match");
            Require(!GamingBoxA7R.IsSupportedHardware("TIMI", "A7S", "TM2037"), "A7S is not verified by this adapter");
            Require(!GamingBoxA7R.IsSupportedHardware("TIMI", "A7R", "TM2037"), "product and board must agree");
            Require(!GamingBoxA7R.IsSupportedHardware(null, "A7R", "TM2101"), "manufacturer is required");
        });
        Run("only the verified GamingBox bundle version is accepted", () =>
        {
            Require(GamingBoxA7R.IsSupportedBundleVersion("1.4.1.858"), "expected bundle version");
            Require(GamingBoxA7R.IsSupportedBundleVersion(" 1.4.1.858 "), "trimmed bundle version");
            Require(!GamingBoxA7R.IsSupportedBundleVersion("1.4.1.857"), "older bundle must be rejected");
            Require(!GamingBoxA7R.IsSupportedBundleVersion(null), "missing bundle version must be rejected");
        });
        Run("wire requests match the live-verified GamingBoxHost frames", () =>
        {
            Equal("0000000001080E", Hex(GamingBoxProtocol.BuildQuantaGet(QuantaCommand.PerformanceMode)), "GET performance");
            Equal("00000000010811", Hex(GamingBoxProtocol.BuildQuantaGet(QuantaCommand.GraphicMode)), "GET graphic");
            Equal("0000000001080E10012001", Hex(GamingBoxProtocol.BuildQuantaSet(QuantaCommand.PerformanceMode, 1)), "SET balanced");
            Equal("0000000001080E10012000", Hex(GamingBoxProtocol.BuildQuantaSet(QuantaCommand.PerformanceMode, 0)), "SET fast");
            Equal("0000000001081110012001", Hex(GamingBoxProtocol.BuildQuantaSet(QuantaCommand.GraphicMode, 1)), "SET discrete");
            Equal("000000000C0803", Hex(GamingBoxProtocol.BuildDiscreteGpuStatusRequest()), "GET discrete status");
            Equal("0000000001080E", Hex(GamingBoxProtocol.BuildQueuedPerformanceModeGet()), "queued perf getter");
            Equal("0000000001081110012000", Hex(GamingBoxProtocol.BuildQueuedGraphicModeSet(0)), "queued hybrid setter");
        });
        Run("QuantaCommon server frames decode commands and values", () =>
        {
            Require(DecodeQuanta("0000000001080E2003", out QuantaMessage fast), "fast frame");
            Require(fast.Command == 0x0E && fast.Value == 3 && !fast.IsSet, "fast readback is 3 and is a reply");
            Require(DecodeQuanta("00000000010811", out QuantaMessage hybrid), "hybrid frame");
            Require(hybrid.Command == 0x11 && hybrid.Value == 0 && !hybrid.IsSet, "value zero omitted means hybrid reply");
            Require(DecodeQuanta("000000000108112001", out QuantaMessage discrete), "discrete frame");
            Require(discrete.Command == 0x11 && discrete.Value == 1, "direct graphic mode is one");
            Require(DecodeQuanta("0000000001080F2002", out QuantaMessage downKey), "down-arrow frame");
            Require(downKey.Command == 0x0F && downKey.Value == 2, "unrelated Quanta command should still parse");
            Require(DecodeQuanta("0000000001080E10012001", out QuantaMessage setEcho), "set echo");
            Require(setEcho.IsSet && setEcho.Value == 1, "set echo carries set/value fields");
        });
        Run("malformed or truncated frames are rejected", () =>
        {
            Require(!GamingBoxProtocol.TryDecodeServerFrame([], out _, out _), "empty frame");
            Require(!GamingBoxProtocol.TryDecodeServerFrame([0, 0, 0, 1, 1, 8, 14], out _, out _), "nonzero header");
            Require(!GamingBoxProtocol.TryParseQuantaBody([], out _), "empty Quanta body");
            Require(!GamingBoxProtocol.TryParseQuantaBody([0x08], out _), "truncated command varint");
            Require(!GamingBoxProtocol.TryParseQuantaBody([0x08, 0x8E], out _), "unterminated command varint");
            Require(!GamingBoxProtocol.TryParseQuantaBody([0x0A, 0x00], out _), "field one with wrong wire type");
            Require(!GamingBoxProtocol.TryParseQuantaBody([0x08, 0x0E, 0x22, 0x05, 0x00], out _), "truncated unknown field");
            Require(GamingBoxProtocol.TryParseQuantaBody([0x08, 0x0E, 0x78, 0x01], out QuantaMessage skipped) &&
                skipped.Command == 0x0E, "unknown field can be skipped");
        });
        Run("SystemInfo discrete-status frames decode field 3 with proto3 default zero", () =>
        {
            Require(GamingBoxProtocol.TryParseSystemInfoBody([0x08, 0x03], out int selector0, out int status0) &&
                selector0 == 3 && status0 == 0, "omitted status means healthy");
            Require(GamingBoxProtocol.TryParseSystemInfoBody([0x08, 0x03, 0x18, 0x01], out int selector1, out int status1) &&
                selector1 == 3 && status1 == 1, "status one");
            Require(GamingBoxProtocol.TryParseSystemInfoBody([0x12, 0x02, 0x4F, 0x4B, 0x08, 0x03, 0x18, 0x02], out int selector2, out int status2) &&
                selector2 == 3 && status2 == 2, "unknown field two is skipped and status two is read");
            Require(!GamingBoxProtocol.TryParseSystemInfoBody([0x08, 0x03, 0x18, 0x80], out _, out _), "truncated status varint");
            Require(!GamingBoxProtocol.TryParseSystemInfoBody([0x12, 0x02, 0x00], out _, out _), "truncated string field");
        });
        Run("performance mode readback normalization maps 3 and 0 to fast", () =>
        {
            Equal(0, GamingBoxProtocol.NormalizePerformanceMode(0), "raw zero is fast");
            Equal(0, GamingBoxProtocol.NormalizePerformanceMode(3), "raw three is fast readback");
            Equal(1, GamingBoxProtocol.NormalizePerformanceMode(1), "balanced");
            Equal(2, GamingBoxProtocol.NormalizePerformanceMode(2), "quiet");
            foreach (int raw in new[] { 4, 5, 9, 10, -1, 99 })
            {
                Exception error = CaptureSync(() => GamingBoxProtocol.NormalizePerformanceMode(raw));
                Require(error is InvalidDataException, $"raw {raw} should be rejected");
            }
            Equal("极速", GamingBoxProtocol.PerformanceLabel(0), "fast label");
            Equal("均衡", GamingBoxProtocol.PerformanceLabel(1), "balanced label");
            Equal("静谧", GamingBoxProtocol.PerformanceLabel(2), "quiet label");
            Require(GamingBoxProtocol.TryNormalizePerformanceMode(3, out int normalizedFast) && normalizedFast == 0, "TryNormalize maps fast readback");
            foreach ((int raw, string label) in new[]
            {
                (9, "自动（外部设置）"), (10, "节能（外部设置）"), (4, "全速（外部设置）"), (7, "外部模式 7")
            })
            {
                Require(!GamingBoxProtocol.TryNormalizePerformanceMode(raw, out _), $"raw {raw} is an external profile");
                Equal(label, GamingBoxProtocol.ExternalPerformanceLabel(raw), "external profile label");
            }
            Equal("极速", GamingBoxProtocol.PerformanceDisplayLabel(3), "display fast readback");
            Equal("自动（外部设置）", GamingBoxProtocol.PerformanceDisplayLabel(9), "display external auto");
        });
        Run("performance choices follow AC state", () =>
        {
            RequireChoices(GamingBoxModes.BuildState(0, acOnline: true), 0, [2, 1, 0], ["静谧", "均衡", "极速"]);
            RequireChoices(GamingBoxModes.BuildState(1, acOnline: false), 1, [2, 1], ["静谧", "均衡"]);
            RequireChoices(GamingBoxModes.BuildState(0, acOnline: false), 0, [2, 1, 0], ["静谧", "均衡", "极速（当前，需接电）"]);
            RequireChoices(GamingBoxModes.BuildStateFromRaw(9, acOnline: true), 9, [2, 1, 0, 9], ["静谧", "均衡", "极速", "自动（外部设置）"]);
            RequireChoices(GamingBoxModes.BuildStateFromRaw(4, acOnline: false), 4, [2, 1, 4], ["静谧", "均衡", "全速（外部设置）"]);
        });
        await RunAsync("mode plugin reads the actual fast readback and normalizes it", async () =>
        {
            var backend = new FakeBackend { PerformanceRaw = 3 };
            var plugin = new GamingBoxModes(backend, () => true, () => true);
            HardwareState? state = await plugin.ReadAsync();
            Require(state != null && state.Current == 0 && state.Label == "极速", "fast state was not normalized");
            Require(state!.Choices.Any(option => option.Value == 0 && option.Label == "极速"), "fast option missing on AC");
            var unmatched = new GamingBoxModes(backend, () => true, () => false);
            Require(await unmatched.ReadAsync() == null && backend.PerformanceReads == 1, "unmatched model should not touch the host");
        });
        await RunAsync("mode plugin shows external MiControl modes and can recover to fast", async () =>
        {
            var backend = new FakeBackend { PerformanceRaw = 9 };
            var plugin = new GamingBoxModes(backend, () => true, () => true);
            HardwareState? state = await plugin.ReadAsync();
            Require(state != null && state.Current == 9 && state.Label == "自动（外部设置）", "MiControl Auto should be shown instead of failing");
            Require(state!.Choices.Any(option => option.Value == 0 && option.Label == "极速"), "fast must remain selectable from an external mode");
            await plugin.SetAsync(9);
            Require(backend.PerformanceWrites == 0, "the external current option must be a no-op");
            await plugin.SetAsync(0);
            Require(backend.PerformanceWrites == 1 && backend.LastPerformanceWrite == 0 && backend.PerformanceRaw == 3, "requesting fast from Auto must write once");
            state = await plugin.ReadAsync();
            Require(state != null && state.Current == 0 && state.Label == "极速", "fast must read back normalized");

            foreach (int raw in new[] { 4, 10, 7 })
            {
                backend.PerformanceRaw = raw;
                state = await plugin.ReadAsync();
                string expected = raw switch { 4 => "全速", 10 => "节能", _ => "外部模式" };
                Require(state != null && state.Current == raw && state.Label.Contains(expected), $"raw {raw} should remain visible as an external mode");
            }
            Exception unknown = await Capture(() => plugin.SetAsync(5));
            Require(unknown is InvalidOperationException && backend.PerformanceWrites == 1, "an unrecognized external option must not be written");
        });
        await RunAsync("mode plugin gates fast on AC and skips no-op writes", async () =>
        {
            var backend = new FakeBackend { PerformanceRaw = 3 };
            var plugin = new GamingBoxModes(backend, () => false, () => true);
            await plugin.SetAsync(0);
            Require(backend.PerformanceWrites == 0, "fast-to-fast on battery should be a no-op");
            await plugin.SetAsync(1);
            Require(backend.PerformanceWrites == 1 && backend.LastPerformanceWrite == 1 && backend.PerformanceRaw == 1, "battery balanced write");
            Exception denied = await Capture(() => plugin.SetAsync(0));
            Require(denied is InvalidOperationException && denied.Message.Contains("电源"), "fast on battery must be refused");
            Require(backend.PerformanceWrites == 1, "refused fast must not write");
            Exception unknown = await Capture(() => plugin.SetAsync(7));
            Require(unknown is InvalidOperationException && backend.PerformanceWrites == 1, "unknown option must not write");
            var onAc = new GamingBoxModes(backend, () => true, () => true);
            await onAc.SetAsync(0);
            Require(backend.PerformanceWrites == 2 && backend.LastPerformanceWrite == 0 && backend.PerformanceRaw == 3, "AC fast write and readback");
            await onAc.SetAsync(0);
            Require(backend.PerformanceWrites == 2, "second fast request was a no-op");
        });
        await RunAsync("mode plugin rejects a write whose readback never matches", async () =>
        {
            var backend = new FakeBackend { PerformanceRaw = 3 };
            backend.OnPerformanceWrite = _ => backend.PerformanceRaw = 1;
            var plugin = new GamingBoxModes(backend, () => true, () => true);
            await plugin.SetAsync(1);
            Require(backend.PerformanceWrites == 1, "balanced write count");
            backend = new FakeBackend { PerformanceRaw = 3 };
            backend.OnPerformanceWrite = _ => { };
            plugin = new GamingBoxModes(backend, () => true, () => true);
            Exception error = await Capture(() => plugin.SetAsync(1));
            Require(error is InvalidOperationException && error.Message.Contains("读回"), "stale readback must be reported");
            Require(backend.PerformanceWrites == 1, "write should not be retried after a stale readback");
        });
        await RunAsync("graphics plugin reads both output modes and rejects unknown values", async () =>
        {
            var backend = new FakeBackend { GraphicRaw = 0 };
            var plugin = new GamingBoxGraphics(backend, () => true, (_, _) => Task.FromResult(false), () => Task.CompletedTask);
            HardwareState? hybrid = await plugin.ReadAsync();
            Require(hybrid != null && hybrid.Current == 0 && hybrid.Label == "混合输出", "hybrid read");
            RequireChoices(hybrid!, 0, [0, 1], ["混合输出", "独显直连"]);
            Require(plugin.Name.Contains("重启"), "the control must warn that switching restarts immediately");
            backend.GraphicRaw = 1;
            HardwareState? discrete = await plugin.ReadAsync();
            Require(discrete != null && discrete.Current == 1 && discrete.Label == "独显直连", "discrete read");
            backend.GraphicRaw = 2;
            Exception error = await Capture(() => plugin.ReadAsync());
            Require(error is InvalidDataException && error.Message.Contains('2'), "unknown graphic mode should fail");
            var unmatched = new GamingBoxGraphics(backend, () => false, (_, _) => Task.FromResult(true), () => Task.CompletedTask);
            Require(await unmatched.ReadAsync() == null, "unmatched model should return null");
        });
        await RunAsync("graphics plugin blocks direct mode when the NVIDIA device is unhealthy", async () =>
        {
            var backend = new FakeBackend { GraphicRaw = 0, DiscreteStatus = 1 };
            bool confirmationShown = false;
            bool rebootRequested = false;
            var plugin = new GamingBoxGraphics(backend, () => true, (_, _) => { confirmationShown = true; return Task.FromResult(true); }, () => { rebootRequested = true; return Task.CompletedTask; });
            Exception disabled = await Capture(() => plugin.SetAsync(1));
            Require(disabled is InvalidOperationException && disabled.Message.Contains("设备管理器"), "disabled GPU message");
            Require(backend.GraphicWrites == 0 && backend.DiscreteReads == 1, "disabled GPU must not be written");
            Require(!confirmationShown, "an unhealthy GPU should fail before asking to reboot");
            backend.DiscreteStatus = 2;
            Exception error = await Capture(() => plugin.SetAsync(1));
            Require(error is InvalidOperationException && error.Message.Contains("异常"), "error GPU message");
            Require(backend.GraphicWrites == 0, "unhealthy GPU must not be written");
            Require(!confirmationShown, "confirmation should still not be shown for an unhealthy GPU");
            Require(!rebootRequested, "an unhealthy GPU must not request a reboot");
        });
        await RunAsync("graphics plugin asks before every reboot and treats No as a safe cancel", async () =>
        {
            string textToDiscrete = GamingBoxConfirmation.BuildDialogText(0, 1);
            Require(textToDiscrete.Contains("混合输出") && textToDiscrete.Contains("独显直连"), "dialog should name both modes");
            Require(textToDiscrete.Contains("立即重启") && textToDiscrete.Contains("未保存"), "dialog should explain data loss and immediate reboot");
            Require(!textToDiscrete.Contains("选择「是」"), "Fluent dialog uses its own action labels instead of Yes/No prose");
            string textToHybrid = GamingBoxConfirmation.BuildDialogText(1, 0);
            Require(textToHybrid.Contains("混合输出") && textToHybrid.Contains("独显直连"), "dialog should name both modes for the reverse direction");
            Require(textToDiscrete != textToHybrid, "the target must be visible in the dialog text");
            string nativeText = GamingBoxConfirmation.BuildNativeText(0, 1);
            Require(nativeText.Contains("选择「是」") && nativeText.Contains("选择「否」"), "the native fallback should explain Yes/No buttons");

            var backend = new FakeBackend { GraphicRaw = 0, DiscreteStatus = 0 };
            var prompts = new List<(int Current, int Target)>();
            var cancel = new GamingBoxGraphics(backend, () => true, (current, target) => { prompts.Add((current, target)); return Task.FromResult(false); }, () => Task.CompletedTask);
            await cancel.SetAsync(1);
            Require(backend.DiscreteReads == 1, "health is still checked before asking the user");
            Require(backend.GraphicWrites == 0 && backend.GraphicRaw == 0, "No must leave the hardware untouched");
            Require(prompts.SequenceEqual([(0, 1)]), "the prompt should receive current and target modes");

            backend = new FakeBackend { GraphicRaw = 1, DiscreteStatus = 2 };
            prompts.Clear();
            cancel = new GamingBoxGraphics(backend, () => true, (current, target) => { prompts.Add((current, target)); return Task.FromResult(false); }, () => Task.CompletedTask);
            await cancel.SetAsync(0);
            Require(backend.GraphicWrites == 0 && backend.GraphicRaw == 1, "cancelling hybrid also must not write or reboot");
            Require(backend.DiscreteReads == 0, "returning to hybrid does not need the NVIDIA health query");
            Require(prompts.SequenceEqual([(1, 0)]), "hybrid prompt should receive current and target modes");
        });
        await RunAsync("graphics plugin writes only real changes and allows returning to hybrid", async () =>
        {
            var backend = new FakeBackend { GraphicRaw = 0, DiscreteStatus = 0 };
            var prompts = new List<(int Current, int Target)>();
            var plugin = new GamingBoxGraphics(backend, () => true, (current, target) => { prompts.Add((current, target)); return Task.FromResult(true); }, () => Task.CompletedTask);
            await plugin.SetAsync(0);
            Require(backend.GraphicWrites == 0 && backend.DiscreteReads == 0, "same mode is a no-op without a health query");
            Require(prompts.Count == 0, "same mode must not prompt for a reboot");
            await plugin.SetAsync(1);
            Require(backend.GraphicWrites == 1 && backend.LastGraphicWrite == 1 && backend.GraphicRaw == 1, "direct write");
            Require(backend.DiscreteReads == 1, "direct mode checks GPU health once");
            Require(prompts.SequenceEqual([(0, 1)]), "direct mode should ask exactly once");
            backend.DiscreteStatus = 2;
            await plugin.SetAsync(0);
            Require(backend.GraphicWrites == 2 && backend.LastGraphicWrite == 0 && backend.GraphicRaw == 0, "hybrid write");
            Require(backend.DiscreteReads == 1, "hybrid write does not depend on GPU health");
            Require(prompts.SequenceEqual([(0, 1), (1, 0)]), "hybrid switch should ask once with the current and target modes");
            Exception unknown = await Capture(() => plugin.SetAsync(4));
            Require(unknown is InvalidOperationException && backend.GraphicWrites == 2, "unknown output option must not write");
        });
        await RunAsync("graphics plugin requests reboot after confirmation and a write, never on cancel/failure", async () =>
        {
            var backend = new FakeBackend { GraphicRaw = 0, DiscreteStatus = 0 };
            var events = new List<string>();
            var plugin = new GamingBoxGraphics(backend, () => true,
                (_, _) => { events.Add("confirm"); return Task.FromResult(true); },
                () => { events.Add("reboot"); return Task.CompletedTask; });
            backend.OnGraphicWrite = _ => events.Add("write");
            await plugin.SetAsync(1);
            Require(events.SequenceEqual(["confirm", "write", "reboot"]), "reboot must happen after confirmation and the MIFS write");
            Require(backend.GraphicWrites == 1 && backend.LastGraphicWrite == 1, "confirmed direct write");

            backend = new FakeBackend { GraphicRaw = 0, DiscreteStatus = 0 };
            events.Clear();
            var cancel = new GamingBoxGraphics(backend, () => true,
                (_, _) => { events.Add("confirm"); return Task.FromResult(false); },
                () => { events.Add("reboot"); return Task.CompletedTask; });
            await cancel.SetAsync(1);
            Require(events.SequenceEqual(["confirm"]), "canceling must not write or request a reboot");
            Require(backend.GraphicWrites == 0, "canceling must not write");

            backend = new FakeBackend { GraphicRaw = 0, DiscreteStatus = 0 };
            void Reboot() => events.Add("reboot");
            events.Clear();
            var fail = new GamingBoxGraphics(backend, () => true,
                (_, _) => Task.FromResult(true),
                () => { Reboot(); return Task.CompletedTask; });
            backend.GraphicWriteException = new IOException("pipe broken");
            Exception error = await Capture(() => fail.SetAsync(1));
            Require(error is IOException && backend.GraphicWrites == 1, "a fast write failure must surface");
            Require(events.Count == 0, "a fast write failure must not request a reboot");
        });
        await RunAsync("graphics plugin treats a graphics SET timeout as accepted and still reboots", async () =>
        {
            var backend = new FakeBackend { GraphicRaw = 0, DiscreteStatus = 0 };
            bool rebootRequested = false;
            var plugin = new GamingBoxGraphics(backend, () => true,
                (_, _) => Task.FromResult(true),
                () => { rebootRequested = true; return Task.CompletedTask; });
            backend.GraphicWriteException = new TimeoutException("GamingBoxHost 未在预期时间内返回状态。");
            await plugin.SetAsync(1);
            Require(backend.GraphicWrites == 1 && backend.LastGraphicWrite == 1, "timeout should follow one delivered graphics write, never a retry");
            Require(rebootRequested, "the timeout path must still request the Windows reboot");
        });
        await RunAsync("pipe client filters unrelated broadcasts and reads fast mode", async () =>
        {
            string pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            var serving = ServeOnceAsync(pipe,
                GamingBoxProtocol.BuildQuantaGet(QuantaCommand.PerformanceMode),
                Convert.FromHexString("0000000005080212024F4B"),
                Convert.FromHexString("0000000001080E2003"));
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromSeconds(3), checkHost: false);
            Equal(3, await client.ReadPerformanceModeAsync(CancellationToken.None), "fast mode from pipe");
            await serving;
        });
        await RunAsync("pipe client sends exact set frames and accepts their reply", async () =>
        {
            string pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            var serving = ServeOnceAsync(pipe,
                GamingBoxProtocol.BuildQuantaSet(QuantaCommand.PerformanceMode, 1),
                Convert.FromHexString("0000000001080E2001"));
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromSeconds(3), checkHost: false);
            await client.RequestPerformanceModeAsync(1, CancellationToken.None);
            await serving;

            pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            serving = ServeOnceAsync(pipe,
                GamingBoxProtocol.BuildQuantaSet(QuantaCommand.GraphicMode, 1),
                Convert.FromHexString("000000000108112001"));
            client = new GamingBoxHostClient(pipe, TimeSpan.FromSeconds(3), checkHost: false);
            await client.RequestGraphicModeAsync(1, CancellationToken.None);
            await serving;
        });
        await RunAsync("pipe client reads discrete GPU health from SystemInfo field 3", async () =>
        {
            string pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            var serving = ServeOnceAsync(pipe,
                GamingBoxProtocol.BuildDiscreteGpuStatusRequest(),
                Convert.FromHexString("0000000005080212024F4B"),
                Convert.FromHexString("000000000C08031802"));
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromSeconds(3), checkHost: false);
            Equal(2, await client.ReadDiscreteGpuStatusAsync(CancellationToken.None), "unhealthy GPU code from pipe");
            await serving;
        });
        await RunAsync("pipe client retries a read after a timeout and reconnects", async () =>
        {
            string pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            var serving = ServeDropFirstRequestAsync(pipe,
                GamingBoxProtocol.BuildQuantaGet(QuantaCommand.PerformanceMode),
                Convert.FromHexString("0000000001080E2003"));
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromMilliseconds(300), checkHost: false);
            var elapsed = Stopwatch.StartNew();
            Equal(3, await client.ReadPerformanceModeAsync(CancellationToken.None), "read after timeout");
            elapsed.Stop();
            Require(elapsed.ElapsedMilliseconds >= 250, "the first read attempt should have actually timed out");
            Equal(2, await serving, "read should be sent again on a fresh connection");
        });
        await RunAsync("pipe client retries an idempotent performance SET after a timeout", async () =>
        {
            string pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            var serving = ServeDropFirstRequestAsync(pipe,
                GamingBoxProtocol.BuildQuantaSet(QuantaCommand.PerformanceMode, 1),
                Convert.FromHexString("0000000001080E2001"));
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromMilliseconds(300), checkHost: false);
            await client.RequestPerformanceModeAsync(1, CancellationToken.None);
            Equal(2, await serving, "performance SET should be retried once");
        });
        await RunAsync("pipe client never retries the reboot-triggering graphics SET", async () =>
        {
            string pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            var serving = ServeDropFirstRequestAsync(pipe,
                GamingBoxProtocol.BuildQuantaSet(QuantaCommand.GraphicMode, 1),
                replyOnRetry: null);
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromMilliseconds(300), checkHost: false);
            Exception error = await Capture(() => client.RequestGraphicModeAsync(1, CancellationToken.None));
            Require(error is TimeoutException, "a lost graphics SET reply must surface as a timeout");
            Equal(1, await serving, "the graphics SET must be sent exactly once");
        });
        await RunAsync("pipe client reuses one connection for mixed reads and writes", async () =>
        {
            string pipe = "hf-gb-" + Guid.NewGuid().ToString("N");
            var serving = ServeSequenceAsync(pipe,
                (GamingBoxProtocol.BuildQuantaGet(QuantaCommand.PerformanceMode),
                    new[] { Convert.FromHexString("0000000001080E2003") }),
                (GamingBoxProtocol.BuildQuantaSet(QuantaCommand.PerformanceMode, 1),
                    new[] { Convert.FromHexString("0000000001080E2001") }),
                (GamingBoxProtocol.BuildQuantaGet(QuantaCommand.GraphicMode),
                    new[] { Convert.FromHexString("000000000108112001") }),
                (GamingBoxProtocol.BuildDiscreteGpuStatusRequest(),
                    new[] { Convert.FromHexString("000000000C0803") }));
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromSeconds(3), checkHost: false);
            Equal(3, await client.ReadPerformanceModeAsync(CancellationToken.None), "first request on shared pipe");
            await client.RequestPerformanceModeAsync(1, CancellationToken.None);
            Equal(1, await client.ReadGraphicModeAsync(CancellationToken.None), "second mode read on shared pipe");
            Equal(0, await client.ReadDiscreteGpuStatusAsync(CancellationToken.None), "third request on shared pipe");
            await serving;
        });
        await RunAsync("pipe client reports a missing host clearly", async () =>
        {
            string pipe = "hf-gb-missing-" + Guid.NewGuid().ToString("N");
            var client = new GamingBoxHostClient(pipe, TimeSpan.FromMilliseconds(200), checkHost: false);
            Exception error = await Capture(() => client.ReadPerformanceModeAsync(CancellationToken.None));
            Require(error is InvalidOperationException && error.Message.Contains("GamingBoxHost"), "missing-host error should name the service");
        });

        Console.WriteLine(Failures.Count == 0 ? "ALL PASS" : $"FAILED {Failures.Count}: {string.Join(", ", Failures)}");
        return Failures.Count == 0 ? 0 : 1;
    }

    private static Task ServeOnceAsync(string pipeName, byte[] expectedRequest, params byte[][] replies) =>
        ServeSequenceAsync(pipeName, (expectedRequest, replies));

    private static async Task ServeSequenceAsync(string pipeName, params (byte[] Request, byte[][] Replies)[] steps)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Message, PipeOptions.Asynchronous);
        await server.WaitForConnectionAsync(timeout.Token);
        foreach ((byte[] expectedRequest, byte[][] replies) in steps)
        {
            byte[] request = new byte[256];
            int read = await server.ReadAsync(request.AsMemory(0, request.Length), timeout.Token);
            if (!request.AsSpan(0, read).SequenceEqual(expectedRequest))
                throw new InvalidOperationException($"Unexpected request bytes: {Hex(request.AsSpan(0, read))}");
            foreach (byte[] reply in replies)
            {
                await server.WriteAsync(reply, timeout.Token);
                await server.FlushAsync(timeout.Token);
                await Task.Delay(15, timeout.Token);
            }
        }
        await Task.Delay(100, timeout.Token);
    }

    /// <summary>
    /// Accepts the first request on one connection without replying, waits for
    /// the client to time out and close, then (when replyOnRetry is present)
    /// accepts the retry on a fresh connection and answers it.
    /// </summary>
    private static async Task<int> ServeDropFirstRequestAsync(string pipeName, byte[] expectedRequest, byte[]? replyOnRetry)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        int requests = 0;
        int connections = replyOnRetry is null ? 1 : 2;
        for (int attempt = 0; attempt < connections; attempt++)
        {
            await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 2,
                PipeTransmissionMode.Message, PipeOptions.Asynchronous);
            await server.WaitForConnectionAsync(timeout.Token);
            byte[] request = new byte[256];
            int read = await server.ReadAsync(request.AsMemory(0, request.Length), timeout.Token);
            requests++;
            if (!request.AsSpan(0, read).SequenceEqual(expectedRequest))
                throw new InvalidOperationException($"Unexpected request bytes: {Hex(request.AsSpan(0, read))}");
            if (attempt == 0)
            {
                try { _ = await server.ReadAsync(request.AsMemory(0, request.Length), timeout.Token); }
                catch (IOException) { }
            }
            else
            {
                await server.WriteAsync(replyOnRetry, timeout.Token);
                await server.FlushAsync(timeout.Token);
                await Task.Delay(80, timeout.Token);
            }
        }
        return requests;
    }

    private static bool DecodeQuanta(string hex, out QuantaMessage message)
    {
        message = default;
        byte[] frame = Convert.FromHexString(hex);
        if (!GamingBoxProtocol.TryDecodeServerFrame(frame, out int kind, out int bodyOffset) ||
            kind != GamingBoxProtocol.QuantaCommonKind) return false;
        return GamingBoxProtocol.TryParseQuantaBody(frame.AsSpan(bodyOffset), out message);
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    private static void Equal<T>(T expected, T actual, string note)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{note}: got {actual}, expected {expected}");
    }

    private static void Require(bool condition, string note)
    {
        if (!condition) throw new InvalidOperationException(note);
    }

    private static void RequireChoices(HardwareState state, int current, int[] values, string[] labels)
    {
        Equal(current, state.Current, "current value");
        Equal(string.Join(",", values), string.Join(",", state.Choices.Select(option => option.Value)), "choice values");
        Equal(string.Join(",", labels), string.Join(",", state.Choices.Select(option => option.Label)), "choice labels");
    }

    private static Exception CaptureSync(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            return error;
        }
        throw new InvalidOperationException("Expected the call to fail.");
    }

    private static async Task<Exception> Capture(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception error)
        {
            return error;
        }
        throw new InvalidOperationException("Expected the call to fail.");
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception error)
        {
            Failures.Add(name);
            Console.WriteLine($"FAIL {name}: {error.Message}");
        }
    }

    private static async Task RunAsync(string name, Func<Task> body)
    {
        try
        {
            await body();
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception error)
        {
            Failures.Add(name);
            Console.WriteLine($"FAIL {name}: {error.Message}");
        }
    }

    private sealed class FakeBackend : IGamingBoxBackend
    {
        public int PerformanceRaw = 3;
        public int GraphicRaw = 0;
        public int DiscreteStatus = 0;
        public int PerformanceReads;
        public int PerformanceWrites;
        public int GraphicWrites;
        public int DiscreteReads;
        public int LastPerformanceWrite = -1;
        public int LastGraphicWrite = -1;
        public Action<int>? OnPerformanceWrite { get; set; }
        public Action<int>? OnGraphicWrite { get; set; }
        public Exception? GraphicWriteException { get; set; }

        public Task<int> ReadPerformanceModeAsync(CancellationToken cancellationToken)
        {
            PerformanceReads++;
            return Task.FromResult(PerformanceRaw);
        }

        public Task RequestPerformanceModeAsync(int mode, CancellationToken cancellationToken)
        {
            PerformanceWrites++;
            LastPerformanceWrite = mode;
            if (OnPerformanceWrite is { } action) action(mode);
            else PerformanceRaw = mode == 0 ? 3 : mode;
            return Task.CompletedTask;
        }

        public Task<int> ReadGraphicModeAsync(CancellationToken cancellationToken) => Task.FromResult(GraphicRaw);

        public Task RequestGraphicModeAsync(int mode, CancellationToken cancellationToken)
        {
            GraphicWrites++;
            LastGraphicWrite = mode;
            if (GraphicWriteException is { } error) throw error;
            if (OnGraphicWrite is { } action) action(mode);
            else GraphicRaw = mode;
            return Task.CompletedTask;
        }

        public Task<int> ReadDiscreteGpuStatusAsync(CancellationToken cancellationToken)
        {
            DiscreteReads++;
            return Task.FromResult(DiscreteStatus);
        }
    }
}

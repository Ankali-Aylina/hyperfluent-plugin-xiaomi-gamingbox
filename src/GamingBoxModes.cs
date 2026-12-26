using HyperFluent.Hardware;

namespace HyperFluent.XiaomiGamingBox;

/// <summary>
/// GamingBox's A7 performance modes. The wire values are 0=fast, 1=balanced,
/// 2=quiet. A fast profile may read back as 3 (observed on RMGTG6T0P0704) and
/// is normalized to the same stable option value 0. MIFS profiles written by
/// other tools (MiControl's Auto=9/Eco=10/FullSpeed=4) are shown as the current
/// external mode and can be replaced with a normal GamingBox mode.
/// </summary>
public sealed class GamingBoxModes : IHardwarePlugin
{
    private readonly IGamingBoxBackend backend;
    private readonly Func<bool> acOnline;
    private readonly Func<bool> isMatch;

    public GamingBoxModes() : this(GamingBoxHostClient.Shared, GamingBoxPower.IsOnAc, GamingBoxA7R.IsMatch)
    {
        GamingBoxLegacyHostFix.Schedule();
        GamingBoxHostClient.ScheduleWarmup();
    }

    internal GamingBoxModes(IGamingBoxBackend backend, Func<bool> acOnline, Func<bool> isMatch)
    {
        this.backend = backend;
        this.acOnline = acOnline;
        this.isMatch = isMatch;
    }

    public string Name => "性能模式";
    public string Provider => $"REDMI G（A7R）· 小米游戏盒子 {GamingBoxA7R.SupportedBundleVersion}";

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(async () =>
    {
        if (!isMatch()) return null;
        int raw = await backend.ReadPerformanceModeAsync(CancellationToken.None);
        return BuildStateFromRaw(raw, acOnline());
    });

    public Task SetAsync(int value) => Task.Run(async () =>
    {
        if (!isMatch()) throw new InvalidOperationException("此插件仅支持 TIMI A7R（TM2101）。");
        int raw = await backend.ReadPerformanceModeAsync(CancellationToken.None);
        bool knownCurrent = GamingBoxProtocol.TryNormalizePerformanceMode(raw, out int current);
        bool knownTarget = value is GamingBoxProtocol.PerformanceFast or GamingBoxProtocol.PerformanceBalanced or GamingBoxProtocol.PerformanceQuiet;
        if (knownTarget && knownCurrent && current == value) return;
        if (!knownTarget)
        {
            // The external profile is rendered as the current option so its
            // label is visible; clicking that option is a harmless no-op.
            if (raw == value) return;
            throw new InvalidOperationException("未知的性能模式。");
        }
        if (value == GamingBoxProtocol.PerformanceFast && !acOnline())
            throw new InvalidOperationException("极速模式需要连接电源。请接通电源后再切换。");

        await backend.RequestPerformanceModeAsync(value, CancellationToken.None);

        int rawActual = raw;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            rawActual = await backend.ReadPerformanceModeAsync(CancellationToken.None);
            if (GamingBoxProtocol.TryNormalizePerformanceMode(rawActual, out int actual) && actual == value) return;
            if (attempt == 0) await Task.Delay(250);
        }
        throw new InvalidOperationException(
            $"写入后读回的性能模式与请求不一致（请求{GamingBoxProtocol.PerformanceLabel(value)}，读回{GamingBoxProtocol.PerformanceDisplayLabel(rawActual)}）。请检查供电并重试。");
    });

    internal static HardwareState BuildStateFromRaw(int raw, bool acOnline)
    {
        if (GamingBoxProtocol.TryNormalizePerformanceMode(raw, out int current))
            return BuildState(current, acOnline);
        List<HardwareOption> choices =
        [
            new(GamingBoxProtocol.PerformanceQuiet, "静谧"),
            new(GamingBoxProtocol.PerformanceBalanced, "均衡")
        ];
        if (acOnline)
            choices.Add(new(GamingBoxProtocol.PerformanceFast, "极速"));
        // Keep the real external current mode visible. It is a no-op option:
        // the user can switch back with quiet/balanced/fast.
        choices.Add(new(raw, GamingBoxProtocol.ExternalPerformanceLabel(raw)));
        return new HardwareState(raw, choices);
    }

    internal static HardwareState BuildState(int current, bool acOnline)
    {
        List<HardwareOption> choices =
        [
            new(GamingBoxProtocol.PerformanceQuiet, "静谧"),
            new(GamingBoxProtocol.PerformanceBalanced, "均衡")
        ];
        if (acOnline)
            choices.Add(new(GamingBoxProtocol.PerformanceFast, "极速"));
        else if (current == GamingBoxProtocol.PerformanceFast)
            // The EC may still be in fast mode just after unplugging. Keep the
            // real current state visible, but SetAsync refuses to enter fast
            // from another mode until AC returns.
            choices.Add(new(GamingBoxProtocol.PerformanceFast, "极速（当前，需接电）"));
        return new HardwareState(current, choices);
    }
}

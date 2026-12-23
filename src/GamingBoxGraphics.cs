using HyperFluent.Hardware;

namespace HyperFluent.XiaomiGamingBox;

/// <summary>
/// A7SR MUX output mode. GamingBoxHost writes the next-boot MUX flag; the
/// plugin then asks Windows to restart because the host's SET path does not
/// initiate a reboot without the original frontend.
/// </summary>
public sealed class GamingBoxGraphics : IHardwarePlugin
{
    private readonly IGamingBoxBackend backend;
    private readonly Func<bool> isMatch;
    private readonly Func<int, int, Task<bool>> confirm;
    private readonly Func<Task> reboot;

    public GamingBoxGraphics() : this(
        GamingBoxHostClient.Shared, GamingBoxA7R.IsMatch, GamingBoxConfirmation.ConfirmGraphicModeAsync,
        () => GamingBoxReboot.RequestAndWaitAsync())
    {
        GamingBoxLegacyHostFix.Schedule();
        GamingBoxHostClient.ScheduleWarmup();
    }

    internal GamingBoxGraphics(IGamingBoxBackend backend, Func<bool> isMatch, Func<int, int, Task<bool>> confirm, Func<Task> reboot)
    {
        this.backend = backend;
        this.isMatch = isMatch;
        this.confirm = confirm;
        this.reboot = reboot;
    }

    public string Name => "显卡模式（切换即重启）";
    public string Provider => $"REDMI G（A7R）· 小米游戏盒子 {GamingBoxA7R.SupportedBundleVersion} · 写入后重启";

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(async () =>
    {
        if (!isMatch()) return null;
        int mode = await backend.ReadGraphicModeAsync(CancellationToken.None);
        return BuildState(mode);
    });

    public Task SetAsync(int value) => Task.Run(async () =>
    {
        if (!isMatch()) throw new InvalidOperationException("此插件仅支持 TIMI A7R（TM2101）。");
        if (value is not (GamingBoxProtocol.GraphicHybrid or GamingBoxProtocol.GraphicDiscrete))
            throw new InvalidOperationException("未知的显卡输出模式。");

        int current = await backend.ReadGraphicModeAsync(CancellationToken.None);
        _ = BuildState(current);
        if (current == value) return;

        if (value == GamingBoxProtocol.GraphicDiscrete)
        {
            int status = await backend.ReadDiscreteGpuStatusAsync(CancellationToken.None);
            if (status != 0)
                throw new InvalidOperationException(DiscreteUnavailableMessage(status));
        }

        // Both directions reboot. Ask before writing and fail closed on "No",
        // Escape, the title-bar close button, or an unexpected dialog result.
        if (!await confirm(current, value))
        {
            GamingBoxHostNotice.ScheduleCancellation(current);
            return;
        }

        // GamingBoxHost writes the next-boot MUX flag. Without the original
        // frontend it intentionally never replies before the reboot, so a
        // timeout after a completed write is the normal path; the write was
        // already delivered. Do not retry it. Other failures (connection/
        // validation) surface normally and never request a reboot.
        try
        {
            await backend.RequestGraphicModeAsync(value, CancellationToken.None);
        }
        catch (TimeoutException)
        {
            // The SET was sent and GamingBoxHost is applying it; continue.
        }

        // No GamingBox.exe frontend is needed. Ask Windows to reboot, then
        // stay busy until the process is terminated by the shutdown.
        await reboot();
    });

    internal static HardwareState BuildState(int current)
    {
        return current switch
        {
            GamingBoxProtocol.GraphicHybrid => new HardwareState(current, [new(0, "混合输出"), new(1, "独显直连")]),
            GamingBoxProtocol.GraphicDiscrete => new HardwareState(current, [new(0, "混合输出"), new(1, "独显直连")]),
            _ => throw new InvalidDataException($"GamingBoxHost 返回了未知的显卡模式值 {current}。")
        };
    }

    private static string DiscreteUnavailableMessage(int status) => status switch
    {
        1 => "NVIDIA 独立显卡在设备管理器中已被禁用。请先启用独立显卡，再切换独显直连。",
        2 => "NVIDIA 独立显卡状态异常（设备管理器错误码非 0）。请先修复设备，再切换独显直连。",
        _ => $"无法确认 NVIDIA 独立显卡健康状态（状态码 {status}）。已取消切换，以免重启后黑屏。"
    };
}

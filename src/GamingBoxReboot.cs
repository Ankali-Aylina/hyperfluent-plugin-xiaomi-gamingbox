using System.ComponentModel;
using System.Diagnostics;

namespace HyperFluent.XiaomiGamingBox;

/// <summary>
/// The GamingBoxHost SET path writes the next-boot MUX flag but does not
/// initiate a reboot by itself: without the original frontend it does not
/// reply, and with the frontend running the frontend/EC handles the restart.
/// The plugin asks Windows to restart after the confirmed write so the
/// frontend is not required at all.
/// </summary>
internal static class GamingBoxReboot
{
    internal static async Task RequestAndWaitAsync(CancellationToken cancellationToken = default)
    {
        string shutdown = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        var start = new ProcessStartInfo(shutdown, "/r /t 1 /c \"HyperFluent: switch graphics mode\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        int exitCode;
        try
        {
            using var process = Process.Start(start) ??
                throw new InvalidOperationException("无法启动 Windows 的 shutdown.exe。");
            await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or TimeoutException)
        {
            throw new InvalidOperationException(
                "已写入显卡模式，但无法发起系统重启；请保存工作后手动重启电脑以完成切换。", error);
        }

        // 0 = scheduled; 1115/1190 = a shutdown is already in progress/scheduled
        // (for example when the original frontend is also running).
        if (exitCode is not (0 or 1115 or 1190))
            throw new InvalidOperationException(
                $"已写入显卡模式，但系统重启请求失败（shutdown.exe 退出码 {exitCode}）；请保存工作后手动重启电脑以完成切换。");

        // Keep SetAsync busy while Windows shuts down so the page does not
        // briefly surface read timeouts. The process is terminated by the reboot.
        for (int second = 0; second < 90; second++)
            await Task.Delay(1000, cancellationToken).ConfigureAwait(false);

        throw new InvalidOperationException(
            "已请求重启电脑，但系统在 90 秒内没有重启；请保存工作后手动重启以完成显卡模式切换。");
    }
}

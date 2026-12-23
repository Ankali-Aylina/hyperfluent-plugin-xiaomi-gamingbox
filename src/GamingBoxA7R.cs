using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace HyperFluent.XiaomiGamingBox;

internal static class GamingBoxA7R
{
    internal const string SupportedBundleVersion = "1.4.1.858";
    internal const string PipeName = "timi.player";
    internal const string HostServiceName = "GamingBoxHost";
    private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string HostServiceKey = @"SYSTEM\CurrentControlSet\Services\" + HostServiceName;
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GamingBox";
    private const string UninstallKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\GamingBox";

    /// <summary>
    /// Scoped to the model this adapter was implemented and tested on. The
    /// GamingBox UI itself also covers A7/A7S/A2/Diablo, but their EC command
    /// tables were not verified here.
    /// </summary>
    internal static bool IsMatch()
    {
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(BiosKey);
            return IsSupportedHardware(
                bios?.GetValue("SystemManufacturer") as string,
                bios?.GetValue("SystemProductName") as string,
                bios?.GetValue("BaseBoardProduct") as string);
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool IsSupportedHardware(string? manufacturer, string? product, string? board)
    {
        return string.Equals(manufacturer?.Trim(), "TIMI", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(product?.Trim(), "A7R", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(board?.Trim(), "TM2101", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSupportedBundleVersion(string? version) =>
        string.Equals(version?.Trim(), SupportedBundleVersion, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the bundle version from the original installer entry so the plugin
    /// does not write against a different GamingBoxHost protocol revision.
    /// </summary>
    internal static string? InstalledBundleVersion()
    {
        try
        {
            foreach (string keyPath in new[] { UninstallKey, UninstallKey32 })
            {
                using var uninstall = Registry.LocalMachine.OpenSubKey(keyPath);
                if (uninstall?.GetValue("DisplayVersion") is string { Length: > 0 } version) return version.Trim();
            }
            string? hostPath = HostExecutablePath();
            return hostPath == null ? null : Path.GetFileName(Path.GetDirectoryName(hostPath));
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? HostExecutablePath()
    {
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey(HostServiceKey);
            if (service?.GetValue("ImagePath") is not string imagePath || string.IsNullOrWhiteSpace(imagePath)) return null;
            imagePath = Environment.ExpandEnvironmentVariables(imagePath.Trim());
            if (imagePath.StartsWith('"'))
            {
                int end = imagePath.IndexOf('"', 1);
                return end > 1 ? imagePath[1..end] : null;
            }
            if (File.Exists(imagePath)) return imagePath;
            int exeEnd = imagePath.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exeEnd > 0 ? imagePath[..(exeEnd + 4)] : null;
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException)
        {
            return null;
        }
    }

}

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace HyperFluent.XiaomiGamingBox;

internal static class GamingBoxPower
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLine;
        public byte BatteryFlag;
        public byte Percent;
        public byte Saver;
        public uint Remaining;
        public uint FullLife;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    internal static bool IsOnAc()
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus status)) throw new Win32Exception();
        return status.AcLine == 1;
    }
}

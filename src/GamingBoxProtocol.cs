namespace HyperFluent.XiaomiGamingBox;

internal enum QuantaCommand : byte
{
    PerformanceMode = 0x0E,
    GraphicMode = 0x11
}

internal readonly record struct QuantaMessage(int Command, bool IsSet, bool Arg2, int Value);

/// <summary>
/// The subset of the GamingBoxHost wire protocol used by this plugin.
///
/// Client -> host frames begin with four zero bytes, then a protobuf-style
/// command kind, then the command payload:
///   01 08 0E                QuantaCommonPipeInfo GET A7 system performance mode
///   01 08 0E 10 01 20 01    same, SET balanced (1)
///   01 08 11                QuantaCommonPipeInfo GET A7SR graphic mode
///   01 08 11 10 01 20 01    same, SET discrete-only (1)
///   0C 08 03                SystemInfo selector 3: discrete GPU health
///
/// Host -> client notifications begin with four zero bytes too. The first
/// protobuf-style varint is the command kind (01 = QuantaCommonPipeInfo,
/// 0C = SystemInfo). QuantaCommonPipeInfo fields are:
///   field 1 (08): command, field 2 (10): isSet, field 3 (18): arg2,
///   field 4 (20): value.
/// SystemInfo uses field 1 (08) for the selector and field 3 (18) for value.
/// These field numbers were recovered from the generated serializers in
/// GamingBoxHost 1.4.1.858.
/// </summary>
internal static class GamingBoxProtocol
{
    internal const byte QuantaCommonKind = 0x01;
    internal const byte SystemInfoKind = 0x0C;
    internal const int DiscreteGraphicStatusSelector = 3;
    internal const int PerformanceQuiet = 2;
    internal const int PerformanceBalanced = 1;
    internal const int PerformanceFast = 0;
    internal const int PerformanceFastReadback = 3;
    // MIFS performance profiles written by MiControl (its MIFS 0x08 enum):
    // FullSpeed=4, Auto=9, Eco=10. GamingBox's A7 0x0E GET returns the same
    // firmware value, so these can appear even though GamingBox itself only
    // offers quiet/balanced/turbo.
    internal const int PerformanceFullSpeed = 4;
    internal const int PerformanceAuto = 9;
    internal const int PerformanceEco = 10;
    internal const int GraphicHybrid = 0;
    internal const int GraphicDiscrete = 1;

    internal static byte[] BuildQueuedPerformanceModeGet() => BuildQuantaGet(QuantaCommand.PerformanceMode);

    internal static byte[] BuildQueuedPerformanceModeSet(int mode) => BuildQuantaSet(QuantaCommand.PerformanceMode, mode);

    internal static byte[] BuildQueuedGraphicModeGet() => BuildQuantaGet(QuantaCommand.GraphicMode);

    internal static byte[] BuildQueuedGraphicModeSet(int mode) => BuildQuantaSet(QuantaCommand.GraphicMode, mode);

    internal static byte[] BuildDiscreteGpuStatusRequest()
    {
        return [0, 0, 0, 0, SystemInfoKind, 0x08, DiscreteGraphicStatusSelector];
    }

    internal static byte[] BuildQuantaGet(QuantaCommand command) => BuildQuanta(command, set: false, 0);

    internal static byte[] BuildQuantaSet(QuantaCommand command, int value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        return BuildQuanta(command, set: true, value);
    }

    private static byte[] BuildQuanta(QuantaCommand command, bool set, int value)
    {
        List<byte> frame = [0, 0, 0, 0, QuantaCommonKind, 0x08];
        AppendVarint(frame, (byte)command);
        if (set)
        {
            frame.Add(0x10);
            frame.Add(0x01);
            frame.Add(0x20);
            AppendVarint(frame, (uint)value);
        }
        return [.. frame];
    }

    /// <summary>Returns the command kind and the offset of its body in a server frame.</summary>
    internal static bool TryDecodeServerFrame(ReadOnlySpan<byte> frame, out int kind, out int bodyOffset)
    {
        kind = -1;
        bodyOffset = 0;
        if (frame.Length < 6 || frame[0] != 0 || frame[1] != 0 || frame[2] != 0 || frame[3] != 0) return false;
        int position = 4;
        if (!TryReadVarint(frame, ref position, out ulong rawKind) || rawKind > int.MaxValue) return false;
        kind = (int)rawKind;
        bodyOffset = position;
        return true;
    }

    internal static bool TryParseQuantaBody(ReadOnlySpan<byte> body, out QuantaMessage message)
    {
        int command = 0, value = 0;
        bool isSet = false, arg2 = false, hasCommand = false;
        int position = 0;
        while (position < body.Length)
        {
            if (!TryReadTag(body, ref position, out int field, out int wireType)) break;
            switch (field)
            {
                case 1:
                    if (wireType != 0 || !TryReadVarint(body, ref position, out ulong cmd) || cmd > int.MaxValue) break;
                    command = (int)cmd;
                    hasCommand = true;
                    continue;
                case 2:
                    if (wireType != 0 || !TryReadVarint(body, ref position, out ulong set) || set > 1) break;
                    isSet = set != 0;
                    continue;
                case 3:
                    if (wireType != 0 || !TryReadVarint(body, ref position, out ulong second) || second > 1) break;
                    arg2 = second != 0;
                    continue;
                case 4:
                    if (wireType != 0 || !TryReadVarint(body, ref position, out ulong rawValue) || rawValue > int.MaxValue) break;
                    value = (int)rawValue;
                    continue;
                default:
                    if (SkipField(body, ref position, wireType)) continue;
                    break;
            }
            message = default;
            return false;
        }
        if (!hasCommand)
        {
            message = default;
            return false;
        }
        message = new QuantaMessage(command, isSet, arg2, value);
        return true;
    }

    internal static bool TryParseSystemInfoBody(ReadOnlySpan<byte> body, out int selector, out int value)
    {
        selector = 0;
        value = 0;
        bool hasSelector = false;
        int position = 0;
        while (position < body.Length)
        {
            if (!TryReadTag(body, ref position, out int field, out int wireType)) return false;
            if (field == 1)
            {
                if (wireType != 0 || !TryReadVarint(body, ref position, out ulong rawSelector) || rawSelector > int.MaxValue) return false;
                selector = (int)rawSelector;
                hasSelector = true;
            }
            else if (field == 3)
            {
                if (wireType != 0 || !TryReadVarint(body, ref position, out ulong rawValue) || rawValue > int.MaxValue) return false;
                value = (int)rawValue;
            }
            else if (!SkipField(body, ref position, wireType))
            {
                return false;
            }
        }
        return hasSelector;
    }

    /// <summary>Maps both observed readback codes for the fast profile to its write code.</summary>
    internal static int NormalizePerformanceMode(int raw) => raw switch
    {
        PerformanceFast => PerformanceFast,
        PerformanceFastReadback => PerformanceFast,
        PerformanceBalanced => PerformanceBalanced,
        PerformanceQuiet => PerformanceQuiet,
        _ => throw new InvalidDataException($"GamingBoxHost 返回了未知的性能模式值 {raw}。")
    };

    /// <summary>
    /// Normalizes only the modes GamingBox's own UI can write (quiet, balanced,
    /// fast). Other MIFS profiles such as MiControl's Auto/Eco/FullSpeed are
    /// deliberately not normalized: they are shown read-only so the user can
    /// switch back to a normal GamingBox mode.
    /// </summary>
    internal static bool TryNormalizePerformanceMode(int raw, out int mode)
    {
        switch (raw)
        {
            case PerformanceFast:
            case PerformanceFastReadback:
                mode = PerformanceFast;
                return true;
            case PerformanceBalanced:
                mode = PerformanceBalanced;
                return true;
            case PerformanceQuiet:
                mode = PerformanceQuiet;
                return true;
            default:
                mode = raw;
                return false;
        }
    }

    internal static string ExternalPerformanceLabel(int raw) => raw switch
    {
        PerformanceAuto => "自动（外部设置）",
        PerformanceEco => "节能（外部设置）",
        PerformanceFullSpeed => "全速（外部设置）",
        _ => $"外部模式 {raw}"
    };

    internal static string PerformanceDisplayLabel(int raw) =>
        TryNormalizePerformanceMode(raw, out int mode) ? PerformanceLabel(mode) : ExternalPerformanceLabel(raw);

    internal static string PerformanceLabel(int mode) => mode switch
    {
        PerformanceFast => "极速",
        PerformanceBalanced => "均衡",
        PerformanceQuiet => "静谧",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static void AppendVarint(List<byte> output, ulong value)
    {
        do
        {
            byte next = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) next |= 0x80;
            output.Add(next);
        }
        while (value != 0);
    }

    private static bool TryReadTag(ReadOnlySpan<byte> data, ref int position, out int field, out int wireType)
    {
        field = 0;
        wireType = 0;
        if (!TryReadVarint(data, ref position, out ulong tag) || tag > int.MaxValue) return false;
        field = (int)(tag >> 3);
        wireType = (int)(tag & 7);
        if (field == 0 || wireType is 3 or 4 or 6 or 7) return false;
        return true;
    }

    private static bool SkipField(ReadOnlySpan<byte> data, ref int position, int wireType)
    {
        switch (wireType)
        {
            case 0:
                return TryReadVarint(data, ref position, out _);
            case 1:
                if (position + 8 > data.Length) return false;
                position += 8;
                return true;
            case 2:
                if (!TryReadVarint(data, ref position, out ulong length) || length > int.MaxValue ||
                    position + (int)length > data.Length) return false;
                position += (int)length;
                return true;
            case 5:
                if (position + 4 > data.Length) return false;
                position += 4;
                return true;
            default:
                return false;
        }
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int position, out ulong value)
    {
        value = 0;
        int shift = 0;
        for (int index = 0; index < 10; index++)
        {
            if (position >= data.Length) return false;
            byte next = data[position++];
            if (index == 9 && (next & 0xFE) != 0) return false;
            value |= (ulong)(next & 0x7F) << shift;
            if ((next & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }
}

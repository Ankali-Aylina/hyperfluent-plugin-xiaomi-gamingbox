using System.Reflection;

namespace HyperFluent.XiaomiGamingBox;

/// <summary>
/// HyperFluent 0.6.3's built-in XiaomiModes claims TM2101 and waits for its
/// 8-second XiaomiHost timeout on every hardware refresh, even though that
/// service does not support A7R. This blocks the UI after every hardware
/// click and leaves a stale "性能档位 · 不可用" card.
///
/// The source-level fix is the GamingBoxModels exclusion in XiaomiModes.
/// Installed 0.6.3 binaries cannot be replaced from a normal process, so this
/// best-effort shim removes only that one built-in plugin instance from the
/// running MainWindow's hardware array for matching A7R machines. It is a
/// no-op if the field or type is absent, and never changes other models.
/// </summary>
internal static class GamingBoxLegacyHostFix
{
    private static int scheduled;

    internal static void Schedule()
    {
        if (!GamingBoxA7R.IsMatch()) return;
        if (Interlocked.Exchange(ref scheduled, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                // The plugin is constructed while MainWindow is still building
                // its hardware array. Wait for that assignment and for the
                // window object to become available, then remove only the
                // legacy built-in XiaomiModes entry.
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    if (TryRemoveOnce()) return;
                    await Task.Delay(150).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Compatibility aid only: if the host layout differs, leave it
                // untouched and let the source-level guard handle it on a
                // rebuilt HyperFluent.
            }
        });
    }

    private static bool TryRemoveOnce()
    {
        object? window = GamingBoxConfirmation.FindRunningMainWindow();
        if (window == null) return false;
        FieldInfo? field = window.GetType().GetField("hardware",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field == null) return true;
        if (field.GetValue(window) is not Array current || current.Length == 0) return false;

        int removed = 0;
        foreach (object? plugin in current)
        {
            if (plugin is null || !IsLegacyXiaomiModes(plugin.GetType())) continue;
            removed++;
        }
        if (removed == 0) return true;

        Type elementType = current.GetType().GetElementType()!;
        Array replacement = Array.CreateInstance(elementType, current.Length - removed);
        int index = 0;
        foreach (object? plugin in current)
        {
            if (plugin is not null && IsLegacyXiaomiModes(plugin.GetType())) continue;
            replacement.SetValue(plugin, index++);
        }
        field.SetValue(window, replacement);
        return true;
    }

    private static bool IsLegacyXiaomiModes(Type type) =>
        type.FullName == "HyperFluent.Desktop.XiaomiModes" ||
        (type.Name == "XiaomiModes" && type.Namespace == "HyperFluent.Desktop");
}

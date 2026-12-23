using System.Reflection;

namespace HyperFluent.XiaomiGamingBox;

/// <summary>
/// HyperFluent's generic Apply wrapper calls LoadHardware(plugin, requested)
/// even when a plugin's SetAsync returned after the user cancelled. Its
/// comparison then raises "未切换到所选值，请检查供电和厂商服务。" — misleading
/// when nothing failed. After a cancelled MUX confirmation, replace that
/// warning with the host's own informational notice, using the same UI bridge
/// as the confirmation dialog. If the host does not expose the notice API,
/// this is a safe no-op.
/// </summary>
internal static class GamingBoxHostNotice
{
    private const string HostWarningFragment = "未切换到所选值";

    internal static void ScheduleCancellation(int current)
    {
        string message = $"已取消切换，显卡模式仍为「{GraphicLabel(current)}」。";
        _ = Task.Run(async () =>
        {
            try
            {
                object? window = GamingBoxConfirmation.FindRunningMainWindow();
                if (window == null) return;

                // Let Apply's finally block finish LoadHardware and raise its
                // mismatch warning, then replace it with an informational note.
                await Task.Delay(350).ConfigureAwait(false);
                await DispatchAsync(window, () => { Show(window, message); return 0; }).ConfigureAwait(false);
                await Task.Delay(600).ConfigureAwait(false);
                string notice = await DispatchAsync(window, () => ReadNotice(window)).ConfigureAwait(false) ?? "";
                if (notice.Contains(HostWarningFragment, StringComparison.Ordinal))
                    await DispatchAsync(window, () => { Show(window, message); return 0; }).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Compatibility feedback only; never interfere with the cancel.
            }
        });
    }

    private static string GraphicLabel(int mode) => mode switch
    {
        GamingBoxProtocol.GraphicHybrid => "混合输出",
        GamingBoxProtocol.GraphicDiscrete => "独显直连",
        _ => "当前模式"
    };

    private static void Show(object window, string message)
    {
        MethodInfo? show = window.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(method =>
            {
                if (method.Name != "Show" || method.ReturnType != typeof(void)) return false;
                ParameterInfo[] parameters = method.GetParameters();
                return parameters.Length == 2 &&
                    parameters[0].ParameterType == typeof(string) &&
                    parameters[1].ParameterType.IsEnum;
            });
        if (show != null)
        {
            object severity = Enum.Parse(show.GetParameters()[1].ParameterType, "Informational");
            show.Invoke(window, [message, severity]);
            return;
        }

        // Older host without the helper method: use the named InfoBar directly.
        object? notice = window.GetType().GetField("Notice", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(window);
        if (notice == null) return;
        notice.GetType().GetProperty("Message")?.SetValue(notice, message);
        PropertyInfo? severityProperty = notice.GetType().GetProperty("Severity");
        if (severityProperty?.PropertyType.IsEnum == true)
            severityProperty.SetValue(notice, Enum.Parse(severityProperty.PropertyType, "Informational"));
        notice.GetType().GetProperty("IsOpen")?.SetValue(notice, true);
    }

    private static string? ReadNotice(object window)
    {
        object? notice = window.GetType().GetField("Notice", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(window);
        return notice?.GetType().GetProperty("Message")?.GetValue(notice) as string;
    }

    private static async Task<T?> DispatchAsync<T>(object window, Func<T> work)
    {
        object? dispatcher = window.GetType().GetProperty("DispatcherQueue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(window);
        if (dispatcher == null) return default;
        MethodInfo? enqueue = dispatcher.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .FirstOrDefault(method => method.Name == "TryEnqueue" && method.GetParameters() is [{ ParameterType.Name: "DispatcherQueueHandler" }]);
        if (enqueue == null) return default;

        var call = new UiCall<T>(work);
        Delegate handler = Delegate.CreateDelegate(enqueue.GetParameters()[0].ParameterType, call, typeof(UiCall<T>).GetMethod(nameof(UiCall<T>.Run), BindingFlags.Instance | BindingFlags.Public)!);
        if (enqueue.Invoke(dispatcher, [handler]) is not true) return default;
        try
        {
            return await call.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            GC.KeepAlive(handler);
            GC.KeepAlive(call);
        }
    }

    private sealed class UiCall<T>
    {
        private readonly Func<T> work;

        internal UiCall(Func<T> work) => this.work = work;

        internal TaskCompletionSource<T?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Run()
        {
            try
            {
                Completion.TrySetResult(work());
            }
            catch (Exception error)
            {
                Completion.TrySetException(error);
            }
        }
    }
}

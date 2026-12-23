using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace HyperFluent.XiaomiGamingBox;

/// <summary>
/// Confirmation for the reboot-required MUX write. HyperFluent's public
/// hardware-plugin interface has no confirmation hook, so the plugin first
/// borrows the running host's own Fluent ContentDialog (the same path used by
/// its other "Confirm" dialogs). If that host bridge is unavailable, it falls
/// back to a fail-closed native Yes/No message box. Only an explicit positive
/// result proceeds to the write.
/// </summary>
internal static class GamingBoxConfirmation
{
    private const string DialogTitle = "切换显卡模式";
    private const string DialogAction = "继续并重启";
    private const uint MbYesNo = 0x00000004;
    private const uint MbIconWarning = 0x00000030;
    private const uint MbDefButton2 = 0x00000100;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopmost = 0x00040000;
    private const int IdYes = 6;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    internal static string BuildDialogText(int current, int target)
    {
        return
            $"即将切换到「{GraphicLabel(target)}」，并立即重启电脑。\n\n" +
            $"当前模式：{GraphicLabel(current)}\n目标模式：{GraphicLabel(target)}\n\n" +
            "此操作由显卡固件/EC 触发重启，未保存的内容可能丢失。";
    }

    /// <summary>MessageBox fallback has generic Yes/No buttons, so spell them out.</summary>
    internal static string BuildNativeText(int current, int target)
    {
        return BuildDialogText(current, target) +
            "\n选择「是」将继续并重启；选择「否」取消，不会修改显卡模式。";
    }

    internal static Task<bool> ConfirmGraphicModeAsync(int current, int target) =>
        ConfirmGraphicModeAsync(current, target, CancellationToken.None);

    internal static async Task<bool> ConfirmGraphicModeAsync(int current, int target, CancellationToken cancellationToken)
    {
        if (current is not (GamingBoxProtocol.GraphicHybrid or GamingBoxProtocol.GraphicDiscrete) ||
            target is not (GamingBoxProtocol.GraphicHybrid or GamingBoxProtocol.GraphicDiscrete) ||
            current == target)
            return false;

        string dialogText = BuildDialogText(current, target);
        bool? hostResult = await TryShowHostDialogAsync(DialogTitle, dialogText, DialogAction, cancellationToken).ConfigureAwait(false);
        if (hostResult.HasValue) return hostResult.Value;
        return await Task.Run(() => ConfirmNative(current, target), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Uses the running HyperFluent window's existing Confirm dialog through
    /// reflection so the MUX prompt inherits its Fluent theme, typography,
    /// button layout, owner window and default-close behaviour.
    /// Returns null when the host bridge cannot be reached and the caller
    /// should use the native fallback.
    /// </summary>
    private static async Task<bool?> TryShowHostDialogAsync(string title, string text, string action, CancellationToken cancellationToken)
    {
        try
        {
            object? window = FindRunningMainWindow();
            if (window == null) return null;
            MethodInfo? confirm = FindHostConfirm(window.GetType());
            if (confirm == null) return null;
            object? dispatcher = window.GetType().GetProperty("DispatcherQueue", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(window);
            if (dispatcher == null) return null;
            MethodInfo? enqueue = dispatcher.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(method => method.Name == "TryEnqueue" && method.GetParameters() is [{ ParameterType.Name: "DispatcherQueueHandler" }]);
            if (enqueue == null) return null;

            var request = new HostDialogRequest(window, confirm, title, text, action);
            MethodInfo show = typeof(HostDialogRequest).GetMethod(nameof(HostDialogRequest.Show), BindingFlags.Public | BindingFlags.Instance)!;
            Delegate handler = Delegate.CreateDelegate(enqueue.GetParameters()[0].ParameterType, request, show);
            if (enqueue.Invoke(dispatcher, [handler]) is not true) return null;
            try
            {
                return await request.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                GC.KeepAlive(handler);
                GC.KeepAlive(request);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Host bridge unavailable in this build: fall back to the native prompt.
            return null;
        }
    }

    internal static object? FindRunningMainWindow()
    {
        Type? appType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType("HyperFluent.Desktop.App", throwOnError: false))
            .FirstOrDefault(type => type != null);
        object? app = appType?.BaseType?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        if (app == null) return null;

        Type? type = app.GetType();
        while (type != null)
        {
            FieldInfo? field = type.GetField("window", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field?.GetValue(app) is { } window && window.GetType().Name == "MainWindow") return window;
            type = type.BaseType;
        }
        return null;
    }

    private static MethodInfo? FindHostConfirm(Type windowType)
    {
        return windowType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(method =>
            {
                if (method.Name != "Confirm" || method.ReturnType != typeof(Task<bool>)) return false;
                ParameterInfo[] parameters = method.GetParameters();
                return parameters.Length == 4 &&
                    parameters[0].ParameterType == typeof(string) &&
                    parameters[1].ParameterType == typeof(object) &&
                    parameters[2].ParameterType == typeof(string) &&
                    parameters[3].ParameterType.Name == "XamlRoot";
            });
    }

    private static bool ConfirmNative(int current, int target)
    {
        try
        {
            nint owner = OwnerWindow();
            uint flags = MbYesNo | MbIconWarning | MbDefButton2 | MbSetForeground;
            if (owner == 0) flags |= MbTopmost;
            int result = MessageBoxW(owner, BuildNativeText(current, target), DialogTitle, flags);
            return result == IdYes;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            // Fail closed: if a confirmation cannot be shown, never cause a reboot.
            return false;
        }
    }

    private static string GraphicLabel(int mode) => mode switch
    {
        GamingBoxProtocol.GraphicHybrid => "混合输出",
        GamingBoxProtocol.GraphicDiscrete => "独显直连",
        _ => "未知模式"
    };

    private static nint OwnerWindow()
    {
        try
        {
            nint foreground = GetForegroundWindow();
            if (foreground != 0)
            {
                GetWindowThreadProcessId(foreground, out uint processId);
                if (processId == (uint)Environment.ProcessId) return foreground;
            }
            return Process.GetCurrentProcess().MainWindowHandle;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    private sealed class HostDialogRequest
    {
        private readonly object window;
        private readonly MethodInfo confirm;
        private readonly string title;
        private readonly string text;
        private readonly string action;

        internal HostDialogRequest(object window, MethodInfo confirm, string title, string text, string action)
        {
            this.window = window;
            this.confirm = confirm;
            this.title = title;
            this.text = text;
            this.action = action;
        }

        internal TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async void Show()
        {
            try
            {
                if (confirm.Invoke(window, [title, text, action, null]) is not Task<bool> dialog)
                {
                    Completion.TrySetException(new InvalidOperationException("HyperFluent 的确认对话框未返回预期结果。"));
                    return;
                }
                Completion.TrySetResult(await dialog);
            }
            catch (Exception error)
            {
                Completion.TrySetException(error);
            }
        }
    }
}

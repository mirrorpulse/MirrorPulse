using System.Runtime.InteropServices;
using MirrorPulse.Core;

namespace MirrorPulse.App;

internal sealed class NotificationAreaIcon : IDisposable
{
    private const uint CallbackMessage = 0x8001;
    private const uint TaskbarAdd = 0;
    private const uint TaskbarModify = 1;
    private const uint TaskbarDelete = 2;
    private const uint TaskbarSetVersion = 4;
    private const uint IconId = 1;
    private const uint UseMessageIconTip = 0x07;
    private const uint ShowTip = 0x80;
    private const uint SubclassId = 1;
    private const int ContextMenu = 0x7b;
    private const int LeftButtonUp = 0x202;
    private const int RightButtonUp = 0x205;
    private const int IconSelect = 0x400;
    private const int IconKeySelect = 0x401;

    private readonly nint _window;
    private readonly Action _activate;
    private readonly SubclassProcedure _callback;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private bool _subclassed;
    private bool _disposed;
    private string? _reportedRegistration;

    public NotificationAreaIcon(nint window, Action activate)
    {
        _window = window;
        _activate = activate;
        _callback = OnMessage;
        EnsureRegistered();
    }

    public bool IsRegistered { get; private set; }
    public bool IsWindowVisible => IsWindowVisibleNative(_window) && !IsIconic(_window);

    public void RestoreWindow()
    {
        if (IsIconic(_window)) ShowWindow(_window, 9);
    }

    public void EnsureRegistered()
    {
        if (_disposed || IsRegistered) return;
        if (!_subclassed) _subclassed = SetWindowSubclass(_window, _callback, SubclassId, 0);
        if (_subclassed) ApplyIcon(add: true);
        else ReportRegistration("SubclassFailed");
    }

    private NotifyIconData Identity() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Window = _window,
        // MSIX upgrades change the executable path. Shell GUID registrations
        // can retain the old path, so use the live edition window and icon ID.
        Id = IconId,
        Tip = string.Empty,
        Info = string.Empty,
        InfoTitle = string.Empty,
    };

    private void ApplyIcon(bool add)
    {
        // A notification-area icon uses the small icon metrics of the primary taskbar.
        uint dpi = GetDpiForSystem();
        int width = GetSystemMetricsForDpi(49, dpi);
        int height = GetSystemMetricsForDpi(50, dpi);
        nint icon = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"),
            1, width, height, 0x10);
        if (icon == 0)
        {
            ReportRegistration("IconLoadFailed");
            return;
        }
        try
        {
            var data = Identity();
            data.Flags = UseMessageIconTip | (add ? 0u : ShowTip);
            data.Callback = CallbackMessage;
            data.Icon = icon;
            data.Tip = ProductInfo.Name.Length <= 127 ? ProductInfo.Name : ProductInfo.Name[..127];
            IsRegistered = ShellNotifyIcon(add ? TaskbarAdd : TaskbarModify, ref data);
            ReportRegistration(IsRegistered ? "Registered" : add ? "AddFailed" : "ModifyFailed");
            if (add && IsRegistered)
            {
                data.Version = 4;
                if (ShellNotifyIcon(TaskbarSetVersion, ref data))
                {
                    data.Flags |= ShowTip;
                    ShellNotifyIcon(TaskbarModify, ref data);
                }
            }
        }
        finally { DestroyIcon(icon); }
    }

    private void ReportRegistration(string result)
    {
        if (_reportedRegistration == result) return;
        _reportedRegistration = result;
        DesktopStartupDiagnostics.RecordTray(result);
    }

    private nint OnMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == CallbackMessage)
        {
            int code = (int)((nuint)lParam & 0xffff);
            if (code is ContextMenu or LeftButtonUp or RightButtonUp or IconSelect or IconKeySelect)
                _activate();
            return 0;
        }
        if (message == _taskbarCreated && _taskbarCreated != 0)
        {
            // Explorer restart also covers primary display DPI changes. Try updating
            // first because Explorer can broadcast without discarding existing icons.
            IsRegistered = false;
            ApplyIcon(add: false);
            EnsureRegistered();
        }
        if (message == 0x82) Dispose(); // WM_NCDESTROY
        return DefSubclassProc(window, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_subclassed)
        {
            RemoveWindowSubclass(_window, _callback, SubclassId);
            _subclassed = false;
        }
        if (IsRegistered)
        {
            var data = Identity();
            ShellNotifyIcon(TaskbarDelete, ref data);
            IsRegistered = false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForSystem();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    private static extern bool IsWindowVisibleNative(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(nint window, int command);
}

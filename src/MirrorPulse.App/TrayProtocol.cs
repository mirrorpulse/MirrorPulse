namespace MirrorPulse.App;

internal static class TrayProtocol
{
    internal const uint IconId = 1;

    internal static bool OpensWindow(nuint wParam, nint lParam, bool version4)
    {
        // Version 4 carries the icon ID above the event code and coordinates in wParam.
        nuint payload = (nuint)lParam;
        nuint id = version4 ? (payload >> 16) & 0xffff : wParam;
        if (id != IconId) return false;
        const int contextMenu = 0x7b, leftUp = 0x202, rightUp = 0x205, select = 0x400, keySelect = 0x401;
        return (int)(payload & 0xffff) is contextMenu or leftUp or rightUp or select or keySelect;
    }

    internal static void TaskbarCreated(bool disposed, Func<bool, bool> apply)
    {
        // A DPI broadcast can leave the existing icon intact. Add only if modify failed.
        if (!disposed && !apply(false)) apply(true);
    }
}

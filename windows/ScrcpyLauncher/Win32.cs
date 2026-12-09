using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// WinForms は NativeAOT で使えないため、必要な Win32 API だけを直接呼ぶ
internal static unsafe partial class Win32
{
    public const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_SETFONT = 0x0030, WM_COMMAND = 0x0111,
        WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_APP = 0x8000, WM_CTLCOLORSTATIC = 0x0138;
    public const uint WS_OVERLAPPED = 0x0, WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000,
        WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_VSCROLL = 0x00200000, WS_BORDER = 0x00800000, WS_TABSTOP = 0x00010000;
    public const uint WS_EX_CLIENTEDGE = 0x200;
    public const uint LBS_NOTIFY = 0x1, LBS_MULTIPLESEL = 0x8, LBS_NOINTEGRALHEIGHT = 0x100, LBS_HASSTRINGS = 0x40;
    public const uint LB_ADDSTRING = 0x180, LB_RESETCONTENT = 0x184, LB_SETSEL = 0x185, LB_GETSEL = 0x187, LB_GETCOUNT = 0x18B;
    public const uint LBN_SELCHANGE = 1, EN_CHANGE = 0x300, BS_DEFPUSHBUTTON = 0x1, ES_AUTOHSCROLL = 0x80;
    public const uint MF_STRING = 0x0, MF_SEPARATOR = 0x800, MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_POPUP = 0x10, MF_RADIOCHECK = 0x200;
    public const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2;
    public const uint NIM_ADD = 0, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    public const int CW_USEDEFAULT = unchecked((int)0x80000000), SW_SHOW = 5, COLOR_WINDOW = 5;

    [StructLayout(LayoutKind.Sequential)]
    public struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public int x, y, priv; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState, dwStateMask;
        public fixed char szInfo[256];
        public uint uVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [LibraryImport("user32.dll")] public static partial ushort RegisterClassExW(in WNDCLASSEXW wc);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateWindowExW(uint exStyle, string cls, string? title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [LibraryImport("user32.dll")] public static partial nint DefWindowProcW(nint h, uint m, nint w, nint l);
    [LibraryImport("user32.dll")] public static partial int GetMessageW(out MSG m, nint h, uint min, uint max);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsDialogMessageW(nint h, in MSG m);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool TranslateMessage(in MSG m);
    [LibraryImport("user32.dll")] public static partial nint DispatchMessageW(in MSG m);
    [LibraryImport("user32.dll")] public static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostMessageW(nint h, uint m, nint w, nint l);
    [LibraryImport("user32.dll")] public static partial nint SendMessageW(nint h, uint m, nint w, nint l);
    [LibraryImport("user32.dll")] public static partial nint SendMessageTimeoutW(nint h, uint m, nint w, nint l, uint flags, uint timeoutMs, out nint result);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint SendMessageStr(nint h, uint m, nint w, string l);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyWindow(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ShowWindow(nint h, int cmd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EnableWindow(nint h, [MarshalAs(UnmanagedType.Bool)] bool on);
    [LibraryImport("user32.dll")] public static partial nint SetFocus(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetForegroundWindow(nint h);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowTextW(nint h, string s);
    [LibraryImport("user32.dll")] public static partial int GetWindowTextW(nint h, char* buf, int max);
    [LibraryImport("user32.dll")] public static partial int GetWindowTextLengthW(nint h);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] public static partial nint GetDlgItem(nint h, int id);
    [LibraryImport("user32.dll")] public static partial nint GetSysColorBrush(int index);
    [LibraryImport("user32.dll")] public static partial nint LoadIconW(nint inst, nint id);
    [LibraryImport("user32.dll")] public static partial nint LoadCursorW(nint inst, nint id);
    [LibraryImport("user32.dll")] public static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AppendMenuW(nint m, uint flags, nint id, string? text);
    [LibraryImport("user32.dll")] public static partial int TrackPopupMenu(nint m, uint flags, int x, int y, int r, nint h, nint rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyMenu(nint m);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out POINT p);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial uint RegisterWindowMessageW(string s);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial nint FindWindowW(string cls, string? title);
    [LibraryImport("user32.dll")] public static partial uint GetDpiForSystem();
    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool Shell_NotifyIconW(uint msg, in NOTIFYICONDATAW d);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial nint ExtractIconW(nint inst, string file, uint index);
    [LibraryImport("kernel32.dll")] public static partial nint GetModuleHandleW(nint name);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFontW(int h, int w, int esc, int ori, int weight, uint italic, uint under, uint strike, uint charset, uint outp, uint clip, uint quality, uint pitch, string face);

    public static nint HInstance => GetModuleHandleW(0);

    public static string GetText(nint h)
    {
        var buf = stackalloc char[512];
        int n = GetWindowTextW(h, buf, 512);
        return new string(buf, 0, n);
    }

    public static void RegisterClass(string name, delegate* unmanaged<nint, uint, nint, nint, nint> proc)
    {
        fixed (char* p = name)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = proc, hInstance = HInstance,
                hCursor = LoadCursorW(0, 32512), hbrBackground = COLOR_WINDOW + 1, lpszClassName = p,
                hIcon = AppIcon, hIconSm = AppIcon,
            };
            RegisterClassExW(wc);
        }
    }

    static nint _icon;
    /// scrcpy.exe のアイコンを借りる（無ければ標準アイコン）
    public static nint AppIcon
    {
        get
        {
            if (_icon != 0) return _icon;
            var cfg = Config.Load();
            if (File.Exists(Tools.Scrcpy(cfg))) _icon = ExtractIconW(HInstance, Tools.Scrcpy(cfg), 0);
            if (_icon <= 1) _icon = LoadIconW(0, 32512);
            return _icon;
        }
    }

    static nint _font;
    public static nint UiFont => _font != 0 ? _font
        : _font = CreateFontW(-(int)(15 * GetDpiForSystem() / 96), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Yu Gothic UI");

    public static int Scale(int v) => (int)(v * GetDpiForSystem() / 96);

    public static nint Child(nint parent, string cls, string? text, uint style, int x, int y, int w, int h, int id, uint ex = 0)
    {
        var c = CreateWindowExW(ex, cls, text, WS_CHILD | WS_VISIBLE | style, Scale(x), Scale(y), Scale(w), Scale(h), parent, id, HInstance, 0);
        SendMessageW(c, WM_SETFONT, UiFont, 1);
        return c;
    }

    public static void RunLoop(Func<nint>? dialog = null)
    {
        while (GetMessageW(out var m, 0, 0, 0) > 0)
        {
            var d = dialog?.Invoke() ?? 0;
            if (d != 0 && IsDialogMessageW(d, m)) continue;
            TranslateMessage(m);
            DispatchMessageW(m);
        }
    }
}

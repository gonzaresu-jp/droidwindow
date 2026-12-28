using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// WinForms は NativeAOT で使えないため、必要な Win32 API だけを直接呼ぶ
internal static unsafe partial class Win32
{
    public const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_SETFONT = 0x0030, WM_COMMAND = 0x0111,
        WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_APP = 0x8000, WM_CTLCOLORSTATIC = 0x0138;
    public const uint WS_OVERLAPPED = 0x0, WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000,
        WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_VSCROLL = 0x00200000, WS_BORDER = 0x00800000, WS_TABSTOP = 0x00010000, WS_CLIPCHILDREN = 0x02000000;
    public const uint WS_EX_CLIENTEDGE = 0x200, WS_EX_CONTROLPARENT = 0x10000;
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

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BROWSEINFOW
    {
        public nint hwndOwner, pidlRoot;
        public char* pszDisplayName, lpszTitle;
        public uint ulFlags;
        public delegate* unmanaged<nint, uint, nint, nint, int> lpfn;
        public nint lParam;
        public int iImage;
    }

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
    [LibraryImport("user32.dll")] public static partial nuint SetTimer(nint h, nuint id, uint ms, nint proc);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool KillTimer(nint h, nuint id);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindowVisible(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindow(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsChild(nint parent, nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsIconic(nint h);
    [LibraryImport("user32.dll")] public static partial nint GetAncestor(nint h, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EnableWindow(nint h, [MarshalAs(UnmanagedType.Bool)] bool on);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindowEnabled(nint h);
    [LibraryImport("user32.dll")] public static partial nint SetFocus(nint h);
    [LibraryImport("user32.dll")] public static partial nint GetFocus();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AllowSetForegroundWindow(int processId);
    [LibraryImport("user32.dll")] public static partial uint GetWindowThreadProcessId(nint h, out uint processId);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetForegroundWindow(nint h);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowTextW(nint h, string s);
    [LibraryImport("user32.dll")] public static partial int GetWindowTextW(nint h, char* buf, int max);
    [LibraryImport("user32.dll")] public static partial int GetWindowTextLengthW(nint h);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool BringWindowToTop(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool attach);
    [LibraryImport("kernel32.dll")] public static partial uint GetCurrentThreadId();
    [LibraryImport("user32.dll")] public static partial nint GetWindow(nint h, uint cmd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> proc, nint l);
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
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AdjustWindowRectEx(ref RECT r, uint style, [MarshalAs(UnmanagedType.Bool)] bool menu, uint ex);
    [LibraryImport("user32.dll")] public static partial short GetKeyState(int key);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowSubclass(nint h, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RemoveWindowSubclass(nint h, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);
    [LibraryImport("comctl32.dll")] public static partial nint DefSubclassProc(nint h, uint msg, nint w, nint l);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial int SetCurrentProcessExplicitAppUserModelID(string id);
    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool Shell_NotifyIconW(uint msg, in NOTIFYICONDATAW d);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial nint ExtractIconW(nint inst, string file, uint index);
    [LibraryImport("shell32.dll")] public static partial nint SHBrowseForFolderW(ref BROWSEINFOW bi);
    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SHGetPathFromIDListW(nint pidl, char* path);
    [LibraryImport("ole32.dll")] public static partial int CoInitializeEx(nint reserved, uint coInit);
    [LibraryImport("ole32.dll")] public static partial void CoUninitialize();
    [LibraryImport("ole32.dll")] public static partial void CoTaskMemFree(nint pv);
    [LibraryImport("kernel32.dll")] public static partial nint GetModuleHandleW(nint name);
    [LibraryImport("kernel32.dll")] public static partial uint GetACP();
    [LibraryImport("kernel32.dll")]
    public static partial int WideCharToMultiByte(uint cp, uint flags, char* wide, int wideLen, byte* mb, int mbLen, nint defChar, int* usedDefault);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFontW(int h, int w, int esc, int ori, int weight, uint italic, uint under, uint strike, uint charset, uint outp, uint clip, uint quality, uint pitch, string face);

    public static nint HInstance => GetModuleHandleW(0);

    /// 文字（サロゲートペアなら 2 文字）が、システムの ANSI コードページ（日本語版なら 932）で表せるか。
    /// ACP が UTF-8（65001）なら、すべて表せる
    public static bool InAnsiCodePage(ReadOnlySpan<char> s)
    {
        const uint CP_ACP = 0, WC_NO_BEST_FIT_CHARS = 0x400;
        if (s.IsEmpty || GetACP() == 65001) return true;
        int used = 0;
        byte* buf = stackalloc byte[16];
        fixed (char* p = s)
            return WideCharToMultiByte(CP_ACP, WC_NO_BEST_FIT_CHARS, p, s.Length, buf, 16, 0, &used) > 0 && used == 0;
    }

    public static string GetText(nint h)
    {
        var buf = stackalloc char[512];
        int n = GetWindowTextW(h, buf, 512);
        return new string(buf, 0, n);
    }

    /// フォルダーを選ぶダイアログを開く（キャンセルなら null）。initial がフォルダーなら、そこを選んだ状態で開く
    public static string? PickFolder(nint owner, string title, string initial)
    {
        const uint BIF_RETURNONLYFSDIRS = 0x1, BIF_EDITBOX = 0x10, BIF_NEWDIALOGSTYLE = 0x40;
        int hr = CoInitializeEx(0, 2 /* COINIT_APARTMENTTHREADED */);
        try
        {
            var display = stackalloc char[260];
            fixed (char* t = title)
            fixed (char* init = initial)
            {
                var bi = new BROWSEINFOW
                {
                    hwndOwner = owner, pszDisplayName = display, lpszTitle = t,
                    ulFlags = BIF_RETURNONLYFSDIRS | BIF_EDITBOX | BIF_NEWDIALOGSTYLE,
                    lpfn = &BrowseProc, lParam = (nint)init,
                };
                nint pidl = SHBrowseForFolderW(ref bi);
                if (pidl == 0) return null;
                try
                {
                    var path = stackalloc char[260];
                    return SHGetPathFromIDListW(pidl, path) ? new string(path) : null;
                }
                finally { CoTaskMemFree(pidl); }
            }
        }
        finally { if (hr >= 0) CoUninitialize(); }
    }

    [UnmanagedCallersOnly]
    static int BrowseProc(nint h, uint msg, nint w, nint l)
    {
        if (msg == 1 /* BFFM_INITIALIZED */) SendMessageW(h, 0x467 /* BFFM_SETSELECTIONW */, 1, l);
        return 0;
    }

    public static void RegisterClass(string name, delegate* unmanaged<nint, uint, nint, nint, nint> proc)
    {
        fixed (char* p = name)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = proc, hInstance = HInstance,
                hCursor = LoadCursorW(0, 32512), hbrBackground = Theme.Brush(Theme.Bg), lpszClassName = p,
                hIcon = AppIcon, hIconSm = SmallIcon,
            };
            RegisterClassExW(wc);
        }
    }

    static nint _icon, _small;
    [LibraryImport("user32.dll")] public static partial nint LoadImageW(nint inst, nint name, uint type, int cx, int cy, uint flags);
    [LibraryImport("user32.dll")] public static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyIcon(nint icon);

    /// トレイ・タイトルバー用の小さいアイコン（SM_CXSMICON。ico の 16/20/24px の画像を使い、縮小でぼやけないように）
    public static nint SmallIcon
    {
        get
        {
            if (_small != 0) return _small;
            _small = LoadImageW(HInstance, 32512, 1 /* IMAGE_ICON */, GetSystemMetrics(49 /* SM_CXSMICON */), GetSystemMetrics(50 /* SM_CYSMICON */), 0);
            if (_small == 0) _small = AppIcon;
            return _small;
        }
    }
    /// exe に埋め込んだ DroidWindow のアイコン（app.ico）。トレイ・ウィンドウ・ショートカットで使う（取れなければ標準アイコン）
    public static nint AppIcon
    {
        get
        {
            if (_icon != 0) return _icon;
            _icon = LoadIconW(HInstance, 32512); // ApplicationIcon は IDI_APPLICATION（32512）の番号で埋め込まれる
            if (_icon == 0 && Environment.ProcessPath is { } exe) _icon = ExtractIconW(HInstance, exe, 0);
            if (_icon <= 1) _icon = LoadIconW(0, 32512);
            return _icon;
        }
    }

    public static nint UiFont => Theme.Body;

    public static int Scale(int v) => (int)(v * GetDpiForSystem() / 96);

    public static nint Child(nint parent, string cls, string? text, uint style, int x, int y, int w, int h, int id, uint ex = 0)
    {
        // ダークテーマに合わせる（ボタンは自前で描く・入力欄は角の丸い枠の内側に置く。Theme.cs）
        var kind = Theme.Classify(cls, ref style, ref ex);
        var outer = Theme.Rc.Of(x, y, w, h);
        var r = Theme.Inner(kind, outer);
        var c = CreateWindowExW(ex, cls, text, WS_CHILD | WS_VISIBLE | style, r.L, r.T, r.W, r.H, parent, id, HInstance, 0);
        SendMessageW(c, WM_SETFONT, UiFont, 1);
        Theme.Attach(parent, c, kind, outer);
        return c;
    }

    /// メイン画面の中に置く子パネル（各画面の中身）。WS_EX_CONTROLPARENT で、Tab キーがパネルの中のコントロールにも移るようにする
    public static nint Panel(nint parent, string cls, int x, int y, int w, int h) =>
        CreateWindowExW(WS_EX_CONTROLPARENT, cls, null, WS_CHILD | WS_CLIPCHILDREN, Scale(x), Scale(y), Scale(w), Scale(h), parent, 0, HInstance, 0);

    /// [UnmanagedCallersOnly] のウィンドウプロシージャの中身を呼ぶ。例外が外へ漏れると NativeAOT ではプロセスごと即座に終わるので、
    /// ここで受け止める。ボタンなどの操作（WM_COMMAND）・自前のメッセージ（WM_APP 以降）なら理由を出す。
    /// 描画などでは出さない（出すとまた描画が来て、ダイアログが続けて出るため）。続きは Windows の既定の処理に任せる
    public static nint Guard(nint h, uint msg, nint w, nint l, delegate*<nint, uint, nint, nint, nint> proc)
    {
        try { return proc(h, msg, w, l); }
        catch (Exception e)
        {
            try { Diag.Note($"ui error (0x{msg:X}): {e.GetType().Name}: {e.Message}"); } catch { }
            if (msg == WM_COMMAND || msg >= WM_APP)
            {
                try { Tools.Error(h, e.Message, diag: false); } catch { }
                return 0;
            }
            try { return DefWindowProcW(h, msg, w, l); } catch { return 0; }
        }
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

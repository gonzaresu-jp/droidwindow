using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 画面のダークテーマ（サイト・アイコンと同じ配色）。色・フォント・自前で描くコントロール（ボタン・スイッチ・左のタブ・カード）をここにまとめる。
/// 標準コントロールは Win32.Child で作るときに自動でこのテーマに合わせる（ボタンは自前で描く、入力欄は角の丸い枠に入れる）。
/// 各パネルのウィンドウプロシージャは、最初に Theme.Handle を呼ぶ（色・描画・スイッチの切り替えを処理する）
internal static unsafe partial class Theme
{
    // ---- 色（0xRRGGBB で書く。GDI の COLORREF へは C() で直す） ----
    public const int Bg = 0x141416, Surface = 0x1C1D20, Raised = 0x26272B, Border = 0x2C2D31, BorderStrong = 0x3A3B40,
        Text = 0xECECEE, Muted = 0xA0A3A8, Faint = 0x6B6E74,
        Green = 0x3DDA81, GreenHover = 0x5BE395, GreenPressed = 0x2FB86A, OnGreen = 0x0E1A14,
        Blue = 0x7AA7FF, Navy = 0x10172A, Danger = 0xE5484D;

    public static uint C(int rgb) => (uint)(((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF));

    static readonly Dictionary<int, nint> _brushes = new(), _pens = new();
    public static nint Brush(int rgb) => _brushes.TryGetValue(rgb, out var b) ? b : _brushes[rgb] = CreateSolidBrush(C(rgb));
    static nint Pen(int rgb, int width = 1)
    {
        int key = rgb ^ (width << 24);
        return _pens.TryGetValue(key, out var p) ? p : _pens[key] = CreatePen(0, width, C(rgb));
    }

    // ---- フォント ----
    static nint _body, _title, _brand;
    static string Face => L.Current switch
    {
        L.Lang.Ja => "Yu Gothic UI",
        L.Lang.Zh => "Microsoft YaHei UI",
        _ => File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "SegUIVar.ttf")) ? "Segoe UI Variable Text" : "Segoe UI",
    };
    static nint Font(int px, int weight) => CreateFontW(-Scale(px), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0, Face);
    /// 本文（約 10pt）
    public static nint Body => _body != 0 ? _body : _body = Font(14, 400);
    /// 見出し（約 13pt・やや太字）
    public static nint TitleFont => _title != 0 ? _title : _title = Font(17, 600);
    static nint Brand => _brand != 0 ? _brand : _brand = Font(18, 700);

    // ---- コントロールの種類（Win32.Child で作るときに決める） ----
    public enum Kind { None, Button, Primary, Toggle, Field, MultiField, ListField, Combo }

    record Deco(int Type, Rc R, nint Ctl, Func<int>? Color); // Type: 0 = カード、1 = 入力欄の枠、2 = 丸（状態の点）
    static readonly Dictionary<nint, List<Deco>> _decos = new();
    static readonly Dictionary<nint, bool> _checked = new();
    static readonly HashSet<nint> _lists = new(), _primary = new(), _tiles = new(), _muted = new(), _status = new();
    static nint _hot;

    /// Win32.Child から。作る前に、種類を決めてスタイルを直す（ボタンは自前で描く、入力欄の枠は外して自前で描く）
    public static Kind Classify(string cls, ref uint style, ref uint ex)
    {
        const uint BS_TYPEMASK = 0xF, BS_OWNERDRAW = 0xB;
        bool framed = (style & WS_BORDER) != 0 || (ex & WS_EX_CLIENTEDGE) != 0;
        switch (cls.ToUpperInvariant())
        {
            case "BUTTON":
                uint t = style & BS_TYPEMASK;
                if (t is not (0 or 1 or 3)) return Kind.None;
                style = (style & ~BS_TYPEMASK) | BS_OWNERDRAW;
                return t == 3 ? Kind.Toggle : t == 1 ? Kind.Primary : Kind.Button;
            case "EDIT":
                if (!framed) return Kind.None;
                style &= ~WS_BORDER; ex &= ~WS_EX_CLIENTEDGE;
                return (style & 0x4 /* ES_MULTILINE */) != 0 ? Kind.MultiField : Kind.Field;
            case "LISTBOX":
                if (!framed) return Kind.None;
                style = (style & ~WS_BORDER) | 0x10 /* LBS_OWNERDRAWFIXED */ | LBS_HASSTRINGS; ex &= ~WS_EX_CLIENTEDGE;
                return Kind.ListField;
            case "COMBOBOX":
                return Kind.Combo;
        }
        return Kind.None;
    }

    /// 入力欄は枠（outer）の内側に置く
    public static Rc Inner(Kind k, Rc o) => k switch
    {
        Kind.Field => new Rc(o.L + Scale(10), o.T + (o.H - Scale(20)) / 2, o.R - Scale(10), o.T + (o.H - Scale(20)) / 2 + Scale(20)),
        Kind.MultiField => new Rc(o.L + Scale(10), o.T + Scale(7), o.R - Scale(3), o.B - Scale(4)),
        Kind.ListField => new Rc(o.L + Scale(4), o.T + Scale(5), o.R - Scale(3), o.B - Scale(5)),
        _ => o,
    };

    /// Win32.Child から。作ったあとで、テーマ（スクロールバー）・描画の準備をする
    public static void Attach(nint parent, nint c, Kind k, Rc outer)
    {
        // 消えたウィンドウのハンドルが使い回されたときに、前の部品の扱い（薄い文字・状態の色・一覧）を引き継がないように。
        // もう無いウィンドウの分も、ここで片付ける
        _muted.Remove(c); _status.Remove(c); _lists.Remove(c);
        Forget(x => !IsWindow(x));
        switch (k)
        {
            case Kind.Button or Kind.Primary or Kind.Toggle:
                if (k == Kind.Primary) _primary.Add(c);
                if (k == Kind.Toggle) _checked[c] = false;
                SetWindowSubclass(c, &ButtonProc, 1, 0);
                break;
            case Kind.Field or Kind.MultiField or Kind.ListField:
                SetWindowTheme(c, "DarkMode_Explorer", null);
                Add(parent, new Deco(1, outer, c, null));
                if (k == Kind.ListField) { _lists.Add(c); SendMessageW(c, 0x1A0 /* LB_SETITEMHEIGHT */, 0, Scale(30)); }
                break;
            case Kind.Combo:
                SetWindowTheme(c, "DarkMode_CFD", null);
                break;
            default:
                break;
        }
    }

    static void Forget(Predicate<nint> gone)
    {
        _muted.RemoveWhere(gone);
        _status.RemoveWhere(gone);
        _lists.RemoveWhere(gone);
    }

    /// 角の丸いカード（中の文字の背景もカードの色になる）。座標は Child と同じ（96 dpi のとき）
    public static void Card(nint parent, int x, int y, int w, int h) => Add(parent, new Deco(0, Rc.Of(x, y, w, h), 0, null));
    /// 状態を表す丸（色は描くたびに color() で決める）
    public static void Dot(nint parent, int x, int y, int size, Func<int> color) => Add(parent, new Deco(2, Rc.Of(x, y, size, size), 0, color));
    static void Add(nint parent, Deco d)
    {
        if (!_decos.TryGetValue(parent, out var list)) _decos[parent] = list = new();
        list.Add(d);
    }

    /// 文字を見出しにする
    public static nint Title(nint h) { SendMessageW(h, WM_SETFONT, TitleFont, 1); return h; }
    /// 文字を補足の色（薄い灰色）にする
    public static nint Dim(nint h) { _muted.Add(h); return h; }
    /// 「✓ …」は緑、「→ …」は青、それ以外は薄い灰色で出す（はじめにの各手順の状態）
    public static nint StatusText(nint h) { _status.Add(h); return h; }
    /// ホームのアプリのボタン（タイル）
    public static nint Tile(nint h, string? icon = null)
    {
        _tiles.Add(h);
        if (icon != null) _tileIcons[h] = icon; else _tileIcons.Remove(h);
        return h;
    }
    static readonly Dictionary<nint, string> _tileIcons = new();

    /// DWM でウィンドウを隠す・戻す（隠している間も描画はできる）
    public static void Cloak(nint h, bool on)
    {
        int v = on ? 1 : 0;
        DwmSetWindowAttribute(h, 13 /* DWMWA_CLOAK */, &v, 4);
    }

    /// ウィンドウと子をいますぐ描く
    public static void PaintNow(nint h) => RedrawWindow(h, 0, 0, 0x1 | 0x4 | 0x80 | 0x100 /* RDW_INVALIDATE|RDW_ERASE|RDW_ALLCHILDREN|RDW_UPDATENOW */);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RedrawWindow(nint h, nint rect, nint rgn, uint flags);

    /// 一番上のウィンドウのタイトルバーを暗くする
    public static void Window(nint h)
    {
        int on = 1;
        DwmSetWindowAttribute(h, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, &on, 4);
        uint caption = C(Bg), text = C(Text);
        DwmSetWindowAttribute(h, 35 /* DWMWA_CAPTION_COLOR（Windows 11） */, &caption, 4);
        DwmSetWindowAttribute(h, 36 /* DWMWA_TEXT_COLOR */, &text, 4);
    }

    /// 起動時に 1 回。右クリックのメニュー（トレイ）を暗くする。
    /// uxtheme の番号だけで公開されている関数（135 = SetPreferredAppMode、136 = FlushMenuThemes）。無い・違う版の Windows なら何もしない
    public static void Init()
    {
        try
        {
            if (Environment.OSVersion.Version.Build < 18362) return; // 1903 より前は 135 の意味が違う
            var ux = LoadLibraryW("uxtheme.dll");
            if (ux == 0) return;
            var setMode = (delegate* unmanaged<int, int>)GetProcAddress(ux, 135);
            var flush = (delegate* unmanaged<void>)GetProcAddress(ux, 136);
            if (setMode != null) setMode(2 /* ForceDark */);
            if (flush != null) flush();
        }
        catch { }
    }

    /// パネル・ウィンドウのプロシージャの最初に呼ぶ。処理したら true（result を返す）
    public static bool Handle(nint h, uint msg, nint w, nint l, out nint result)
    {
        result = 0;
        switch (msg)
        {
            case 0x0133 /* WM_CTLCOLOREDIT */ or 0x0134 /* WM_CTLCOLORLISTBOX */:
                SetTextColor(w, C(Text)); SetBkColor(w, C(Surface));
                result = Brush(Surface);
                return true;
            case WM_CTLCOLORSTATIC:
            {
                int bg = OnSurface(h, l) ? Surface : Bg;
                int fg = Text;
                if (_muted.Contains(l)) fg = Muted;
                else if (_status.Contains(l))
                {
                    var s = GetText(l);
                    fg = s.StartsWith('✓') ? Green : s.StartsWith('→') ? Blue : Muted;
                }
                if (!IsWindowEnabled(l)) fg = Faint;
                SetTextColor(w, C(fg)); SetBkColor(w, C(bg));
                result = Brush(bg);
                return true;
            }
            case 0x0135 /* WM_CTLCOLORBTN */:
                result = Brush(OnSurface(h, l) ? Surface : Bg);
                return true;
            case 0x002B /* WM_DRAWITEM */:
                var d = (DRAWITEMSTRUCT*)l;
                if (d->CtlType == 4 /* ODT_BUTTON */) DrawButton(d);
                else if (d->CtlType == 2 /* ODT_LISTBOX */) DrawNavItem(d);
                else return false;
                result = 1;
                return true;
            // WM_PAINT はここで処理して true を返す。ウィンドウ側で自前の描画をするなら、Handle より前で処理すること（MainWindow の PaintSidebar のように）
            case 0x000F /* WM_PAINT */:
                var hdc = BeginPaint(h, out var ps);
                Paint(h, hdc);
                EndPaint(h, ps);
                return true;
            case WM_COMMAND:
                int code = (int)((w >> 16) & 0xFFFF);
                if (l != 0 && code == 0 /* BN_CLICKED */ && _checked.TryGetValue(l, out var on))
                {
                    _checked[l] = !on;
                    InvalidateRect(l, 0, 0);
                }
                // 入力欄のフォーカスが変わったら枠の色（青）を描き直す
                else if (l != 0 && code is 0x100 or 0x200 /* EN_SETFOCUS/KILLFOCUS */ or 4 or 5 /* LBN_SETFOCUS/KILLFOCUS */
                         && _decos.TryGetValue(h, out var list) && list.FirstOrDefault(x => x.Ctl == l) is { } f)
                {
                    Invalidate(h, f.R);
                }
                return false;
            case WM_DESTROY:
                _decos.Remove(h);
                // この窓の中の文字・一覧の扱いも忘れる（子はこのあとで消える。画面を開き直すたびに増え続けないように）。
                // ボタンは自分が消えるとき（ButtonProc の WM_NCDESTROY）に外す
                Forget(x => x == h || IsChild(h, x));
                return false;
        }
        return false;
    }

    static Rc ChildRect(nint parent, nint ctl)
    {
        GetWindowRect(ctl, out var r);
        MapWindowPoints(0, parent, (nint)(&r), 2);
        return r;
    }

    static void Invalidate(nint h, Rc r) => InvalidateRect(h, (nint)(&r), 0);

    /// カード・入力欄の枠の中にあるか（中にあれば背景はカードの色）
    static bool OnSurface(nint parent, nint ctl)
    {
        if (!_decos.TryGetValue(parent, out var list)) return false;
        var r = ChildRect(parent, ctl);
        return list.Any(d => d.Type != 2 && r.L >= d.R.L && r.T >= d.R.T && r.R <= d.R.R && r.B <= d.R.B);
    }

    static void Paint(nint h, nint hdc)
    {
        if (!_decos.TryGetValue(h, out var list)) return;
        var focus = GetFocus();
        foreach (var d in list)
        {
            if (d.Type == 2) { Ellipse(hdc, d.R, d.Color!()); continue; }
            int border = d.Type == 1 && d.Ctl == focus && focus != 0 ? Blue : Border;
            Round(hdc, d.R, Scale(d.Type == 0 ? 10 : 6), Surface, border);
        }
    }

    // ---- 描画の部品 ----
    // 角丸と丸は GDI+ でアンチエイリアスをかけて描く（GDI の RoundRect / Ellipse は縁がギザギザになる）。
    // GDI+ が使えないときだけ GDI で描く
    public static void Round(nint hdc, Rc r, int radius, int fill, int border, int width = 1)
    {
        if (Gp.RoundRect(hdc, r, radius, fill, border, width)) return;
        var oldP = SelectObject(hdc, Pen(border, width));
        var oldB = SelectObject(hdc, fill < 0 ? GetStockObject(5 /* NULL_BRUSH */) : Brush(fill));
        RoundRect(hdc, r.L, r.T, r.R, r.B, radius * 2, radius * 2);
        SelectObject(hdc, oldP); SelectObject(hdc, oldB);
    }

    static void Ellipse(nint hdc, Rc r, int color)
    {
        if (Gp.Ellipse(hdc, r, color)) return;
        var oldP = SelectObject(hdc, Pen(color));
        var oldB = SelectObject(hdc, Brush(color));
        EllipseGdi(hdc, r.L, r.T, r.R, r.B);
        SelectObject(hdc, oldP); SelectObject(hdc, oldB);
    }

    public static void Fill(nint hdc, Rc r, int color) => FillRect(hdc, &r, Brush(color));

    public static void Write(nint hdc, string s, Rc r, int color, uint fmt, nint font = 0)
    {
        var old = SelectObject(hdc, font != 0 ? font : Body);
        SetBkMode(hdc, 1 /* TRANSPARENT */);
        SetTextColor(hdc, C(color));
        fixed (char* p = s) DrawTextW(hdc, p, s.Length, &r, fmt);
        SelectObject(hdc, old);
    }

    const uint DT_CENTER = 1, DT_VCENTER = 4, DT_SINGLELINE = 0x20, DT_END_ELLIPSIS = 0x8000, DT_HIDEPREFIX = 0x100000, DT_NOPREFIX = 0x800;
    const uint ODS_SELECTED = 1, ODS_DISABLED = 4, ODS_FOCUS = 0x10, ODS_NOFOCUSRECT = 0x200;

    static void DrawButton(DRAWITEMSTRUCT* d)
    {
        var hdc = d->hDC;
        var r = d->rcItem;
        var h = d->hwndItem;
        bool pressed = (d->itemState & ODS_SELECTED) != 0, disabled = (d->itemState & ODS_DISABLED) != 0,
            focus = (d->itemState & ODS_FOCUS) != 0 && (d->itemState & ODS_NOFOCUSRECT) == 0, hot = h == _hot && !disabled;
        var parent = GetParent(h);
        Fill(hdc, r, OnSurface(parent, h) ? Surface : Bg);
        var text = GetText(h);

        if (_checked.TryGetValue(h, out var on))
        {
            // スイッチ（左に丸いつまみの付いたトラック、右に文字）
            int tw = Scale(36), th = Scale(20);
            var track = new Rc(r.L + Scale(2), r.T + (r.H - th) / 2, r.L + Scale(2) + tw, r.T + (r.H - th) / 2 + th);
            if (focus) Round(hdc, new Rc(track.L - Scale(3), track.T - Scale(3), track.R + Scale(3), track.B + Scale(3)), th / 2 + Scale(3), -1, Blue, Scale(2) > 1 ? 2 : 1);
            int trackFill = disabled ? Raised : on ? (hot ? GreenHover : Green) : hot ? BorderStrong : Raised;
            Round(hdc, track, th / 2, trackFill, on && !disabled ? trackFill : BorderStrong);
            int k = th - Scale(8);
            int kx = on ? track.R - Scale(4) - k : track.L + Scale(4);
            Ellipse(hdc, new Rc(kx, track.T + Scale(4), kx + k, track.T + Scale(4) + k), disabled ? Faint : on ? OnGreen : Muted);
            Write(hdc, text, new Rc(track.R + Scale(12), r.T, r.R, r.B), disabled ? Faint : Text, DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_HIDEPREFIX);
            return;
        }

        int radius = Scale(6);
        if (_tiles.Contains(h))
        {
            int fill = pressed ? Border : hot ? BorderStrong : Raised;
            Round(hdc, r, Scale(8), fill, hot ? BorderStrong : Border);
            // 頭文字の丸
            int s = r.H - Scale(16);
            var circle = new Rc(r.L + Scale(8), r.T + Scale(8), r.L + Scale(8) + s, r.T + Scale(8) + s);
            // スマホから取ったアプリのアイコンがあればそれを、無ければ頭文字の丸を出す
            if (!(_tileIcons.TryGetValue(h, out var icon) && Gp.Image(hdc, icon, circle)))
            {
                Ellipse(hdc, circle, 0x1E3A2B);
                var name = text.Replace("&&", "&");
                Write(hdc, name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?", circle, Green, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX, TitleFont);
            }
            Write(hdc, text, new Rc(circle.R + Scale(8), r.T, r.R - Scale(8), r.B), Text, DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_HIDEPREFIX);
        }
        else if (_primary.Contains(h))
        {
            int fill = disabled ? Raised : pressed ? GreenPressed : hot ? GreenHover : Green;
            Round(hdc, r, radius, fill, fill);
            Write(hdc, text, r, disabled ? Faint : OnGreen, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_HIDEPREFIX, TitleFontSmall);
        }
        else
        {
            int fill = disabled ? Surface : pressed ? Border : hot ? BorderStrong : Raised;
            Round(hdc, r, radius, fill, disabled ? Border : hot ? 0x4A4B50 : BorderStrong);
            Write(hdc, text, r, disabled ? Faint : Text, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_HIDEPREFIX);
        }
        if (focus) Round(hdc, r, radius, -1, Blue, Scale(2) > 1 ? 2 : 1);
    }

    static nint _btnFont;
    /// 主なボタンの文字（本文と同じ大きさで少し太く）
    static nint TitleFontSmall => _btnFont != 0 ? _btnFont : _btnFont = Font(14, 600);

    /// 左のタブ（オーナードローのリストボックス）
    static void DrawNavItem(DRAWITEMSTRUCT* d)
    {
        var hdc = d->hDC;
        var r = d->rcItem;
        Fill(hdc, r, Surface);
        if ((int)d->itemID < 0) return;
        bool nav = !_lists.Contains(d->hwndItem);
        // 項目はスマホから届くアプリ名で長さが決まっていないので、長さを先に聞いてから受け取る
        int len = (int)SendMessageW(d->hwndItem, 0x18A /* LB_GETTEXTLEN */, (nint)d->itemID, 0);
        var text = "";
        if (len > 0)
        {
            var arr = new char[len + 1];
            fixed (char* buf = arr)
            {
                int n = (int)SendMessageW(d->hwndItem, 0x189 /* LB_GETTEXT */, (nint)d->itemID, (nint)buf);
                if (n > 0) text = new string(buf, 0, Math.Min(n, len));
            }
        }
        bool sel = (d->itemState & ODS_SELECTED) != 0;
        bool focus = (d->itemState & ODS_FOCUS) != 0 && (d->itemState & ODS_NOFOCUSRECT) == 0;
        var pill = nav ? new Rc(r.L + Scale(8), r.T + Scale(2), r.R - Scale(8), r.B - Scale(2)) : new Rc(r.L + Scale(2), r.T + Scale(1), r.R - Scale(2), r.B - Scale(1));
        if (sel && !nav)
        {
            // 選んでいる行は、背景より明るい色と左の緑の線で示す（Raised だけだと背景との差が小さく、ほとんど見えない）
            Round(hdc, pill, Scale(5), BorderStrong, BorderStrong);
            Fill(hdc, new Rc(pill.L, pill.T + Scale(4), pill.L + Scale(3), pill.B - Scale(4)), Green);
            Write(hdc, text, new Rc(pill.L + Scale(8), pill.T, pill.R - Scale(4), pill.B), Text, DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
            return;
        }
        if (!nav)
        {
            Write(hdc, text, new Rc(pill.L + Scale(8), pill.T, pill.R - Scale(4), pill.B), Text, DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
            return;
        }
        if (sel)
        {
            Round(hdc, pill, Scale(6), Raised, Raised);
            Round(hdc, new Rc(pill.L + Scale(6), pill.T + Scale(9), pill.L + Scale(9), pill.B - Scale(9)), Scale(2), Green, Green);
        }
        if (focus) Round(hdc, pill, Scale(6), -1, Blue);
        Write(hdc, text, new Rc(pill.L + Scale(18), pill.T, pill.R - Scale(4), pill.B), sel ? Text : Muted,
            DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX, sel ? TitleFontSmall : Body);
    }

    /// 自前で描くボタンの下請け: マウスが乗ったときの表示・チェック状態（BM_GETCHECK/BM_SETCHECK）・既定のボタンの扱い
    [UnmanagedCallersOnly]
    static nint ButtonProc(nint h, uint msg, nint w, nint l, nuint id, nuint data)
    {
        switch (msg)
        {
            case 0x0200 /* WM_MOUSEMOVE */:
                if (_hot != h)
                {
                    var old = _hot;
                    _hot = h;
                    if (old != 0) InvalidateRect(old, 0, 0);
                    InvalidateRect(h, 0, 0);
                    var t = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = 2 /* TME_LEAVE */, hwndTrack = h };
                    TrackMouseEvent(ref t);
                }
                break;
            case 0x02A3 /* WM_MOUSELEAVE */:
                if (_hot == h) { _hot = 0; InvalidateRect(h, 0, 0); }
                break;
            case 0x0203 /* WM_LBUTTONDBLCLK */:
                // ホームのアプリのタイルは、ダブルクリックで 2 回起動しない（1 回目のクリックだけで起動する）。
                // それ以外の自前で描くボタンは、すばやく 2 回押すと 2 回目がダブルクリック（BN_DOUBLECLICKED）になり、押したことにならないので、
                // 2 回目もふつうの押下として扱う（トグルが 2 回切り替わる・ボタンが 2 回押される）
                if (_tiles.Contains(h)) return 0;
                return DefSubclassProc(h, 0x0201 /* WM_LBUTTONDOWN */, w, l);
            case 0x00F0 /* BM_GETCHECK */:
                if (_checked.TryGetValue(h, out var c)) return c ? 1 : 0;
                break;
            case 0x00F1 /* BM_SETCHECK */:
                if (_checked.ContainsKey(h)) { _checked[h] = w == 1; InvalidateRect(h, 0, 0); return 0; }
                break;
            case 0x00F4 /* BM_SETSTYLE */:
                // ダイアログの処理が「既定のボタン」の見た目に変えようとすると、自前の描画（BS_OWNERDRAW）が外れるので受け付けない
                InvalidateRect(h, 0, 0);
                return 0;
            case 0x0087 /* WM_GETDLGCODE */:
                // 押しボタンとして扱わせる（フォーカスがあるときの Enter でそのボタンを押す。以前と同じ）
                if (!_checked.ContainsKey(h)) return 0x2000 /* DLGC_BUTTON */ | 0x20 /* DLGC_UNDEFPUSHBUTTON */;
                break;
            case 0x0082 /* WM_NCDESTROY */:
                _checked.Remove(h); _primary.Remove(h); _tiles.Remove(h); _tileIcons.Remove(h);
                if (_hot == h) _hot = 0;
                RemoveWindowSubclass(h, &ButtonProc, 1);
                break;
        }
        return DefSubclassProc(h, msg, w, l);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rc
    {
        public int L, T, R, B;
        public Rc(int l, int t, int r, int b) { L = l; T = t; R = r; B = b; }
        public readonly int W => R - L;
        public readonly int H => B - T;
        public static Rc Of(int x, int y, int w, int h) => new(Scale(x), Scale(y), Scale(x) + Scale(w), Scale(y) + Scale(h));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DRAWITEMSTRUCT { public uint CtlType, CtlID, itemID, itemAction, itemState; public nint hwndItem, hDC; public Rc rcItem; public nuint itemData; }
    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT { public nint hdc; public int fErase; public Rc rcPaint; public int fRestore, fIncUpdate; public fixed byte rgb[32]; }
    [StructLayout(LayoutKind.Sequential)]
    struct TRACKMOUSEEVENT { public uint cbSize, dwFlags; public nint hwndTrack; public uint dwHoverTime; }

    [LibraryImport("gdi32.dll")] private static partial nint CreateSolidBrush(uint c);
    [LibraryImport("gdi32.dll")] private static partial nint CreatePen(int style, int width, uint c);
    [LibraryImport("gdi32.dll")] public static partial nint SelectObject(nint hdc, nint obj);
    [LibraryImport("gdi32.dll")] private static partial nint GetStockObject(int i);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RoundRect(nint hdc, int l, int t, int r, int b, int w, int h);
    [LibraryImport("gdi32.dll", EntryPoint = "Ellipse")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EllipseGdi(nint hdc, int l, int t, int r, int b);
    [LibraryImport("gdi32.dll")] private static partial uint SetTextColor(nint hdc, uint c);
    [LibraryImport("gdi32.dll")] private static partial uint SetBkColor(nint hdc, uint c);
    [LibraryImport("gdi32.dll")] private static partial int SetBkMode(nint hdc, int mode);
    [LibraryImport("user32.dll")] private static partial int DrawTextW(nint hdc, char* s, int n, Rc* r, uint fmt);
    [LibraryImport("user32.dll")] private static partial int FillRect(nint hdc, Rc* r, nint brush);
    [LibraryImport("user32.dll")] public static partial nint BeginPaint(nint h, out PAINTSTRUCT ps);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EndPaint(nint h, in PAINTSTRUCT ps);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool InvalidateRect(nint h, nint r, int erase);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint h, out Rc r);
    [LibraryImport("user32.dll")] private static partial int MapWindowPoints(nint from, nint to, nint pts, uint n);
    [LibraryImport("user32.dll")] private static partial nint GetParent(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DrawIconEx(nint hdc, int x, int y, nint icon, int w, int h, uint step, nint brush, uint flags);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint h, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(nint h, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);
    [LibraryImport("comctl32.dll")] private static partial nint DefSubclassProc(nint h, uint msg, nint w, nint l);
    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int SetWindowTheme(nint h, string app, string? idList);
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint h, uint attr, void* value, uint size);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadLibraryW(string name);
    [LibraryImport("kernel32.dll")] private static partial nint GetProcAddress(nint mod, nint ordinal);
}

/// GDI+ のフラット API（gdiplus.dll）で、アンチエイリアスをかけた角丸と丸を描く。色は Theme の色と同じ 0xRRGGBB で受け取る
internal static unsafe partial class Gp
{
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInput { public uint Version; public nint Callback; public int NoThread; public int NoCodecs; }

    static nint _token;
    static volatile int _state; // 0 = 未初期化、1 = 使える、-1 = 使えない
    static readonly object _startGate = new();

    /// 画面のスレッド（描画）と通知のスレッド（IconFromPng）から同時に初めて呼ばれても、GdiplusStartup は 1 回だけ
    static bool Ready()
    {
        if (_state != 0) return _state > 0;
        lock (_startGate)
        {
            if (_state != 0) return _state > 0;
            try
            {
                var input = new StartupInput { Version = 1 };
                _state = GdiplusStartup(out _token, ref input, 0) == 0 ? 1 : -1;
            }
            catch { _state = -1; }
            return _state > 0;
        }
    }

    static uint Argb(int rgb) => 0xFF000000u | ((uint)rgb & 0xFFFFFF);

    static nint Begin(nint hdc)
    {
        if (!Ready() || GdipCreateFromHDC(hdc, out var g) != 0) return 0;
        GdipSetSmoothingMode(g, 4 /* AntiAlias */);
        GdipSetPixelOffsetMode(g, 4 /* Half */);
        return g;
    }

    public static bool RoundRect(nint hdc, Theme.Rc r, int radius, int fill, int border, int width)
    {
        var g = Begin(hdc);
        if (g == 0) return false;
        try
        {
            // GDI の矩形は右下を含まないので、幅と高さは R-L / B-T。線は内側に半分ずつ寄せる
            float inset = fill < 0 || border != fill ? width / 2f : 0;
            float x = r.L + inset, y = r.T + inset, w = r.R - r.L - inset * 2, h = r.B - r.T - inset * 2;
            float d = Math.Min(radius * 2f, Math.Min(w, h));
            if (GdipCreatePath(0, out var path) != 0) return false;
            try
            {
                if (d <= 0) GdipAddPathRectangle(path, x, y, w, h);
                else
                {
                    GdipAddPathArc(path, x, y, d, d, 180, 90);
                    GdipAddPathArc(path, x + w - d, y, d, d, 270, 90);
                    GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0, 90);
                    GdipAddPathArc(path, x, y + h - d, d, d, 90, 90);
                    GdipClosePathFigure(path);
                }
                if (fill >= 0 && GdipCreateSolidFill(Argb(fill), out var brush) == 0)
                {
                    GdipFillPath(g, brush, path);
                    GdipDeleteBrush(brush);
                }
                if ((fill < 0 || border != fill) && GdipCreatePen1(Argb(border), width, 2 /* UnitPixel */, out var pen) == 0)
                {
                    GdipDrawPath(g, pen, path);
                    GdipDeletePen(pen);
                }
            }
            finally { GdipDeletePath(path); }
            return true;
        }
        finally { GdipDeleteGraphics(g); }
    }

    static readonly Dictionary<string, (DateTime Stamp, nint Image)> _images = new();
    const int MaxImages = 48;

    /// PNG を読み、高品質に縮小して描く。読めなければ false。
    /// 読んだ画像はメモリ上のビットマップに写してから元を閉じる（ファイルを開いたままにすると、アイコンを取り直すときに書き込めない）。
    /// ファイルが新しくなったら読み直す。読めなかったものは覚えない（あとでファイルができたら出す）
    public static bool Image(nint hdc, string path, Theme.Rc r)
    {
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(path); } catch { return false; }
        if (!_images.TryGetValue(path, out var e) || e.Stamp != stamp)
        {
            if (e.Image != 0) GdipDisposeImage(e.Image);
            _images.Remove(path);
            // 選んだアプリを入れ替えていくと、もう出さないアイコンが残り続けるので、多くなったら一度全部捨てる（出ているものは次の描画で読み直す）
            if (_images.Count >= MaxImages)
            {
                foreach (var (_, old) in _images) GdipDisposeImage(old.Image);
                _images.Clear();
            }
            var copy = LoadCopy(path);
            if (copy == 0) return false;
            _images[path] = e = (stamp, copy);
        }
        var img = e.Image;
        var g = Begin(hdc);
        if (g == 0) return false;
        try
        {
            GdipSetInterpolationMode(g, 7 /* HighQualityBicubic */);
            return GdipDrawImageRect(g, img, r.L, r.T, r.R - r.L, r.B - r.T) == 0;
        }
        finally { GdipDeleteGraphics(g); }
    }

    /// PNG を size×size のアイコン（HICON）にする。使い終わったら DestroyIcon。読めなければ 0
    public static nint IconFromPng(string path, int size)
    {
        var src = LoadCopy(path); // ファイルは開いたままにしない
        if (src == 0) return 0;
        try
        {
            if (GdipCreateBitmapFromScan0(size, size, 0, 0x0026200A /* PixelFormat32bppARGB */, 0, out var bmp) != 0) return 0;
            try
            {
                if (GdipGetImageGraphicsContext(bmp, out var g) != 0) return 0;
                GdipSetInterpolationMode(g, 7 /* HighQualityBicubic */);
                GdipDrawImageRect(g, src, 0, 0, size, size);
                GdipDeleteGraphics(g);
                return GdipCreateHICONFromBitmap(bmp, out var h) == 0 ? h : 0;
            }
            finally { GdipDisposeImage(bmp); }
        }
        finally { GdipDisposeImage(src); }
    }

    /// ファイルを読み、同じ大きさのメモリ上のビットマップに描き写して返す（元の画像はすぐ閉じる）。失敗したら 0
    static nint LoadCopy(string path)
    {
        if (!Ready() || GdipLoadImageFromFile(path, out var src) != 0) return 0;
        try
        {
            if (GdipGetImageWidth(src, out var w) != 0 || GdipGetImageHeight(src, out var h) != 0 || w == 0 || h == 0) return 0;
            if (GdipCreateBitmapFromScan0((int)w, (int)h, 0, 0x000E200B /* PixelFormat32bppPARGB */, 0, out var bmp) != 0) return 0;
            if (GdipGetImageGraphicsContext(bmp, out var g) != 0) { GdipDisposeImage(bmp); return 0; }
            GdipDrawImageRect(g, src, 0, 0, w, h);
            GdipDeleteGraphics(g);
            return bmp;
        }
        finally { GdipDisposeImage(src); }
    }

    public static bool Ellipse(nint hdc, Theme.Rc r, int color)
    {
        var g = Begin(hdc);
        if (g == 0) return false;
        try
        {
            if (GdipCreateSolidFill(Argb(color), out var brush) != 0) return false;
            GdipFillEllipse(g, brush, r.L, r.T, r.R - r.L, r.B - r.T);
            GdipDeleteBrush(brush);
            return true;
        }
        finally { GdipDeleteGraphics(g); }
    }

    [LibraryImport("gdiplus.dll")] private static partial int GdiplusStartup(out nint token, ref StartupInput input, nint output);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreateFromHDC(nint hdc, out nint g);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeleteGraphics(nint g);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetSmoothingMode(nint g, int mode);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetPixelOffsetMode(nint g, int mode);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreatePath(int fillMode, out nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeletePath(nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipAddPathArc(nint path, float x, float y, float w, float h, float start, float sweep);
    [LibraryImport("gdiplus.dll")] private static partial int GdipAddPathRectangle(nint path, float x, float y, float w, float h);
    [LibraryImport("gdiplus.dll")] private static partial int GdipClosePathFigure(nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreateSolidFill(uint argb, out nint brush);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeleteBrush(nint brush);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreatePen1(uint argb, float width, int unit, out nint pen);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeletePen(nint pen);
    [LibraryImport("gdiplus.dll")] private static partial int GdipFillPath(nint g, nint brush, nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDrawPath(nint g, nint pen, nint path);
    [LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GdipLoadImageFromFile(string file, out nint image);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDisposeImage(nint image);
    [LibraryImport("gdiplus.dll")] private static partial int GdipGetImageWidth(nint image, out uint w);
    [LibraryImport("gdiplus.dll")] private static partial int GdipGetImageHeight(nint image, out uint h);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreateBitmapFromScan0(int w, int h, int stride, int format, nint scan0, out nint bitmap);
    [LibraryImport("gdiplus.dll")] private static partial int GdipGetImageGraphicsContext(nint image, out nint g);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDrawImageRect(nint g, nint image, float x, float y, float w, float h);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetInterpolationMode(nint g, int mode);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreateHICONFromBitmap(nint bitmap, out nint icon);
    [LibraryImport("gdiplus.dll")] private static partial int GdipFillEllipse(nint g, nint brush, float x, float y, float w, float h);
}

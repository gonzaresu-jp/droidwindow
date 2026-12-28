using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// スマホに電話がかかってきて鳴っている間だけ、PC でも知らせる（ヘルパー 0.9.20 以降の CALL。Channel.Call）。
///  - トレイの通知を 1 回出し、鳴っている間は Windows の着信音（C:\Windows\Media\Ring01.wav）を繰り返し鳴らす
///    （設定ファイルの RingOnIncomingCall がオフなら鳴らさず、通知だけ。通知はふつうの通知と同じく Windows の音が 1 回鳴る）
///  - 止めるのは、ヘルパーから終わり（出た・切れた・拒否した）が届いたとき、通知を押したとき、MaxRing が過ぎたとき
///    （終わりが届かなかったとき。スマホとのつながりが切れたなど）のどれか。止めたら、まだ出ている着信の通知も消す
///  - Windows が通知を控えている間（プレゼンテーション中・全画面のゲーム・ロック中など）は音を鳴らさない
///  - 待つのは止める時刻のタイマー 1 つだけ（ポーリングしない）。音は winmm の PlaySound（非同期のループ）で鳴らす
internal static partial class Ringer
{
    /// 終わりが届かなくても止めるまでの時間（電話はふつう 30〜60 秒で留守番電話・不在着信になる）
    static readonly TimeSpan MaxRing = TimeSpan.FromSeconds(60);
    const uint SND_ASYNC = 0x1, SND_NODEFAULT = 0x2, SND_LOOP = 0x8, SND_FILENAME = 0x20000;
    const int QUNS_ACCEPTS_NOTIFICATIONS = 5, QUNS_QUIET_TIME = 6;

    [LibraryImport("winmm.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySoundW(string? sound, nint module, uint flags);
    [LibraryImport("shell32.dll")] private static partial int SHQueryUserNotificationState(out int state);

    static readonly object _gate = new();
    /// 鳴っている着信（スマホ:着信の番号 → 出した通知の印）。同じ着信が 2 回届いても 1 回だけ知らせる
    static readonly Dictionary<string, object> _ringing = new();
    static Timer? _limit;
    static bool _playing;

    /// 着信音が鳴っているか。トレイのメニューに「着信音を止める」を出すのに使う
    public static bool IsRinging { get { lock (_gate) return _playing; } }

    /// 着信が鳴り始めた。key はスマホと着信の番号（終わりを受け取るときに同じものを渡す）
    public static void Ring(string key, bool sound, string title, string text, Action onClick, string? icon)
    {
        var owner = new object();
        bool silent;
        lock (_gate)
        {
            if (!_ringing.TryAdd(key, owner)) return;
            if (sound && !_playing && Accepts() && SoundFile() is { } file && PlaySoundW(file, 0, SND_ASYNC | SND_LOOP | SND_FILENAME | SND_NODEFAULT))
                _playing = true;
            silent = _playing;
            // 止める時刻は、最後に鳴り始めた着信から数える（タイマーは 1 つだけ）
            _limit ??= new Timer(_ => StopAll());
            _limit.Change(MaxRing, Timeout.InfiniteTimeSpan);
        }
        // 着信音を鳴らしているときは、通知の音は重ねない。押したら止めてから電話のアプリを開く
        Tray.Balloon(title, text, () => { StopAll(); onClick(); }, icon, diag: false, silent: silent, owner: owner);
    }

    /// 着信が終わった（出た・切れた・拒否した）。ほかに鳴っている着信が無ければ音を止める
    public static void End(string key)
    {
        object? owner;
        lock (_gate)
        {
            if (!_ringing.Remove(key, out owner)) return;
            if (_ringing.Count == 0) StopSound();
        }
        Tray.ClearBalloon(owner);
    }

    /// 鳴っている着信を全部止める（通知を押したとき・時間切れ）
    public static void StopAll()
    {
        List<object> owners;
        lock (_gate)
        {
            owners = _ringing.Values.ToList();
            _ringing.Clear();
            StopSound();
        }
        foreach (var o in owners) Tray.ClearBalloon(o);
    }

    static void StopSound()
    {
        _limit?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (!_playing) return;
        _playing = false;
        PlaySoundW(null, 0, 0);
    }

    /// Windows が今、通知を出せる状態か（取れなければ出せるとみなす）
    static bool Accepts() =>
        SHQueryUserNotificationState(out var state) != 0 || state is QUNS_ACCEPTS_NOTIFICATIONS or QUNS_QUIET_TIME;

    /// Windows に入っている着信音。無ければ null（通知の音だけにする）
    static string? SoundFile()
    {
        var media = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");
        foreach (var name in new[] { "Ring01.wav", "Windows Ringin.wav" })
        {
            var p = Path.Combine(media, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}

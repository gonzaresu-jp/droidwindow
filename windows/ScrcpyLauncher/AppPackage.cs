using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// MSIX（Microsoft Store 版）として動いているかどうか。パッケージ外なら FamilyName は null
internal static unsafe partial class AppPackage
{
    public static readonly string? FamilyName = Read();

    /// パッケージ自身のデータフォルダー（LocalState）。パッケージ外なら null。
    /// AppData のほかの場所と違って書き込みが仮想化されないので、エクスプローラーやメモ帳からも同じ場所に見える。アプリを消すと一緒に消える
    public static string? LocalState => LocalStateOf(FamilyName);

    internal static string? LocalStateOf(string? familyName) => familyName is null ? null
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", familyName, "LocalState");

    static string? Read()
    {
        int len = 256;
        char* buf = stackalloc char[len];
        return GetCurrentPackageFamilyName(ref len, buf) == 0 ? new string(buf, 0, len - 1) : null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetCurrentPackageFamilyName(ref int length, char* name);
}

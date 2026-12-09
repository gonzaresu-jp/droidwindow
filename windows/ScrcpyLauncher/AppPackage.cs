using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// MSIX（Microsoft Store 版）として動いているかどうか。パッケージ外なら FamilyName は null
internal static unsafe partial class AppPackage
{
    public static readonly string? FamilyName = Read();

    static string? Read()
    {
        int len = 256;
        char* buf = stackalloc char[len];
        return GetCurrentPackageFamilyName(ref len, buf) == 0 ? new string(buf, 0, len - 1) : null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetCurrentPackageFamilyName(ref int length, char* name);
}

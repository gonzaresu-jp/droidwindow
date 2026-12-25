# app_process（adb shell）から直接呼び出すエントリポイントを残す
-keep class jp.yuzuki17.droidwindow.ShellTool {
    public static void main(java.lang.String[]);
}

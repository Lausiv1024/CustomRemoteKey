namespace Phone;

/// <summary>この端末だけに保存する表示設定。PC の操作設定とは独立。</summary>
internal static class DisplaySettings
{
    public static bool ShowDiagnostics
    {
        get => Preferences.Default.Get("display.showDiagnostics", false);
        set => Preferences.Default.Set("display.showDiagnostics", value);
    }
}

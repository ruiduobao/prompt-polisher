using System;
using Microsoft.Win32;

namespace PromptPolisher;

internal static class AutoStart
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StatePath = @"Software\PromptPolisher";
    private const string EntryName = "PromptPolisher";

    public static void InitializeOnce()
    {
        using RegistryKey state = Registry.CurrentUser.CreateSubKey(StatePath);
        if (state.GetValue("StartupInitialized") is not null)
            return;
        SetEnabled(true);
        state.SetValue("StartupInitialized", 1, RegistryValueKind.DWord);
    }

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunPath);
        return key?.GetValue(EntryName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    public static void SetEnabled(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunPath);
        if (enabled)
        {
            string path = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序位置。");
            key.SetValue(EntryName, $"\"{path}\" --background", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(EntryName, false);
        }
    }
}

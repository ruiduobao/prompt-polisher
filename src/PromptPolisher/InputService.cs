using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace PromptPolisher;

internal sealed class InputSnapshot
{
    internal InputSnapshot(string text, InputTarget target)
    {
        Text = text;
        Target = target;
    }

    public string Text { get; }
    internal InputTarget Target { get; }
}

/// <summary>Uses the target application's normal select, copy and paste shortcuts.</summary>
internal static class InputService
{
    private const int CopyTimeoutMs = 2500;
    private const int ModifierTimeoutMs = 15000;
    private const ushort VkControl = 0x11;
    private const ushort VkShift = 0x10;
    private const ushort VkAlt = 0x12;
    private const ushort VkLeftWin = 0x5B;
    private const ushort VkRightWin = 0x5C;
    private const ushort VkQ = 0x51;
    private const ushort VkRight = 0x27;
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 0x0002;
    private static readonly ushort[] Modifiers = { VkControl, VkShift, VkAlt, VkLeftWin, VkRightWin, VkQ };

    public static Task<InputSnapshot> CaptureAsync() => CaptureAsync(IntPtr.Zero);

    internal static async Task<InputSnapshot> CaptureAsync(IntPtr expectedWindow)
    {
        InputTarget target = InputTarget.Capture();
        if (expectedWindow != IntPtr.Zero && target.WindowHandle != expectedWindow)
            throw new InvalidOperationException("焦点窗口不符合预期，已取消操作。");
        await WaitForKeysAsync(target);
        string text = await CopyAllAsync(target);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("没有复制到文字，请先点击有内容的输入框，再按快捷键。");
        return new InputSnapshot(text, target);
    }

    public static async Task ReplaceIfUnchangedAsync(InputSnapshot snapshot, string result)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(result);
        await WaitForKeysAsync(snapshot.Target);
        string current = await CopyAllAsync(snapshot.Target);
        if (!string.Equals(current, snapshot.Text, StringComparison.Ordinal))
            throw new InvalidOperationException("输入框内容发生了变化，已取消替换。请重新按快捷键。");

        if (string.Equals(snapshot.Text, result, StringComparison.Ordinal))
            return;

        await PasteAllAsync(snapshot.Target, result);
        try
        {
            string actual = await CopyAllAsync(snapshot.Target);
            if (!string.Equals(NormalizeNewlines(actual), NormalizeNewlines(result), StringComparison.Ordinal))
                throw new InvalidOperationException("已尝试粘贴，但输入框内容与结果不一致，请检查输入框。");
        }
        catch (InvalidOperationException ex) when (!ex.Message.StartsWith("已尝试粘贴", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("已尝试粘贴，但无法确认结果，请检查输入框。", ex);
        }
    }

    private static string NormalizeNewlines(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    private static async Task WaitForKeysAsync(InputTarget target)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            target.EnsureCurrent();
            bool down = false;
            foreach (ushort key in Modifiers)
                down |= (GetAsyncKeyState(key) & 0x8000) != 0;
            if (!down) return;
            if (timer.ElapsedMilliseconds >= ModifierTimeoutMs)
                throw new InvalidOperationException("请松开 Ctrl、Shift 和 Q 等按键后重新试一次。");
            await Task.Delay(30);
        }
    }

    private static async Task<string> CopyAllAsync(InputTarget target)
    {
        target.EnsureCurrent();
        uint originalSequence = GetClipboardSequenceNumber();
        ClipboardBackup backup = await ClipboardBackup.CaptureAsync();
        if (GetClipboardSequenceNumber() != originalSequence)
            throw new InvalidOperationException("剪贴板内容正在变化，请稍后重试。");
        uint ownedSequence = 0;
        bool changed = false;
        try
        {
            target.EnsureCurrent();
            if (GetClipboardSequenceNumber() != originalSequence)
                throw new InvalidOperationException("剪贴板内容正在变化，请稍后重试。");
            string marker = "PromptPolisher-" + Guid.NewGuid().ToString("N");
            await ClipboardRetryAsync(() => Clipboard.SetText(marker, TextDataFormat.UnicodeText));
            changed = true;
            ownedSequence = GetClipboardSequenceNumber();

            target.EnsureCurrent();
            SendChord(0x41); // Ctrl+A
            await Task.Delay(70);
            target.EnsureCurrent();
            SendChord(0x43); // Ctrl+C

            var timer = Stopwatch.StartNew();
            int copyAttempts = 1;
            while (timer.ElapsedMilliseconds < CopyTimeoutMs)
            {
                target.EnsureCurrent();
                if (copyAttempts < 3 && timer.ElapsedMilliseconds >= copyAttempts * 700)
                {
                    SendChord(0x43); // Retry copy while the original selection is still active.
                    copyAttempts++;
                }
                uint sequence = GetClipboardSequenceNumber();
                string text = await ClipboardRetryAsync(() => Clipboard.ContainsText(TextDataFormat.UnicodeText)
                    ? Clipboard.GetText(TextDataFormat.UnicodeText) : string.Empty);
                uint observedSequence = GetClipboardSequenceNumber();
                if (observedSequence != sequence)
                {
                    await Task.Delay(30);
                    continue;
                }
                if (text.Length > 0 && !string.Equals(text, marker, StringComparison.Ordinal))
                {
                    ownedSequence = observedSequence;
                    target.EnsureCurrent();
                    SendKey(VkRight);
                    return text;
                }
                await Task.Delay(30);
            }
            throw new InvalidOperationException("复制超时，请确认该输入框支持 Ctrl+A 和 Ctrl+C，或检查程序权限。");
        }
        finally
        {
            if (changed && GetClipboardSequenceNumber() == ownedSequence)
            {
                try { await backup.RestoreAsync(); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("未能恢复原剪贴板，请检查剪贴板内容。", ex);
                }
            }
        }
    }

    private static async Task PasteAllAsync(InputTarget target, string result)
    {
        target.EnsureCurrent();
        uint originalSequence = GetClipboardSequenceNumber();
        ClipboardBackup backup = await ClipboardBackup.CaptureAsync();
        if (GetClipboardSequenceNumber() != originalSequence)
            throw new InvalidOperationException("剪贴板内容正在变化，已取消替换。");
        uint ownedSequence = 0;
        bool changed = false;
        bool pasteSent = false;
        try
        {
            target.EnsureCurrent();
            if (GetClipboardSequenceNumber() != originalSequence)
                throw new InvalidOperationException("剪贴板内容正在变化，已取消替换。");
            await ClipboardRetryAsync(() => Clipboard.SetText(result, TextDataFormat.UnicodeText));
            changed = true;
            ownedSequence = GetClipboardSequenceNumber();
            target.EnsureCurrent();
            SendChord(0x41); // Ctrl+A
            await Task.Delay(70);
            target.EnsureCurrent();
            if (GetClipboardSequenceNumber() != ownedSequence)
                throw new InvalidOperationException("剪贴板内容已变化，已取消替换。");
            SendChord(0x56); // Ctrl+V
            pasteSent = true;
            // Give the receiving application time to read the clipboard before restoring it.
            await Task.Delay(500);
        }
        catch (Exception ex) when (pasteSent)
        {
            throw new InvalidOperationException("已尝试粘贴，请检查输入框内容。", ex);
        }
        finally
        {
            if (changed && GetClipboardSequenceNumber() == ownedSequence)
            {
                try { await backup.RestoreAsync(); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("已尝试粘贴，但未能恢复原剪贴板，请检查输入框和剪贴板。", ex);
                }
            }
        }
    }

    private static async Task ClipboardRetryAsync(Action action)
    {
        await ClipboardRetryAsync(() => { action(); return true; });
    }

    private static async Task<T> ClipboardRetryAsync<T>(Func<T> action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (ExternalException) when (attempt < 15) { await Task.Delay(40); }
            catch (ExternalException ex)
            {
                throw new InvalidOperationException("剪贴板正被其他程序占用，请稍后重试。", ex);
            }
        }
    }

    private static void SendChord(ushort key)
    {
        SendKeyboardShortcut(key, VkControl);
    }

    private static void SendKey(ushort key) => Send(new[] { Keyboard(key, false), Keyboard(key, true) });

    private static void SendKeyboardShortcut(ushort key, ushort modifier)
    {
        INPUT[] inputs = { Keyboard(modifier, false), Keyboard(key, false), Keyboard(key, true), Keyboard(modifier, true) };
        Send(inputs);
    }

    private static INPUT Keyboard(ushort key, bool up) => new INPUT
    {
        Type = InputKeyboard,
        Data = new INPUTUNION { Keyboard = new KEYBDINPUT { VirtualKey = 0, Scan = (ushort)MapVirtualKey(key, 0), Flags = 0x0008u | (up ? KeyUp : 0) | (key == VkRight ? 0x0001u : 0) } }
    };

    private static void Send(INPUT[] inputs)
    {
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
            throw new InvalidOperationException("无法向该程序发送快捷键。若目标程序以管理员身份运行，请以相同权限运行本工具。");
    }

    private sealed class ClipboardBackup
    {
        private readonly IDataObject? _contents;
        private ClipboardBackup(IDataObject? contents) => _contents = contents;

        public static Task<ClipboardBackup> CaptureAsync() => ClipboardRetryAsync(() =>
        {
            IDataObject? source = Clipboard.GetDataObject();
            string[] formats = source?.GetFormats(false) ?? Array.Empty<string>();
            if (formats.Length == 0) return new ClipboardBackup(null);

            var saved = new DataObject();
            foreach (string format in formats)
            {
                try
                {
                    object? data = source!.GetData(format, false);
                    if (data is null && (format == DataFormats.Text || format == DataFormats.OemText || format == DataFormats.UnicodeText || format == DataFormats.StringFormat))
                        data = source.GetData(DataFormats.UnicodeText, true);
                    if (data is null) throw new InvalidOperationException();
                    saved.SetData(format, false, CloneClipboardData(data));
                }
                catch (Exception ex) when (ex is not ExternalException)
                {
                    throw new InvalidOperationException("当前剪贴板包含无法完整保留的内容，请先复制普通文字后重试。（格式：" + format + "）", ex);
                }
            }
            return new ClipboardBackup(saved);
        });

        public Task RestoreAsync() => ClipboardRetryAsync(() =>
        {
            if (_contents is null) Clipboard.Clear();
            else Clipboard.SetDataObject(_contents, true);
        });

        private static object CloneClipboardData(object value)
        {
            if (value is string || value.GetType().IsPrimitive) return value;
            if (value is byte[] bytes) return bytes.Clone();
            if (value is string[] strings) return strings.Clone();
            if (value is Bitmap bitmap) return new Bitmap(bitmap);
            if (value is StringCollection collection)
            {
                var copy = new StringCollection();
                foreach (string? item in collection) if (item is not null) copy.Add(item);
                return copy;
            }
            if (value is Stream stream)
            {
                long position = stream.CanSeek ? stream.Position : 0;
                if (stream.CanSeek) stream.Position = 0;
                var copy = new MemoryStream();
                stream.CopyTo(copy);
                if (stream.CanSeek) stream.Position = position;
                copy.Position = 0;
                return copy;
            }
            throw new InvalidOperationException("Unsupported clipboard format.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint Type; public INPUTUNION Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public MOUSEINPUT Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort VirtualKey, Scan; public uint Flags, Time; public UIntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int X, Y; public uint MouseData, Flags, Time; public UIntPtr ExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}

/// <summary>Records the foreground window and available focus identity without requiring IsKeyboardFocusable.</summary>
internal sealed class InputTarget
{
    private readonly IntPtr _foreground;
    private readonly IntPtr _focus;
    private readonly string _runtimeId;
    private readonly int _elementProcessId;

    private InputTarget(IntPtr foreground, IntPtr focus, string runtimeId, int elementProcessId)
    {
        _foreground = foreground;
        _focus = focus;
        _runtimeId = runtimeId;
        _elementProcessId = elementProcessId;
    }

    internal IntPtr WindowHandle => _foreground;

    public static InputTarget Capture()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) throw new InvalidOperationException("找不到当前窗口，请先点击需要润色的输入框。");
        IntPtr focus = GetFocusWindow(foreground);
        AutomationElement? element;
        try { element = AutomationElement.FocusedElement; }
        catch (Exception ex) { throw new InvalidOperationException("无法识别当前焦点，请重新点击输入框后重试。", ex); }
        if (element is null) throw new InvalidOperationException("找不到当前焦点，请先点击需要润色的输入框。");

        AutomationElement.AutomationElementInformation info;
        try { info = element.Current; }
        catch (Exception ex) { throw new InvalidOperationException("无法识别当前焦点，请重新点击输入框后重试。", ex); }
        string focusClass = GetClass(focus);
        if (info.IsPassword || focusClass.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0 || IsNativePassword(focus, focusClass))
            throw new InvalidOperationException("检测到密码输入框，不会读取或替换其中的内容。");

        ControlType type = info.ControlType;
        if (type == ControlType.Button || type == ControlType.Menu || type == ControlType.MenuItem ||
            type == ControlType.CheckBox || type == ControlType.RadioButton || type == ControlType.List ||
            type == ControlType.ListItem || type == ControlType.Tree || type == ControlType.TreeItem ||
            type == ControlType.ToolBar || type == ControlType.Tab || type == ControlType.TabItem)
            throw new InvalidOperationException("请先点击需要润色的文本输入框，再按快捷键。");

        if ((type == ControlType.Edit || type == ControlType.Document) &&
            element.TryGetCurrentPattern(ValuePattern.Pattern, out object? value) && value is ValuePattern pattern && pattern.Current.IsReadOnly)
            throw new InvalidOperationException("当前文字区域是只读的，请选择可编辑的输入框。");
        if (type == ControlType.Document && element.TryGetCurrentPattern(TextPattern.Pattern, out object? textValue) &&
            textValue is TextPattern textPattern &&
            textPattern.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is bool readOnly && readOnly)
            throw new InvalidOperationException("当前文字区域是只读的，请选择可编辑的输入框。");
        if (IsNativeReadOnly(focus, focusClass))
            throw new InvalidOperationException("当前输入框是只读的，请选择可编辑的输入框。");

        string windowClass = GetClass(foreground);
        bool shell = windowClass is "Progman" or "WorkerW" or "Shell_TrayWnd" or "CabinetWClass" or "ExploreWClass";
        if (shell && type != ControlType.Edit && !IsNativeEdit(focusClass))
            throw new InvalidOperationException("请先点击需要润色的文本输入框，再按快捷键。");

        return new InputTarget(foreground, focus, RuntimeId(element), info.ProcessId);
    }

    public bool IsCurrent()
    {
        try { EnsureCurrent(); return true; }
        catch { return false; }
    }

    public void EnsureCurrent()
    {
        if (GetForegroundWindow() != _foreground || (_focus != IntPtr.Zero && GetFocusWindow(_foreground) != _focus))
            throw new InvalidOperationException("焦点窗口或输入框已改变，已取消替换。");
        if (_runtimeId.Length == 0) return;
        try
        {
            AutomationElement? current = AutomationElement.FocusedElement;
            if (current is null || current.Current.IsPassword || current.Current.ProcessId != _elementProcessId ||
                !string.Equals(RuntimeId(current), _runtimeId, StringComparison.Ordinal))
                throw new InvalidOperationException("焦点输入框已改变，已取消替换。");
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception ex) { throw new InvalidOperationException("无法确认输入框焦点，已取消替换。", ex); }
    }

    private static string RuntimeId(AutomationElement element)
    {
        try { int[]? id = element.GetRuntimeId(); return id is null ? string.Empty : string.Join(",", id); }
        catch { return string.Empty; }
    }

    private static IntPtr GetFocusWindow(IntPtr window)
    {
        uint thread = GetWindowThreadProcessId(window, out _);
        var info = new GUITHREADINFO { Size = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : IntPtr.Zero;
    }

    private static string GetClass(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return string.Empty;
        var text = new StringBuilder(256);
        return GetClassName(handle, text, text.Capacity) > 0 ? text.ToString() : string.Empty;
    }

    private static bool IsNativeEdit(string name) => name.Equals("Edit", StringComparison.OrdinalIgnoreCase) || name.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
    private static bool IsNativePassword(IntPtr handle, string name) => IsNativeEdit(name) && (GetWindowLong(handle, -16).ToInt64() & 0x20) != 0;
    private static bool IsNativeReadOnly(IntPtr handle, string name) => IsNativeEdit(name) && (GetWindowLong(handle, -16).ToInt64() & 0x800) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public RECT CaretRect;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(IntPtr window, StringBuilder className, int maxCount);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLong(IntPtr window, int index);
}

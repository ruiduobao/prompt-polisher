using System;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Forms;

namespace PromptPolisher;

/// <summary>
/// 一次抓取的输入框状态。仅 <see cref="Text"/> 是业务数据；其余成员都是用于安全复核的身份信息，
/// 不包含也不记录任何正文内容。<see cref="ToString"/> 同样不会输出正文。
/// </summary>
/// <remarks>
/// 该类型不可变。AI 处理期间用户可能继续输入，因此替换前必须用本对象逐项复核焦点窗口、控件身份和全文。
/// </remarks>
internal sealed class InputSnapshot
{
    private readonly InputService.ElementIdentity _identity;

    internal InputSnapshot(string text, InputService.ElementIdentity identity, InputService.ReadMode readMode)
    {
        Text = text ?? string.Empty;
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        ReadMode = readMode;
        TextLength = Text.Length;
        TextFingerprint = ComputeFingerprint(Text);
    }

    /// <summary>抓取到的输入框全文（含 Unicode 字符和原始换行符）。</summary>
    public string Text { get; }

    /// <summary>全文字符数，用于快速判断文本是否发生变化。</summary>
    public int TextLength { get; }

    /// <summary>抓取时输入框所在进程的 ID。</summary>
    public int ProcessId => _identity.ProcessId;

    /// <summary>抓取时输入框所在顶层窗口的句柄。</summary>
    public IntPtr WindowHandle => _identity.WindowHandle;

    /// <summary>抓取时顶层窗口的窗口类名。</summary>
    public string WindowClassName => _identity.WindowClassName;

    /// <summary>抓取时焦点控件自身的窗口类名（可能为空）。</summary>
    public string ControlClassName => _identity.ClassName;

    /// <summary>抓取时焦点控件的 UIA AutomationId（可能为空）。</summary>
    public string AutomationId => _identity.AutomationId;

    /// <summary>抓取时焦点控件的 UIA FrameworkId（可能为空）。</summary>
    public string FrameworkId => _identity.FrameworkId;

    /// <summary>抓取时焦点控件的 UIA 控件类型名称，例如 ControlType.Edit。</summary>
    public string ControlTypeName => _identity.ControlTypeName;

    internal InputService.ElementIdentity Identity => _identity;

    internal InputService.ReadMode ReadMode { get; }

    internal string TextFingerprint { get; }

    internal static string ComputeFingerprint(string text)
    {
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
        var builder = new StringBuilder(hash.Length * 2);
        foreach (byte value in hash)
        {
            builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    /// <summary>只返回诊断用的身份摘要，绝不返回正文。</summary>
    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        "InputSnapshot(pid={0}, hwnd=0x{1:X}, windowClass={2}, control={3}, length={4})",
        ProcessId,
        WindowHandle.ToInt64(),
        WindowClassName,
        ControlTypeName,
        TextLength);
}

/// <summary>
/// 当前键盘焦点输入框的安全抓取与替换服务。
/// </summary>
/// <remarks>
/// <para>组件职责：抓取当前焦点处的可编辑文本框全文；在 AI/外部处理完成后，仅当焦点窗口、控件身份和全文与原快照完全一致时，
/// 才把处理结果写回同一个控件。适用于 Win32/WinForms/WPF 普通编辑框、浏览器 textarea/input[type=text]，
/// 以及多数暴露 UIA ValuePattern 或 TextPattern 的 contenteditable 区域。</para>
/// <para>读取与写入优先使用 UIA 的 <see cref="ValuePattern"/>（读 <see cref="ValuePattern.Current"/>、写 <see cref="ValuePattern.SetValue"/>），
/// 不依赖剪贴板和键盘。只有控件没有 ValuePattern 时，才尝试 TextPattern 的整篇替换；再不行才走剪贴板 + 合成 Ctrl+A/Ctrl+V，
/// 且剪贴板无法完整保留时明确拒绝，绝不破坏用户数据。</para>
/// <para>密码框、只读框、非焦点控件、无法确认可编辑性的控件一律拒绝，且不读取/输出任何正文。
/// 所有可预期的失败都抛出面向用户的 <see cref="InvalidOperationException"/>，消息中不含正文。</para>
/// <para>可测试性：所有失败路径都可以在真实 WinForms/WPF 输入框上通过注入焦点来验证；
/// 内部辅助类型 <c>ElementIdentity</c>、<c>ReadMode</c> 与纯函数 <c>ComputeFingerprint</c> 可被程序集内部测试复用。
/// 本类型不依赖任何模型/Api，也不写文件、不写日志。</para>
/// </remarks>
internal static class InputService
{
    private const int MaxWindowWalkDepth = 32;
    private const int ModifierWaitMilliseconds = 3000;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private static readonly int[] ModifierKeys = { VkShift, VkControl, VkMenu, VkLWin, VkRWin };

    /// <summary>
    /// 抓取当前键盘焦点处的可编辑输入框全文，并记录足以复核的焦点/窗口身份。
    /// </summary>
    /// <returns>不可变的 <see cref="InputSnapshot"/>，其 <see cref="InputSnapshot.Text"/> 为全文。</returns>
    /// <exception cref="InvalidOperationException">
    /// 当前没有焦点、焦点不是可编辑文本框、是密码框/只读框、无法访问 UIA 接口，或无法确定所在窗口时抛出。
    /// </exception>
    public static InputSnapshot Capture()
    {
        AutomationElement focused = GetFocusedElement();
        return CaptureFrom(focused);
    }

    /// <summary>
    /// 仅当当前焦点窗口、控件身份与全文仍与 <paramref name="snapshot"/> 完全一致时，把 <paramref name="result"/> 写回原输入框。
    /// </summary>
    /// <param name="snapshot">先前由 <see cref="Capture"/> 得到的快照。</param>
    /// <param name="result">要写回的全文，可为任意 Unicode 文本和换行。</param>
    /// <exception cref="InvalidOperationException">
    /// 快照/结果为空、焦点或窗口变化、文本变化、控件变成只读/密码框、写入失败或剪贴板不能被完整保留时抛出。
    /// 抛出时不会继续写入；若写入已经发生但复核不通过，消息会明确提示需要人工检查。
    /// </exception>
    public static void ReplaceIfUnchanged(InputSnapshot snapshot, string result)
    {
        if (snapshot is null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        VerifyUnchanged(snapshot, out AutomationElement focused, out ValuePattern? valuePattern, out TextPattern? textPattern);

        if (string.Equals(snapshot.Text, result, StringComparison.Ordinal))
        {
            return;
        }

        if (snapshot.ReadMode == ReadMode.ValuePattern && valuePattern is not null)
        {
            try
            {
                valuePattern.SetValue(result);
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                throw Fail("写入输入框失败，原文本可能未被替换。请检查目标输入框后重试。", ex);
            }
        }
        else if (snapshot.ReadMode == ReadMode.TextPattern && textPattern is not null)
        {
            // UIA 客户端没有公开的“整篇替换文本”方法；选中全文后走受控的剪贴板粘贴。
            WaitForModifiersReleased();
            VerifyUnchanged(snapshot, out _, out _, out _);
            RunOnStaThread(() =>
            {
                ReplaceViaClipboard(snapshot, result);
                return true;
            });
        }
        else
        {
            // VerifyUnchanged 已保证模式与快照一致；此分支仅作防御。
            throw Fail("当前输入框不支持安全写入，已取消替换。");
        }

        // 写后复核：重新取焦点与全文，避免写入过程中的窗口切换或文本再次变化被忽略。
        string after = ReadCurrentText(focused, snapshot.ReadMode);
        if (!string.Equals(after, result, StringComparison.Ordinal))
        {
            throw Fail("写入后复核发现输入框内容与目标文本不一致，请人工检查该输入框。");
        }
    }

    /// <summary>供内部/测试使用的抓取入口，便于在明确焦点元素上验证逻辑。</summary>
    internal static InputSnapshot CaptureFrom(AutomationElement element)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        EnsureEditable(element, out ValuePattern? valuePattern, out TextPattern? textPattern);
        ReadMode mode = valuePattern is not null ? ReadMode.ValuePattern : ReadMode.TextPattern;
        string text = ReadText(valuePattern, textPattern, mode);
        ElementIdentity identity = ElementIdentity.Capture(element);
        return new InputSnapshot(text, identity, mode);
    }

    /// <summary>重新确认焦点身份与全文仍与快照一致；内部与测试均可复用。</summary>
    internal static void VerifyUnchanged(
        InputSnapshot snapshot,
        out AutomationElement focused,
        out ValuePattern? valuePattern,
        out TextPattern? textPattern)
    {
        focused = GetFocusedElement();
        EnsureEditable(focused, out valuePattern, out textPattern);

        if (snapshot.ReadMode == ReadMode.ValuePattern && valuePattern is null)
        {
            throw Fail("输入框的文本接口已变化，已取消替换。");
        }

        if (snapshot.ReadMode == ReadMode.TextPattern && textPattern is null)
        {
            throw Fail("输入框的文本接口已变化，已取消替换。");
        }

        ElementIdentity identity = ElementIdentity.Capture(focused);
        if (!identity.Matches(snapshot.Identity))
        {
            throw Fail("焦点窗口或输入框已改变，已取消替换。请重新聚焦原输入框后重试。");
        }

        string text = ReadText(valuePattern, textPattern, snapshot.ReadMode);
        if (text.Length != snapshot.TextLength
            || !string.Equals(InputSnapshot.ComputeFingerprint(text), snapshot.TextFingerprint, StringComparison.Ordinal)
            || !string.Equals(text, snapshot.Text, StringComparison.Ordinal))
        {
            throw Fail("输入框内容在抓取后发生了变化，已取消替换，原文本未被覆盖。");
        }
    }

    private static AutomationElement GetFocusedElement()
    {
        try
        {
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                throw Fail("当前没有键盘焦点输入框，请先点击要处理的输入框。");
            }

            return focused;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail("无法定位当前焦点控件，请重新点击目标输入框后重试。", ex);
        }
    }

    private static string ReadCurrentText(AutomationElement element, ReadMode mode)
    {
        EnsureEditable(element, out ValuePattern? valuePattern, out TextPattern? textPattern);
        return ReadText(valuePattern, textPattern, mode);
    }

    private static void EnsureEditable(
        AutomationElement element,
        out ValuePattern? valuePattern,
        out TextPattern? textPattern)
    {
        AutomationElement.AutomationElementInformation info;
        try
        {
            info = element.Current;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail("无法读取焦点控件的状态，请重新聚焦目标输入框。", ex);
        }

        if (!info.HasKeyboardFocus)
        {
            throw Fail("当前焦点已离开原输入框，已取消操作。");
        }

        if (!info.IsEnabled || !info.IsKeyboardFocusable)
        {
            throw Fail("当前焦点控件不可编辑，请选择普通文本输入框。");
        }

        if (info.IsPassword || IsPasswordClass(info.ClassName))
        {
            throw Fail("检测到密码输入框，出于安全考虑不会读取或替换其内容。");
        }

        if (info.ControlType != ControlType.Edit && info.ControlType != ControlType.Document)
        {
            throw Fail("当前焦点不是可确认的文本输入框，请先点击要润色的文字。");
        }

        valuePattern = TryGetValuePattern(element);
        textPattern = valuePattern is null ? TryGetTextPattern(element) : null;

        if (valuePattern is not null)
        {
            bool readOnly;
            try
            {
                readOnly = valuePattern.Current.IsReadOnly;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw Fail("无法确认输入框是否可编辑，已取消操作。", ex);
            }

            if (readOnly)
            {
                throw Fail("当前输入框为只读，已取消操作。");
            }

            return;
        }

        if (textPattern is not null)
        {
            object? readOnly;
            try
            {
                readOnly = textPattern.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw Fail("无法确认输入框是否可编辑，已取消操作。", ex);
            }

            if (readOnly is not bool isReadOnly || isReadOnly)
            {
                throw Fail("无法确认当前输入框可编辑，或它是只读区域，已取消操作。");
            }

            return;
        }

        throw Fail("当前焦点不是支持文本读写的输入框（例如普通编辑框、浏览器文本框或 contenteditable）。");
    }

    private static ValuePattern? TryGetValuePattern(AutomationElement element)
    {
        try
        {
            return element.TryGetCurrentPattern(ValuePattern.Pattern, out object? pattern) && pattern is ValuePattern value
                ? value
                : null;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail("无法访问输入框的文本读取接口，已取消操作。", ex);
        }
    }

    private static TextPattern? TryGetTextPattern(AutomationElement element)
    {
        try
        {
            return element.TryGetCurrentPattern(TextPattern.Pattern, out object? pattern) && pattern is TextPattern text
                ? text
                : null;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail("无法访问输入框的文本读取接口，已取消操作。", ex);
        }
    }

    private static string ReadText(ValuePattern? valuePattern, TextPattern? textPattern, ReadMode mode)
    {
        try
        {
            if (mode == ReadMode.ValuePattern && valuePattern is not null)
            {
                return valuePattern.Current.Value ?? string.Empty;
            }

            if (mode == ReadMode.TextPattern && textPattern is not null)
            {
                return textPattern.DocumentRange.GetText(-1) ?? string.Empty;
            }
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail("读取输入框全文失败，已取消操作。", ex);
        }

        throw Fail("输入框的文本接口在校验期间发生变化，已取消操作。");
    }

    private static bool IsPasswordClass(string? className)
    {
        return !string.IsNullOrEmpty(className)
            && className.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// 剪贴板方式仅在用户已自然松开所有修饰键后进行；不合成任何用于“清理”按键状态的修饰键抬起事件。
    /// </summary>
    private static void WaitForModifiersReleased()
    {
        long deadline = Environment.TickCount64 + ModifierWaitMilliseconds;
        while (true)
        {
            bool anyDown = false;
            foreach (int key in ModifierKeys)
            {
                if ((GetAsyncKeyState(key) & 0x8000) != 0)
                {
                    anyDown = true;
                    break;
                }
            }

            if (!anyDown)
            {
                return;
            }

            if (Environment.TickCount64 >= deadline)
            {
                throw Fail("检测到 Ctrl、Shift、Alt 或 Win 键仍处于按下状态。请松开按键后重试；为避免误触已取消替换。");
            }

            Thread.Sleep(30);
        }
    }

    private static void ReplaceViaClipboard(InputSnapshot snapshot, string result)
    {
        // 重新确认身份/全文：等待修饰键期间用户可能已经改动内容或切换窗口。
        VerifyUnchanged(snapshot, out _, out _, out _);

        uint originalSequence = GetClipboardSequenceNumber();
        IDataObject? savedClipboard = SaveClipboard(out bool hadClipboard);
        if (GetClipboardSequenceNumber() != originalSequence)
            throw Fail("剪贴板内容正在变化，已取消替换。");
        Exception? pending = null;
        bool clipboardWritten = false;
        uint ourSequence = 0;

        try
        {
            Clipboard.SetText(result, TextDataFormat.UnicodeText);
            clipboardWritten = true;
            ourSequence = GetClipboardSequenceNumber();

            // 每次合成按键前都再次确认焦点仍指向同一个、内容未变的输入框，不向其它窗口盲发。
            VerifyUnchanged(snapshot, out _, out _, out _);
            SendKeys.SendWait("^a");
            VerifyUnchanged(snapshot, out _, out _, out _);
            SendKeys.SendWait("^v");
        }
        catch (Exception ex)
        {
            pending = ex;
        }

        Exception? restoreFailure = null;
        try
        {
            if (clipboardWritten && GetClipboardSequenceNumber() == ourSequence)
                RestoreClipboard(savedClipboard, hadClipboard);
            else if (clipboardWritten)
                restoreFailure = Fail("剪贴板在操作期间被更改，已保留最新的剪贴板内容。");
        }
        catch (Exception ex)
        {
            restoreFailure = ex;
        }

        if (restoreFailure is not null)
        {
            throw Fail("替换已尝试，但未能恢复原剪贴板，请检查输入框和剪贴板。", restoreFailure);
        }

        if (pending is not null)
        {
            ExceptionDispatchInfo.Capture(pending).Throw();
        }
    }

    /// <summary>
    /// 完整快照剪贴板的所有格式；无法读取任一格式时拒绝继续，避免破坏用户剪贴板数据。
    /// </summary>
    private static IDataObject? SaveClipboard(out bool hadClipboard)
    {
        hadClipboard = false;
        IDataObject? source;
        try
        {
            source = Clipboard.GetDataObject();
        }
        catch (Exception ex)
        {
            throw Fail("无法读取当前剪贴板（可能被其它程序占用），已取消替换。", ex);
        }

        string[] formats;
        try
        {
            formats = source?.GetFormats(false) ?? Array.Empty<string>();
        }
        catch (Exception ex)
        {
            throw Fail("无法枚举当前剪贴板的内容格式，已取消替换。", ex);
        }

        if (formats.Length == 0)
        {
            return null;
        }

        var saved = new DataObject();
        foreach (string format in formats)
        {
            object? data;
            try
            {
                data = source!.GetData(format);
            }
            catch (Exception ex)
            {
                throw Fail("剪贴板含有无法完整保存的格式（" + format + "），为避免丢失数据已取消替换。", ex);
            }

            if (data is null)
            {
                throw Fail("剪贴板格式（" + format + "）无法完整读取，为避免丢失数据已取消替换。");
            }

            try
            {
                saved.SetData(format, data);
            }
            catch (Exception ex)
            {
                throw Fail("剪贴板格式（" + format + "）无法完整保存，为避免丢失数据已取消替换。", ex);
            }
        }

        hadClipboard = true;
        return saved;
    }

    private static void RestoreClipboard(IDataObject? savedClipboard, bool hadClipboard)
    {
        if (hadClipboard && savedClipboard is not null)
        {
            Clipboard.SetDataObject(savedClipboard, true);
        }
        else
        {
            Clipboard.Clear();
        }
    }

    /// <summary>保证剪贴板 API 在 STA 线程上执行。</summary>
    private static T RunOnStaThread<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return action();
        }

        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = "PromptPolisher.ClipboardWorker",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }

    private static InvalidOperationException Fail(string message) => new InvalidOperationException(message);

    private static InvalidOperationException Fail(string message, Exception inner) =>
        new InvalidOperationException(message, inner);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    internal enum ReadMode
    {
        ValuePattern,
        TextPattern,
    }

    /// <summary>焦点控件与所在顶层窗口的身份集合，仅用于比对，不保存正文。</summary>
    internal sealed class ElementIdentity
    {
        internal int ProcessId { get; private init; }

        internal IntPtr NativeWindowHandle { get; private init; }

        internal string ClassName { get; private init; } = string.Empty;

        internal string AutomationId { get; private init; } = string.Empty;

        internal string FrameworkId { get; private init; } = string.Empty;

        internal string ControlTypeName { get; private init; } = string.Empty;

        internal string RuntimeId { get; private init; } = string.Empty;

        internal int WindowProcessId { get; private init; }

        internal IntPtr WindowHandle { get; private init; }

        internal IntPtr ForegroundWindowHandle { get; private init; }

        internal string WindowClassName { get; private init; } = string.Empty;

        internal static ElementIdentity Capture(AutomationElement element)
        {
            AutomationElement.AutomationElementInformation info;
            int[]? runtimeId;
            try
            {
                info = element.Current;
                runtimeId = element.GetRuntimeId();
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw Fail("无法读取焦点控件的身份信息，已取消操作。", ex);
            }

            AutomationElement window = FindOwningWindow(element);
            AutomationElement.AutomationElementInformation windowInfo;
            try
            {
                windowInfo = window.Current;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw Fail("无法读取焦点窗口的身份信息，已取消操作。", ex);
            }

            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || ((runtimeId is null || runtimeId.Length == 0) && info.NativeWindowHandle == 0))
            {
                throw Fail("无法可靠识别当前输入框或前台窗口，已取消操作。");
            }

            return new ElementIdentity
            {
                ProcessId = info.ProcessId,
                NativeWindowHandle = info.NativeWindowHandle,
                ClassName = info.ClassName ?? string.Empty,
                AutomationId = info.AutomationId ?? string.Empty,
                FrameworkId = info.FrameworkId ?? string.Empty,
                ControlTypeName = info.ControlType?.ProgrammaticName ?? string.Empty,
                RuntimeId = runtimeId is null || runtimeId.Length == 0
                    ? string.Empty
                    : string.Join(",", runtimeId),
                WindowProcessId = windowInfo.ProcessId,
                WindowHandle = windowInfo.NativeWindowHandle,
                ForegroundWindowHandle = foreground,
                WindowClassName = windowInfo.ClassName ?? string.Empty,
            };
        }

        internal bool Matches(ElementIdentity other)
        {
            if (other is null
                || ProcessId != other.ProcessId
                || NativeWindowHandle != other.NativeWindowHandle
                || WindowProcessId != other.WindowProcessId
                || WindowHandle != other.WindowHandle
                || ForegroundWindowHandle != other.ForegroundWindowHandle
                || WindowHandle == IntPtr.Zero
                || ForegroundWindowHandle == IntPtr.Zero)
            {
                return false;
            }

            if (!string.Equals(ClassName, other.ClassName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(AutomationId, other.AutomationId, StringComparison.Ordinal)
                || !string.Equals(FrameworkId, other.FrameworkId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(ControlTypeName, other.ControlTypeName, StringComparison.Ordinal)
                || !string.Equals(WindowClassName, other.WindowClassName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // 没有 RuntimeId 时，只有原生控件句柄能提供稳定身份。
            if (string.IsNullOrEmpty(RuntimeId) || string.IsNullOrEmpty(other.RuntimeId))
                return string.IsNullOrEmpty(RuntimeId) && string.IsNullOrEmpty(other.RuntimeId) && NativeWindowHandle != IntPtr.Zero;
            return string.Equals(RuntimeId, other.RuntimeId, StringComparison.Ordinal);
        }

        private static AutomationElement FindOwningWindow(AutomationElement element)
        {
            AutomationElement? current = element;
            for (int depth = 0; depth < MaxWindowWalkDepth && current is not null; depth++)
            {
                try
                {
                    AutomationElement.AutomationElementInformation info = current.Current;
                    if (info.ControlType == ControlType.Window && info.NativeWindowHandle != IntPtr.Zero)
                    {
                        return current;
                    }
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw Fail("无法定位焦点控件所在的窗口，已取消操作。", ex);
                }

                current = TreeWalker.RawViewWalker.GetParent(current);
            }

            throw Fail("无法确定焦点所在的顶层窗口，已取消操作。");
        }
    }
}

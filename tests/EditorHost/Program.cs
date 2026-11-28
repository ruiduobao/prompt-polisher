using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;
using PromptPolisher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        var form = new Form { Text = "PromptPolisher 测试窗口", Width = 650, Height = 500, StartPosition = FormStartPosition.CenterScreen };
        var label = new Label { Text = "普通输入框", Left = 20, Top = 15, AutoSize = true };
        var normal = new TextBox { AccessibleName = "普通输入框", Left = 20, Top = 40, Width = 580, Height = 100, Multiline = true };
        var oddLabel = new Label { Text = "可复制但没有 ValuePattern 的输入框", Left = 20, Top = 155, AutoSize = true };
        var odd = new NoValuePatternTextBox { AccessibleName = "兼容性输入框", Left = 20, Top = 180, Width = 580, Height = 100, Multiline = true, Text = "昨天下午我在公圆里散步，看到几只小鸟在树上唱歌。" };
        var other = new TextBox { AccessibleName = "另一个输入框", Left = 20, Top = 300, Width = 580 };
        var password = new TextBox { AccessibleName = "测试密码框", Left = 20, Top = 350, Width = 580, UseSystemPasswordChar = true };
        var go = new Button { Text = "运行安全测试", Left = 420, Top = 390, Width = 160 };
        var focus = new Button { Text = "聚焦兼容性输入框", Left = 200, Top = 390, Width = 190 };
        focus.Click += (_, _) => { form.Activate(); odd.Focus(); };
        form.Controls.AddRange(new Control[] { label, normal, oddLabel, odd, other, password, go, focus });

        if (args.Length == 2 && args[0] == "--selftest")
        {
            string outputPath = args[1];
            form.TopMost = true;
            go.Click += (_, _) =>
            {
                go.Enabled = false;
                form.Activate();
                normal.Focus();
                IntPtr handle = form.Handle;
                var worker = new Thread(() => RunTests(form, handle, normal, odd, other, password, outputPath));
                worker.SetApartmentState(ApartmentState.STA);
                worker.IsBackground = true;
                worker.Start();
            };
        }
        Application.Run(form);
    }

    private static void RunTests(Form form, IntPtr handle, TextBox normal, TextBox odd, TextBox other, TextBox password, string outputPath)
    {
        var context = new ApplicationContext();
        EventHandler? start = null;
        start = async (_, _) =>
        {
            Application.Idle -= start;
            var results = new StringBuilder();
            try
            {
                await Task.Delay(200);
                if (GetForegroundWindow() != handle)
                    throw new InvalidOperationException("测试窗口没有获得前台焦点，未触碰其他窗口。");

                void Set(TextBox box, string text) => form.Invoke(() => { form.Activate(); box.Text = text; box.Focus(); });
                string Get(TextBox box) => (string)form.Invoke(() => box.Text);
                void Check(bool condition, string name)
                {
                    results.AppendLine((condition ? "PASS " : "FAIL ") + name);
                    if (!condition) throw new InvalidOperationException("检查失败：" + name);
                }
                static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

                const string source = "昨天去公圆散步。\r\n请讲清楚点😀";
                const string polished = "昨天去公园散步。\r\n请讲清楚一些😀";
                Clipboard.SetText("PromptPolisher 测试剪贴板");
                Set(normal, source);
                await Task.Delay(100);
                InputSnapshot first = await InputService.CaptureAsync(handle);
                Check(Normalize(first.Text) == Normalize(source), "普通多行输入框复制");
                await InputService.ReplaceIfUnchangedAsync(first, polished);
                Check(Normalize(Get(normal)) == Normalize(polished), "普通多行输入框替换 Unicode 文本");

                Set(odd, source);
                await Task.Delay(100);
                AutomationElement oddElement = AutomationElement.FocusedElement;
                bool focusable = oddElement.Current.IsKeyboardFocusable;
                bool hasValue = oddElement.TryGetCurrentPattern(ValuePattern.Pattern, out _);
                results.AppendLine("INFO 自定义输入框 IsKeyboardFocusable=" + focusable + " ValuePattern=" + hasValue);
                Check(!hasValue, "自定义输入框未暴露 ValuePattern");
                InputSnapshot second = await InputService.CaptureAsync(handle);
                await InputService.ReplaceIfUnchangedAsync(second, polished);
                Check(Normalize(Get(odd)) == Normalize(polished), "没有 ValuePattern 时仍可复制和替换");

                Set(normal, source);
                await Task.Delay(100);
                InputSnapshot stale = await InputService.CaptureAsync(handle);
                const string changed = "用户后来修改的文字";
                Set(normal, changed);
                bool rejected = false;
                try { await InputService.ReplaceIfUnchangedAsync(stale, polished); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected && Get(normal) == changed, "内容改变时不覆盖");

                Set(normal, source);
                await Task.Delay(100);
                InputSnapshot switched = await InputService.CaptureAsync(handle);
                Set(other, "另一个输入框");
                rejected = false;
                try { await InputService.ReplaceIfUnchangedAsync(switched, polished); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected && Get(other) == "另一个输入框" && Normalize(Get(normal)) == Normalize(source), "焦点改变时不覆盖");

                Set(password, "test-password");
                await Task.Delay(100);
                rejected = false;
                try { await InputService.CaptureAsync(handle); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "不读取密码框");
                results.AppendLine("DONE");
            }
            catch (Exception ex)
            {
                results.AppendLine("ERROR " + ex);
                results.AppendLine("NORMAL " + form.Invoke(() => normal.Text));
                results.AppendLine("SELECTION " + form.Invoke(() => $"{normal.SelectionStart},{normal.SelectionLength}"));
            }
            finally
            {
                File.WriteAllText(outputPath, results.ToString(), Encoding.UTF8);
                form.BeginInvoke(() => form.Close());
                context.ExitThread();
            }
        };
        Application.Idle += start;
        Application.Run(context);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}

internal sealed class NoValuePatternTextBox : TextBox
{
    protected override AccessibleObject CreateAccessibilityInstance() => new NoValuePatternAccessibleObject(this);

    private sealed class NoValuePatternAccessibleObject : ControlAccessibleObject
    {
        public NoValuePatternAccessibleObject(Control owner) : base(owner) { }
        public override AccessibleStates State => base.State & ~AccessibleStates.Focusable;
    }
}

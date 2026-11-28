using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PromptPolisher;

internal sealed class MainForm : Form
{
    private const int HotkeyId = 1;
    private const uint WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private readonly bool _startInBackground;
    private readonly NotifyIcon _tray;
    private readonly Label _status;
    private readonly CheckBox _startup;
    private readonly Button _testButton;
    private readonly ToolStripMenuItem _trayStartup;
    private bool _initializingStartup;
    private bool _exitRequested;
    private bool _hotkeyRegistered;
    private bool _busy;

    public MainForm(bool startInBackground)
    {
        _startInBackground = startInBackground;
        Text = "AI 话语润色";
        ClientSize = new Size(680, 610);
        MinimumSize = new Size(650, 610);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(247, 249, 253);
        Font = new Font("Microsoft YaHei UI", 9.5f);
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(28, 22, 28, 20),
            ColumnCount = 1,
            RowCount = 7,
            BackColor = BackColor
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 75));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 182));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        Controls.Add(root);

        var heading = new Panel { Dock = DockStyle.Fill };
        var title = new Label
        {
            Text = "AI 话语润色",
            Font = new Font(Font.FontFamily, 19, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 41, 75),
            AutoSize = true,
            Location = new Point(0, 0)
        };
        var subtitle = new Label
        {
            Text = "表达更清楚，意思不走样。",
            ForeColor = Color.FromArgb(105, 116, 144),
            AutoSize = true,
            Location = new Point(2, 44)
        };
        heading.Controls.Add(title);
        heading.Controls.Add(subtitle);
        root.Controls.Add(heading, 0, 0);

        _status = new Label
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.FromArgb(231, 239, 255),
            ForeColor = Color.FromArgb(51, 78, 151),
            Text = "正在启动…"
        };
        root.Controls.Add(_status, 0, 1);

        var instructions = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 15, 18, 12), BackColor = Color.White, Margin = new Padding(0, 14, 0, 0) };
        var instructionText = new Label
        {
            Dock = DockStyle.Fill,
            Text = "如何使用\n\n1. 在输入框中写好需要润色的文字。\n2. 按 Ctrl + Shift + Q，松开按键后稍等。\n3. 完成后自动替换当前输入框的全部文字。\n\n处理期间请留在原输入框；内容或焦点改变时会取消替换。",
            ForeColor = Color.FromArgb(57, 67, 91),
            AutoEllipsis = true
        };
        instructions.Controls.Add(instructionText);
        root.Controls.Add(instructions, 0, 2);

        _startup = new CheckBox { Text = "登录 Windows 时自动启动", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(57, 67, 91) };
        _startup.CheckedChanged += StartupChanged;
        root.Controls.Add(_startup, 0, 3);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 7, 0, 0) };
        Button configButton = MakeButton("编辑配置文件", true);
        configButton.Click += (_, _) => OpenConfig();
        _testButton = MakeButton("测试模型连接", false);
        _testButton.Click += async (_, _) => await TestConnectionAsync();
        Button hideButton = MakeButton("后台运行", false);
        hideButton.Click += (_, _) => Hide();
        buttons.Controls.Add(configButton);
        buttons.Controls.Add(_testButton);
        buttons.Controls.Add(hideButton);
        root.Controls.Add(buttons, 0, 4);

        var hint = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(106, 117, 141),
            Text = "模型地址、名称和密钥可在配置文件中修改，保存后下次使用立即生效。\n输入文字会发送到配置的模型服务；请核对润色结果中的事实和数字。",
            AutoEllipsis = true
        };
        root.Controls.Add(hint, 0, 5);
        var footer = new Label
        {
            Text = "关闭窗口后程序继续在右下角通知区域运行。",
            ForeColor = Color.FromArgb(133, 142, 162),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        root.Controls.Add(footer, 0, 6);

        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主界面", null, (_, _) => ShowMainWindow());
        menu.Items.Add("编辑配置文件", null, (_, _) => OpenConfig());
        _trayStartup = new ToolStripMenuItem("开机自动启动") { CheckOnClick = true };
        _trayStartup.Click += (_, _) => SetStartup(_trayStartup.Checked);
        menu.Items.Add(_trayStartup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => { _exitRequested = true; Close(); });
        _tray = new NotifyIcon { Icon = Icon, Text = "AI 话语润色 · Ctrl+Shift+Q", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowMainWindow();

        Load += OnLoad;
        Shown += (_, _) => { if (_startInBackground) Hide(); };
        FormClosing += OnClosing;
        FormClosed += (_, _) =>
        {
            if (_hotkeyRegistered) UnregisterHotKey(Handle, HotkeyId);
            _tray.Visible = false;
            _tray.Dispose();
        };
    }

    private static Button MakeButton(string text, bool primary)
    {
        var button = new Button
        {
            Text = text,
            Size = new Size(140, 40),
            Margin = new Padding(0, 0, 12, 0),
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            BackColor = primary ? Color.FromArgb(74, 103, 224) : Color.White,
            ForeColor = primary ? Color.White : Color.FromArgb(55, 72, 112)
        };
        button.FlatAppearance.BorderColor = primary ? button.BackColor : Color.FromArgb(213, 220, 235);
        return button;
    }

    private void OnLoad(object? sender, EventArgs e)
    {
        string? startupError = null;
        try { AppSettings.LoadOrCreate(); }
        catch (Exception ex) { startupError = "配置文件有误：" + ex.Message; }
        try { AutoStart.InitializeOnce(); RefreshStartup(); }
        catch (Exception ex) { startupError ??= "开机启动设置失败：" + ex.Message; }

        _hotkeyRegistered = RegisterHotKey(Handle, HotkeyId, ModControl | ModShift | ModNoRepeat, 0x51);
        if (!_hotkeyRegistered)
        {
            SetStatus("快捷键注册失败，可能已被其他程序占用。", true);
            Notify("快捷键不可用", "Ctrl + Shift + Q 可能已被其他程序占用，请关闭冲突程序后重新打开本工具。", ToolTipIcon.Warning);
        }
        else if (startupError is not null)
        {
            SetStatus(startupError, true);
            Notify("启动提示", startupError, ToolTipIcon.Warning);
        }
        else SetStatus("已就绪  ·  全局快捷键 Ctrl + Shift + Q", false);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
        {
            _ = PolishFocusedTextAsync();
            return;
        }
        if ((uint)m.Msg == Program.ShowWindowMessage)
        {
            ShowMainWindow();
            return;
        }
        base.WndProc(ref m);
    }

    private async Task PolishFocusedTextAsync()
    {
        if (_busy)
        {
            Notify("正在润色", "上一次润色尚未完成，请稍候。", ToolTipIcon.Info);
            return;
        }
        _busy = true;
        try
        {
            AppSettings settings = AppSettings.LoadOrCreate();
            SetStatus("正在读取输入框，请松开快捷键…", false);
            InputSnapshot snapshot = await InputService.CaptureAsync();
            SetStatus("正在润色，请保持输入框和文字不变…", false);
            string result = await ModelClient.PolishAsync(snapshot.Text, settings, CancellationToken.None);
            await InputService.ReplaceIfUnchangedAsync(snapshot, result);
            SetStatus("润色完成  ·  全局快捷键 Ctrl + Shift + Q", false);
            Notify("润色完成", "已替换当前输入框内容，请核对事实和数字。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            SetStatus("润色未完成：" + ex.Message, true);
            Notify("润色提示", ex.Message, ToolTipIcon.Warning);
        }
        finally { _busy = false; }
    }

    private async Task TestConnectionAsync()
    {
        if (_busy) return;
        _busy = true;
        _testButton.Enabled = false;
        try
        {
            SetStatus("正在测试模型连接…", false);
            string result = await ModelClient.PolishAsync("我想写一份计划，请把要做的事情列清楚。", AppSettings.LoadOrCreate(), CancellationToken.None);
            SetStatus("模型连接成功  ·  全局快捷键 Ctrl + Shift + Q", false);
            MessageBox.Show(this, "模型连接成功。\n\n示例结果：\n" + result, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            SetStatus("模型连接失败：" + ex.Message, true);
            MessageBox.Show(this, ex.Message, "模型连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _testButton.Enabled = true; _busy = false; }
    }

    private void OpenConfig()
    {
        try
        {
            if (!File.Exists(AppSettings.ConfigPath)) AppSettings.LoadOrCreate();
            Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = false, ArgumentList = { AppSettings.ConfigPath } });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开配置文件", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void StartupChanged(object? sender, EventArgs e)
    {
        if (!_initializingStartup) SetStartup(_startup.Checked);
    }

    private void SetStartup(bool enabled)
    {
        try { AutoStart.SetEnabled(enabled); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "开机启动设置失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        RefreshStartup();
    }

    private void RefreshStartup()
    {
        _initializingStartup = true;
        try { _startup.Checked = AutoStart.IsEnabled(); _trayStartup.Checked = _startup.Checked; }
        finally { _initializingStartup = false; }
    }

    private void ShowMainWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_exitRequested && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void SetStatus(string text, bool error)
    {
        _status.Text = text;
        _status.BackColor = error ? Color.FromArgb(255, 241, 229) : Color.FromArgb(231, 239, 255);
        _status.ForeColor = error ? Color.FromArgb(153, 84, 45) : Color.FromArgb(51, 78, 151);
    }

    private void Notify(string title, string message, ToolTipIcon icon)
    {
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = message.Length > 240 ? message[..240] : message;
        _tray.BalloonTipIcon = icon;
        _tray.ShowBalloonTip(4000);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

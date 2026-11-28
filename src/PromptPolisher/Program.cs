using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PromptPolisher;

internal static class Program
{
    private const string MutexName = @"Local\PromptPolisher.Singleton.v1";
    internal static readonly uint ShowWindowMessage = RegisterWindowMessage("PromptPolisher.ShowExistingWindow.v1");

    [STAThread]
    private static void Main(string[] args)
    {
        bool background = Array.Exists(args, arg => string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase));
        using var mutex = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            if (!background)
                PostMessage(new IntPtr(0xffff), ShowWindowMessage, IntPtr.Zero, IntPtr.Zero);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(background));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}

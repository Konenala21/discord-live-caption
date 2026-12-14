// Tray app: runs the audio bridge and opens the caption page, as a normal tab or as a separate small window.
// Usage: DCSubtitle.exe [processName or PID] [--port=N] [--background] [--no-open]
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VoiceSubtitle
{
    [ComImport, Guid("56FDF342-FD6D-11D0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr window);
        void DeleteTab(IntPtr window);
    }

    [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
    class TaskbarList { }

    // The app-mode Chrome window showing our page: found by its exact title.
    static class CaptionWindow
    {
        const string Title = "DC 字幕";
        const string ReadyTitle = "DC 字幕 運作中"; // the page's title once captions are showing
        const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010;
        const uint CloseMessage = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }

        delegate bool EnumProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        static Point shownAt = new Point(40, 40);

        public static IntPtr Find()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((window, parameter) =>
            {
                var title = new StringBuilder(64);
                var className = new StringBuilder(64);
                GetWindowText(window, title, title.Capacity);
                GetClassName(window, className, className.Capacity);
                if (IsWindowVisible(window) && (title.ToString() == Title || title.ToString() == ReadyTitle) && className.ToString() == "Chrome_WidgetWin_1")
                {
                    found = window;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static bool IsReady(IntPtr window)
        {
            var title = new StringBuilder(64);
            GetWindowText(window, title, title.Capacity);
            return title.ToString() == ReadyTitle;
        }

        // Moved off screen rather than hidden or minimized, so Chrome keeps the caption bubble alive.
        public static void SetHidden(IntPtr window, bool hidden)
        {
            Rect rect;
            if (window == IntPtr.Zero || !GetWindowRect(window, out rect)) return;
            Rectangle screen = SystemInformation.VirtualScreen;
            bool offScreen = rect.Right <= screen.Left;
            if (hidden == offScreen) return;

            Point destination = shownAt;
            if (hidden)
            {
                shownAt = new Point(rect.Left, rect.Top);
                destination = new Point(screen.Left - (rect.Right - rect.Left) - 200, rect.Top);
            }
            SetWindowPos(window, IntPtr.Zero, destination.X, destination.Y, 0, 0, NoSize | NoZOrder | NoActivate);

            var taskbar = (ITaskbarList)new TaskbarList();
            taskbar.HrInit();
            if (hidden) taskbar.DeleteTab(window);
            else taskbar.AddTab(window);
        }

        public static void Place(IntPtr window)
        {
            SetWindowPos(window, IntPtr.Zero, 40, 40, 420, 360, NoZOrder | NoActivate);
        }

        public static void Close()
        {
            IntPtr window = Find();
            if (window != IntPtr.Zero) PostMessage(window, CloseMessage, IntPtr.Zero, IntPtr.Zero);
        }
    }

    class TrayApp : ApplicationContext
    {
        static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string SettingsPath = Path.Combine(Folder, "settings.txt");

        readonly NotifyIcon icon = new NotifyIcon();
        readonly ToolStripMenuItem backgroundItem = new ToolStripMenuItem("背景模式（獨立小視窗）");
        readonly ToolStripMenuItem hideItem = new ToolStripMenuItem("字幕出現後藏起視窗");
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        IntPtr placedWindow = IntPtr.Zero;

        TrayApp(bool background, bool hide, bool open)
        {
            backgroundItem.Checked = background;
            hideItem.Checked = hide;
            hideItem.Enabled = background;

            backgroundItem.Click += (sender, e) => SwitchMode();
            hideItem.Click += (sender, e) =>
            {
                hideItem.Checked = !hideItem.Checked;
                IntPtr window = CaptionWindow.Find();
                // Turning it on before captions appear waits for them, like at startup.
                if (!hideItem.Checked || CaptionWindow.IsReady(window)) CaptionWindow.SetHidden(window, hideItem.Checked);
                SaveSettings();
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("開啟字幕頁", null, (sender, e) => OpenPage());
            menu.Items.Add(backgroundItem);
            menu.Items.Add(hideItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("結束", null, (sender, e) => Quit());

            icon.Icon = SystemIcons.Information;
            icon.Text = "DC 字幕";
            icon.ContextMenuStrip = menu;
            icon.DoubleClick += (sender, e) => OpenPage();
            icon.Visible = true;

            // The window appears some time after Chrome starts, so keep applying the hidden state.
            timer.Interval = 1000;
            timer.Tick += (sender, e) =>
            {
                if (!backgroundItem.Checked) return;
                IntPtr window = CaptionWindow.Find();
                if (window == IntPtr.Zero) return;
                if (window != placedWindow)
                {
                    // A running Chrome ignores size flags, so shrink the window once it shows up.
                    CaptionWindow.Place(window);
                    placedWindow = window;
                }
                if (hideItem.Checked && CaptionWindow.IsReady(window)) CaptionWindow.SetHidden(window, true);
            };
            timer.Start();

            if (open) OpenPage();
        }

        static string FindChrome()
        {
            const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
            foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using (RegistryKey entry = root.OpenSubKey(key))
                {
                    if (entry != null && entry.GetValue(null) != null) return (string)entry.GetValue(null);
                }
            }
            return "chrome.exe";
        }

        void StartChrome(string arguments)
        {
            try
            {
                Process.Start(FindChrome(), arguments);
            }
            catch (Exception error)
            {
                MessageBox.Show("無法開啟 Chrome：" + error.Message, "DC 字幕");
            }
        }

        // Uses the everyday Chrome profile: Live Caption is already set up and downloaded there.
        void OpenPage()
        {
            if (!backgroundItem.Checked)
            {
                StartChrome(CaptionBridge.Origin);
                return;
            }
            if (CaptionWindow.Find() != IntPtr.Zero) return;
            StartChrome("--app=" + CaptionBridge.Origin + "/?auto=1");
        }

        void SwitchMode()
        {
            if (backgroundItem.Checked) CaptionWindow.Close();
            backgroundItem.Checked = !backgroundItem.Checked;
            hideItem.Enabled = backgroundItem.Checked;
            SaveSettings();
            OpenPage();
        }

        void SaveSettings()
        {
            File.WriteAllText(SettingsPath, (backgroundItem.Checked ? "background" : "tab") + (hideItem.Checked ? "" : " nohide"));
        }

        void Quit()
        {
            timer.Stop();
            CaptionWindow.Close();
            icon.Visible = false;
            icon.Dispose();
            ExitThread();
        }

        static void WriteCrash(object error)
        {
            File.AppendAllText(Path.Combine(Folder, "crash.log"), DateTime.Now + " " + error + Environment.NewLine);
        }

        // A copy that just quit can still hold the port for a moment.
        static void StartServer(int port, string target)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    CaptionBridge.Start(port, target);
                    return;
                }
                catch (HttpListenerException)
                {
                    if (attempt >= 20) throw;
                    Thread.Sleep(500);
                }
            }
        }

        [STAThread]
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (sender, e) => WriteCrash(e.ExceptionObject);
            Application.ThreadException += (sender, e) => WriteCrash(e.Exception);

            string target = "Discord.exe";
            int port = 8787;
            string settings = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : "";
            bool background = settings.Contains("background");
            bool hide = !settings.Contains("nohide");
            bool open = true;
            foreach (string argument in args)
            {
                if (argument.StartsWith("--port=")) port = int.Parse(argument.Substring(7));
                else if (argument == "--background") background = true;
                else if (argument == "--no-open") open = false;
                else target = argument;
            }

            bool isFirst;
            using (new Mutex(true, "DCSubtitle-" + port, out isFirst))
            {
                if (!isFirst)
                {
                    MessageBox.Show("DC 字幕已經在執行，看右下角系統匣。", "DC 字幕");
                    return;
                }

                var log = new StreamWriter(Path.Combine(Folder, "bridge-" + port + ".log"), false);
                log.AutoFlush = true;
                Console.SetOut(TextWriter.Synchronized(log));

                try
                {
                    StartServer(port, target);
                }
                catch (HttpListenerException error)
                {
                    MessageBox.Show("連接埠 " + port + " 被占用，先把舊的 CaptionBridge 視窗關掉。\n" + error.Message, "DC 字幕");
                    return;
                }

                Application.EnableVisualStyles();
                Application.Run(new TrayApp(background, hide, open));
            }
        }
    }
}

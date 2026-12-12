using System;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Bitmap = System.Drawing.Bitmap;
using Color = System.Drawing.Color;
using Font = System.Drawing.Font;
using Graphics = System.Drawing.Graphics;
using Icon = System.Drawing.Icon;
using Pen = System.Drawing.Pen;
using SolidBrush = System.Drawing.SolidBrush;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Canário")]
[assembly: AssemblyProduct("Canário")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Canario
{
    public static class Program
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "Canario";

        static Config config;
        static Headset headset;
        static MainWindow window;
        static Forms.NotifyIcon tray;
        static Forms.ToolStripMenuItem cancelItem, transparencyItem, offItem, blockItem;
        static State state = new State();
        static bool unblockPending;
        static int guarding;
        static Dispatcher ui;

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        [STAThread]
        public static void Main(string[] args)
        {
            bool quit = Array.IndexOf(args, "--quit") >= 0;
            bool first;
            using (Mutex mutex = new Mutex(true, Name + ".instance", out first))
            using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".show"))
            using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".quit"))
            {
                if (!first)
                {
                    if (quit) stop.Set(); else show.Set();
                    return;
                }
                if (quit) return;
                Run(Array.IndexOf(args, "--tray") >= 0, show, stop);
            }
        }

        static void Run(bool startHidden, EventWaitHandle show, EventWaitHandle stop)
        {
            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
            {
                Log.Write("ui: " + e.Exception);
                e.Handled = true;
            };
            ui = app.Dispatcher;

            config = Config.Load();
            config.Save();
            headset = new Headset();
            window = new MainWindow(config, headset);
            window.BlockChanged += SetBlock;
            using (Icon icon = MakeIcon(Color.FromArgb(255, 210, 30)))
                window.Window.Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            ApplyStartup(config.StartWithWindows);
            BuildTray(app);

            headset.Changed += delegate(State s) { ui.BeginInvoke(new Action(delegate { OnState(s); })); };

            ThreadPool.RegisterWaitForSingleObject(show, delegate { ui.BeginInvoke(new Action(ShowWindow)); }, null, -1, false);
            ThreadPool.RegisterWaitForSingleObject(stop, delegate { ui.BeginInvoke(new Action(app.Shutdown)); }, null, -1, false);

            // Windows can bring the headset microphone back (re-pairing, updates), so keep checking.
            DispatcherTimer guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            guard.Tick += delegate { GuardCallMode(); };
            guard.Start();

            SystemEvents.PowerModeChanged += delegate(object s, PowerModeChangedEventArgs e)
            {
                if (e.Mode == PowerModes.Resume) headset.Refresh();
            };

            GuardCallMode();
            headset.Start();
            headset.Refresh();
            if (!startHidden) ShowWindow();
            app.Run();

            tray.Visible = false;
            tray.Dispose();
            config.Save();
        }

        static void OnState(State s)
        {
            state = s;
            // Remember the curve the headset had before this program changed anything.
            if (config.Original == null && s.Eq != null)
            {
                config.Original = s.Eq.Value();
                config.Save();
            }
            window.Show(s);
            UpdateTray();
        }

        static void SetBlock(bool block)
        {
            config.BlockCallMode = block;
            config.Save();
            unblockPending = !block;
            blockItem.Checked = block;
            window.ShowBlock(block, 0);
            GuardCallMode();
        }

        static void GuardCallMode()
        {
            bool block = config.BlockCallMode;
            if (!block && !unblockPending) { window.ShowBlock(false, 0); return; }
            if (Interlocked.Exchange(ref guarding, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int blocked = 0;
                bool found = false;
                try
                {
                    found = CallMode.Find(headset.Name).Count > 0;
                    blocked = CallMode.Apply(headset.Name, block);
                }
                catch (Exception ex) { Log.Write("modo chamada: " + ex.Message); }
                finally { Interlocked.Exchange(ref guarding, 0); }
                ui.BeginInvoke(new Action(delegate
                {
                    if (!block && found) unblockPending = false;
                    window.ShowBlock(config.BlockCallMode, blocked);
                }));
            });
        }

        static void BuildTray(Application app)
        {
            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            Forms.ToolStripMenuItem open = new Forms.ToolStripMenuItem("Abrir o Canário");
            open.Font = new Font(open.Font, System.Drawing.FontStyle.Bold);
            open.Click += delegate { ShowWindow(); };
            cancelItem = new Forms.ToolStripMenuItem("Cancelamento de ruído");
            cancelItem.Click += delegate { headset.SetNoise(Noise.Cancel, config.Profile, config.Level); };
            transparencyItem = new Forms.ToolStripMenuItem("Transparência");
            transparencyItem.Click += delegate { headset.SetNoise(Noise.Transparency, 0, 0); };
            offItem = new Forms.ToolStripMenuItem("Desligado");
            offItem.Click += delegate { headset.SetNoise(Noise.Off, 0, 0); };
            blockItem = new Forms.ToolStripMenuItem("Bloquear modo chamada");
            blockItem.Checked = config.BlockCallMode;
            blockItem.Click += delegate { SetBlock(!config.BlockCallMode); };
            Forms.ToolStripMenuItem exit = new Forms.ToolStripMenuItem("Sair");
            exit.Click += delegate { app.Shutdown(); };
            menu.Items.AddRange(new Forms.ToolStripItem[] { open, new Forms.ToolStripSeparator(),
                cancelItem, transparencyItem, offItem, new Forms.ToolStripSeparator(), blockItem, exit });
            menu.Opening += delegate { headset.Refresh(); };

            tray = new Forms.NotifyIcon();
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object s, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) ShowWindow();
            };
            UpdateTray();
            tray.Visible = true;
        }

        static void UpdateTray()
        {
            byte mode = state.Noise == null ? (byte)0 : state.Noise.Mode;
            cancelItem.Checked = mode == Noise.Cancel;
            transparencyItem.Checked = mode == Noise.Transparency;
            offItem.Checked = mode == Noise.Off;

            string text = "Canário — " + (!state.Connected ? "fone desconectado"
                : state.Battery < 0 ? "conectado" : "bateria " + state.Battery + "%");
            if (tray.Icon != null && tray.Text == text) return;
            tray.Text = text;
            Icon old = tray.Icon;
            tray.Icon = MakeIcon(state.Connected ? Color.FromArgb(255, 210, 30) : Color.FromArgb(190, 184, 160));
            if (old != null) old.Dispose();
        }

        // A round tile with a pair of headphones.
        static Icon MakeIcon(Color color)
        {
            using (Bitmap bitmap = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                using (SolidBrush fill = new SolidBrush(color))
                using (SolidBrush ink = new SolidBrush(Color.FromArgb(42, 34, 0)))
                using (Pen band = new Pen(ink, 3.2f))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(fill, 0, 0, 31, 31);
                    g.DrawArc(band, 7, 7, 17, 19, 180, 180);
                    g.FillRectangle(ink, 6, 15, 6, 10);
                    g.FillRectangle(ink, 19, 15, 6, 10);
                }
                IntPtr handle = bitmap.GetHicon();
                Icon icon = (Icon)Icon.FromHandle(handle).Clone();
                DestroyIcon(handle);
                return icon;
            }
        }

        static void ShowWindow()
        {
            window.Window.Show();
            if (window.Window.WindowState == WindowState.Minimized) window.Window.WindowState = WindowState.Normal;
            window.Window.Activate();
        }

        // Per-user startup entry: no administrator rights involved.
        public static void ApplyStartup(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enabled)
                        key.SetValue(Name, "\"" + Assembly.GetExecutingAssembly().Location + "\" --tray");
                    else
                        key.DeleteValue(Name, false);
                }
            }
            catch (Exception ex)
            {
                Log.Write("inicialização: " + ex.Message);
            }
        }
    }
}

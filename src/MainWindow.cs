using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Canario
{
    public class MainWindow
    {
        public static readonly string[] ProfileNames = { "Adaptativo", "Barulhento", "Deslocamento", "Interno", "Anti-vento" };
        public static readonly byte[] ProfileIds = { 5, 1, 2, 3, 4 };

        static readonly string[] PresetNames = { "Plano", "Mais grave", "Pop", "Rock", "Voz", "Mais agudo" };
        static readonly double[][] PresetGains =
        {
            new double[] { 0, 0, 0, 0, 0, 0, 0 },
            new double[] { 6, 4, 1, 0, 0, 0, 0 },
            new double[] { -1, 1, 2, 3, 2, 1, 1 },
            new double[] { 4, 2, -1, 0, 1, 3, 3 },
            new double[] { -3, -1, 1, 3, 4, 3, 0 },
            new double[] { 0, 0, 0, 0, 2, 4, 6 }
        };

        public readonly Window Window;

        readonly Config config;
        readonly Headset headset;
        readonly DispatcherTimer eqTimer;
        readonly RadioButton[] profiles = new RadioButton[5];
        readonly RadioButton[] levels = new RadioButton[3];
        readonly List<RadioButton> presets = new List<RadioButton>();
        readonly List<Slider> sliders = new List<Slider>();
        readonly List<TextBlock> gains = new List<TextBlock>();
        readonly List<TextBlock> frequencies = new List<TextBlock>();
        RadioButton originalChip, mineChip;
        DateTime ignoreEqUntil;
        State last = new State();
        bool filling;
        bool syncing; // true while the window itself is changing what is selected

        public event Action<bool> BlockChanged;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public MainWindow(Config config, Headset headset)
        {
            this.config = config;
            this.headset = headset;

            using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(xaml);

            // Title bar in the same yellow as the header (Windows 11).
            Window.SourceInitialized += delegate
            {
                int caption = 0x001ED2FF; // BGR
                DwmSetWindowAttribute(new WindowInteropHelper(Window).Handle, 35, ref caption, 4);
            };
            Window.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                e.Cancel = true; // closing only hides; the program stays in the tray
                Window.Hide();
            };
            Window.IsVisibleChanged += delegate { headset.Watch(Window.IsVisible); };

            BuildNoise();
            BuildEq();

            CheckBox block = Find<CheckBox>("Block");
            block.IsChecked = config.BlockCallMode;
            RoutedEventHandler blockToggled = delegate
            {
                if (!syncing && BlockChanged != null) BlockChanged(block.IsChecked == true);
            };
            block.Checked += blockToggled;
            block.Unchecked += blockToggled;

            CheckBox startup = Find<CheckBox>("Startup");
            startup.IsChecked = config.StartWithWindows;
            RoutedEventHandler startupToggled = delegate
            {
                config.StartWithWindows = startup.IsChecked == true;
                Program.ApplyStartup(config.StartWithWindows);
                config.Save();
            };
            startup.Checked += startupToggled;
            startup.Unchecked += startupToggled;

            eqTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            eqTimer.Tick += delegate { eqTimer.Stop(); headset.SetGains(CurrentGains()); };

            Show(last);
        }

        T Find<T>(string name) where T : class
        {
            return (T)Window.FindName(name);
        }

        RadioButton Chip(string text, string group, Panel panel, Action chosen)
        {
            RadioButton chip = new RadioButton { Content = text, GroupName = group, Style = (Style)Window.FindResource("Chip") };
            OnPick(chip, chosen);
            panel.Children.Add(chip);
            return chip;
        }

        void OnPick(ToggleButton button, Action chosen)
        {
            button.Checked += delegate { if (!syncing) chosen(); };
        }

        // ---- noise control ----

        void BuildNoise()
        {
            OnPick(Find<RadioButton>("ModeCancel"), delegate { headset.SetNoise(Noise.Cancel, config.Profile, config.Level); });
            OnPick(Find<RadioButton>("ModeTransparency"), delegate { headset.SetNoise(Noise.Transparency, 0, 0); });
            OnPick(Find<RadioButton>("ModeOff"), delegate { headset.SetNoise(Noise.Off, 0, 0); });

            for (int i = 0; i < ProfileIds.Length; i++)
            {
                byte id = ProfileIds[i];
                profiles[i] = Chip(ProfileNames[i], "profile", Find<WrapPanel>("ProfileRow"), delegate
                {
                    config.Profile = id;
                    config.Save();
                    headset.SetNoise(Noise.Cancel, id, config.Level);
                });
            }
            string[] names = { "Baixa", "Média", "Alta" };
            for (int i = 0; i < 3; i++)
            {
                byte level = (byte)i;
                levels[i] = Chip(names[i], "level", Find<WrapPanel>("LevelRow"), delegate
                {
                    config.Level = level;
                    config.Save();
                    headset.SetNoise(Noise.Cancel, config.Profile, level);
                });
            }
        }

        void ShowNoise(Noise noise)
        {
            syncing = true;
            Find<RadioButton>("ModeCancel").IsChecked = noise != null && noise.Mode == Noise.Cancel;
            Find<RadioButton>("ModeTransparency").IsChecked = noise != null && noise.Mode == Noise.Transparency;
            Find<RadioButton>("ModeOff").IsChecked = noise != null && noise.Mode == Noise.Off;

            bool cancelling = noise != null && noise.Mode == Noise.Cancel;
            // Follow changes made with the headset button or the phone.
            if (cancelling)
            {
                config.Profile = noise.Profile;
                if (Noise.HasLevel(noise.Profile)) config.Level = noise.Level;
            }
            byte profile = cancelling ? noise.Profile : config.Profile;
            for (int i = 0; i < profiles.Length; i++)
                profiles[i].IsChecked = cancelling && ProfileIds[i] == profile;
            bool adjustable = cancelling && Noise.HasLevel(profile);
            for (int i = 0; i < 3; i++)
            {
                levels[i].IsEnabled = adjustable;
                levels[i].IsChecked = adjustable && noise.Level == i;
            }
            Find<TextBlock>("LevelLabel").Text = cancelling && !adjustable
                ? "Intensidade (automática neste perfil)" : "Intensidade";
            syncing = false;
        }

        // ---- equalizer ----

        void BuildEq()
        {
            WrapPanel row = Find<WrapPanel>("Presets");
            originalChip = Chip("Original do fone", "preset", row, delegate
            {
                if (config.Original != null) headset.Restore(config.Original);
            });
            for (int i = 0; i < PresetNames.Length; i++)
            {
                double[] curve = PresetGains[i];
                presets.Add(Chip(PresetNames[i], "preset", row, delegate { Apply(curve); }));
            }
            mineChip = Chip("Meu perfil", "preset", row, delegate
            {
                if (config.Mine != null) Apply(config.Mine);
            });

            Find<Button>("SaveMine").Click += delegate
            {
                config.Mine = CurrentGains();
                config.Save();
                MarkPreset();
            };

            UniformGrid bands = Find<UniformGrid>("Bands");
            string[] labels = { "55", "220", "500", "1k", "1,8k", "2,8k", "7,5k" };
            for (int i = 0; i < 7; i++)
            {
                TextBlock value = new TextBlock { Text = "0", HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
                Slider slider = new Slider();
                TextBlock name = new TextBlock { Text = labels[i] + " Hz", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0) };
                StackPanel column = new StackPanel();
                column.Children.Add(value);
                column.Children.Add(slider);
                column.Children.Add(name);
                bands.Children.Add(column);
                sliders.Add(slider);
                gains.Add(value);
                frequencies.Add(name);
                slider.ValueChanged += delegate
                {
                    value.Text = Describe(slider.Value);
                    if (filling) return;
                    // Wait for the drag to settle before writing to the headset.
                    ignoreEqUntil = DateTime.Now.AddSeconds(2);
                    MarkPreset();
                    eqTimer.Stop();
                    eqTimer.Start();
                };
            }
        }

        static string Describe(double db)
        {
            return (db > 0 ? "+" : "") + db.ToString("0.#");
        }

        double[] CurrentGains()
        {
            double[] db = new double[sliders.Count];
            for (int i = 0; i < db.Length; i++) db[i] = sliders[i].Value;
            return db;
        }

        void Fill(double[] db)
        {
            filling = true;
            for (int i = 0; i < sliders.Count; i++)
            {
                sliders[i].Value = db[i];
                gains[i].Text = Describe(sliders[i].Value);
            }
            filling = false;
        }

        void Apply(double[] curve)
        {
            eqTimer.Stop();
            ignoreEqUntil = DateTime.Now.AddSeconds(2);
            Fill(curve);
            MarkPreset();
            headset.SetGains(curve);
        }

        static bool Same(double[] a, double[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i] - b[i]) > 0.05) return false;
            return true;
        }

        static double[] Gains(Equalizer eq)
        {
            double[] db = new double[eq.Bands.Count];
            for (int i = 0; i < db.Length; i++) db[i] = eq.Bands[i].Gain / 100.0;
            return db;
        }

        // Highlights whichever preset matches the sliders.
        void MarkPreset()
        {
            double[] now = CurrentGains();
            RadioButton match = null;
            Equalizer original = Equalizer.Parse(config.Original);
            if (config.Mine != null && Same(now, config.Mine)) match = mineChip;
            for (int i = 0; match == null && i < presets.Count; i++)
                if (Same(now, PresetGains[i])) match = presets[i];
            if (match == null && original != null && Same(now, Gains(original))) match = originalChip;
            syncing = true;
            foreach (RadioButton chip in presets) chip.IsChecked = chip == match;
            originalChip.IsChecked = originalChip == match;
            mineChip.IsChecked = mineChip == match;
            mineChip.IsEnabled = config.Mine != null;
            originalChip.IsEnabled = config.Original != null;
            syncing = false;
        }

        // ---- state from the headset ----

        public void Show(State state)
        {
            last = state;
            Find<Ellipse>("Dot").Fill = new SolidColorBrush(state.Connected ? Color.FromRgb(0x1E, 0x7B, 0x34) : Color.FromRgb(0xB3, 0x3A, 0x1F));
            Find<TextBlock>("Status").Text = state.Connected ? "QCY H3 conectado"
                : state.Problem == "" ? "Procurando o fone..." : "Sem conexão: " + state.Problem;
            Find<TextBlock>("Battery").Text = state.Battery < 0 ? "--%" : state.Battery + "%";
            StackPanel controls = Find<StackPanel>("Controls");
            controls.IsEnabled = state.Connected;
            controls.Opacity = state.Connected ? 1 : 0.55;

            ShowNoise(state.Noise);
            if (state.Eq != null && state.Eq.Bands.Count == sliders.Count && DateTime.Now >= ignoreEqUntil && !eqTimer.IsEnabled)
                Fill(Gains(state.Eq));
            MarkPreset();
        }

        public void ShowBlock(bool block, int blocked)
        {
            syncing = true;
            Find<CheckBox>("Block").IsChecked = block;
            syncing = false;
            Find<TextBlock>("BlockState").Text = !block ? "Desligado: o fone pode entrar no modo chamada."
                : blocked > 0 ? "Ativo: microfone do fone desativado." : "Ativo: será aplicado quando o fone conectar.";
        }
    }
}

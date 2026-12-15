using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Temperaturas")]
[assembly: System.Reflection.AssemblyDescription("Painel de temperaturas na bandeja do Windows")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2")]

namespace Temperaturas
{
    internal static class Program
    {
        private const string Instance = @"Local\PainelTemperaturas.7DEB8A23";

        [STAThread]
        private static void Main(string[] args)
        {
            using (var mutex = new Mutex(false, Instance))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(args.Contains("--reiniciar") ? 15000 : 0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return;

                try
                {
                    try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
                    catch (EntryPointNotFoundException) { }
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var panel = new TemperaturePanel())
                    {
                        if (!args.Contains("--bandeja") && !args.Contains("--reiniciar"))
                            panel.ConfigureStartup();
                        Application.Run();
                    }
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    }

    internal sealed class TemperaturePanel : Form
    {
        private static readonly Color Background = Color.FromArgb(19, 25, 33);
        private static readonly Color Card = Color.FromArgb(29, 39, 50);
        private static readonly Color White = Color.FromArgb(237, 244, 251);
        private static readonly Color Muted = Color.FromArgb(164, 181, 200);
        private static readonly Color Mint = Color.FromArgb(109, 231, 199);
        private static readonly Color SoftMint = Color.FromArgb(31, 64, 64);
        private static readonly Device[] Devices = { Device.Cpu, Device.Gpu, Device.Memory, Device.Board };
        private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
        private readonly Font body = new Font("Segoe UI", 9);
        private readonly Font title = new Font("Segoe UI", 19, FontStyle.Bold);
        private readonly Font name = new Font("Segoe UI", 10, FontStyle.Bold);
        private readonly Font number = new Font("Segoe UI", 15, FontStyle.Bold);
        private readonly Icon thermometer;
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu;
        private readonly ContextMenuStrip settings;
        private readonly System.Windows.Forms.Timer timer;
        private readonly FlowLayoutPanel cards;
        private readonly Label status;
        private readonly Button setupButton;
        private readonly List<TemperatureRow> rows = new List<TemperatureRow>();
        private readonly Monitor monitor = new Monitor();
        private readonly bool administrator;
        private Task pending;
        private bool exiting;
        private bool installing;
        private Device devices;
        private List<Reading> latest = new List<Reading>();

        public TemperaturePanel()
        {
            devices = LoadPreferences();
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                administrator = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

            Text = "Temperaturas";
            thermometer = CreateIcon();
            Icon = thermometer;
            Font = body;
            BackColor = Background;
            ForeColor = White;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;

            var header = NewLabel("Temperaturas", title, White);
            header.SetBounds(16, 9, 267, 41);
            Controls.Add(header);
            var options = NewButton("Opções");
            options.SetBounds(288, 18, 76, 30);
            Controls.Add(options);

            cards = new FlowLayoutPanel
            {
                AutoScroll = true, WrapContents = false, FlowDirection = FlowDirection.TopDown,
                Location = new Point(16, 58), BackColor = Background, TabStop = false
            };
            Controls.Add(cards);
            status = NewLabel("", body, Muted);
            Controls.Add(status);
            setupButton = NewButton("Ativar leituras");
            setupButton.BackColor = SoftMint;
            setupButton.ForeColor = Mint;
            setupButton.Click += (sender, args) => StartInstallation(null);
            Controls.Add(setupButton);

            settings = new ContextMenuStrip();
            BuildMenu(settings);
            options.Click += (sender, args) => settings.Show(options, new Point(0, options.Height));
            menu = new ContextMenuStrip();
            menu.Items.Add("Abrir temperaturas", null, (sender, args) => ShowPanel());
            menu.Items.Add(new ToolStripSeparator());
            BuildMenu(menu);

            tray = new NotifyIcon { Icon = thermometer, Text = "Temperaturas", Visible = true, ContextMenuStrip = menu };
            tray.MouseClick += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left) return;
                if (Visible) Hide();
                else ShowPanel();
            };
            FormClosing += (sender, args) =>
            {
                if (exiting || args.CloseReason == CloseReason.WindowsShutDown) return;
                args.Cancel = true;
                Hide();
            };
            KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Escape) Hide();
            };
            timer = new System.Windows.Forms.Timer { Interval = 3000 };
            timer.Tick += (sender, args) =>
            {
                if (Visible) RefreshReadings();
            };
            VisibleChanged += (sender, args) =>
            {
                if (Visible && !exiting) timer.Start();
                else timer.Stop();
            };
            Render();
        }

        internal void ConfigureStartup()
        {
            try { Startup.Configure(); }
            catch (Exception ex)
            {
                if (!Startup.IsRegistrationError(ex)) throw;
                tray.ShowBalloonTip(5000, Text, "O início automático não pôde ser configurado. Confira o menu do ícone.", ToolTipIcon.Warning);
            }
        }

        private void ShowPanel()
        {
            if (exiting) return;
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(Math.Max(area.Left, area.Right - Width - 12), Math.Max(area.Top, area.Bottom - Height - 12));
            Show();
            Activate();
            RefreshReadings();
        }

        private void BuildMenu(ContextMenuStrip target)
        {
            var selection = new ToolStripMenuItem("Mostrar dispositivos");
            foreach (Device device in Devices)
            {
                Device option = device;
                var item = new ToolStripMenuItem(DeviceName(option));
                selection.DropDownOpening += (sender, args) => item.Checked = (devices & option) != 0;
                item.Click += (sender, args) => ChangeSelection(option);
                selection.DropDownItems.Add(item);
            }
            target.Items.Add(selection);
            var startup = new ToolStripMenuItem("Iniciar com o Windows");
            target.Opening += (sender, args) => startup.Checked = Startup.Registered;
            startup.Click += (sender, args) =>
            {
                try { Startup.SetEnabled(!Startup.Registered); }
                catch (Exception ex)
                {
                    if (!Startup.IsRegistrationError(ex)) throw;
                    MessageBox.Show(this, "Não foi possível alterar a inicialização automática.\n\n" + ex.Message,
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            target.Items.Add(startup);
            var source = new ToolStripMenuItem("Fonte das leituras");
            source.DropDownItems.Add("Baixar do GitHub", null, (sender, args) => OpenLink(EngineFiles.Release));
            source.DropDownItems.Add("Importar ZIP oficial…", null, (sender, args) => ImportArchive());
            source.DropDownItems.Add("Driver PawnIO", null, (sender, args) => OpenLink("https://pawnio.eu/"));
            target.Items.Add(source);
            if (!administrator)
                target.Items.Add("Reabrir como administrador", null, (sender, args) => RestartElevated());
            target.Items.Add(new ToolStripSeparator());
            target.Items.Add("Sair", null, (sender, args) => Exit());
        }

        private void ChangeSelection(Device option)
        {
            devices ^= option;
            Render();
            RefreshReadings();
            try
            {
                Directory.CreateDirectory(EngineFiles.Data);
                File.WriteAllText(PreferencesPath, ((int)devices).ToString(CultureInfo.InvariantCulture));
            }
            catch (IOException) { status.Text = "As preferências não puderam ser salvas."; }
            catch (UnauthorizedAccessException) { status.Text = "As preferências não puderam ser salvas."; }
        }

        private void RefreshReadings()
        {
            if (exiting || installing || pending != null || devices == 0 || !File.Exists(EngineFiles.InstalledLibrary)) return;
            pending = ReadAsync(devices);
        }

        private async Task ReadAsync(Device snapshot)
        {
            await Task.Yield();
            try
            {
                List<Reading> values = await Task.Run(() => monitor.Read(snapshot));
                if (exiting) return;
                if (snapshot != devices) return;
                latest = values;
                Render();
                if (values.Count == 0)
                    status.Text = "Sem leituras. Confira o PawnIO em Opções.";
                else
                    status.Text = "Atualizado às " + DateTime.Now.ToString("HH:mm:ss", Portuguese);
            }
            catch (Exception)
            {
                if (exiting) return;
                latest.Clear();
                Render();
                status.Text = "Falha ao ler sensores. Confira a fonte em Opções.";
            }
            finally
            {
                pending = null;
                if (!exiting && snapshot != devices && Visible)
                    BeginInvoke(new MethodInvoker(RefreshReadings));
            }
        }

        private void StartInstallation(string zip)
        {
            if (exiting || pending != null || File.Exists(EngineFiles.InstalledLibrary)) return;
            installing = true;
            Render();
            pending = InstallAsync(zip);
        }

        private async Task InstallAsync(string zip)
        {
            await Task.Yield();
            try
            {
                await Task.Run(() => EngineFiles.Install(zip));
            }
            catch (Exception ex)
            {
                if (!exiting)
                {
                    Render();
                    MessageBox.Show(this, ex.Message + "\n\nEm Opções → Fonte das leituras você pode baixar e importar o ZIP oficial.",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            finally
            {
                installing = false;
                pending = null;
                if (!exiting)
                {
                    Render();
                    RefreshReadings();
                }
            }
        }

        private void ImportArchive()
        {
            if (File.Exists(EngineFiles.InstalledLibrary))
            {
                MessageBox.Show(this, "A fonte das leituras já está ativa.", Text);
                return;
            }
            using (var file = new OpenFileDialog { Title = "Selecione o ZIP oficial do Libre Hardware Monitor", Filter = "Arquivo ZIP (*.zip)|*.zip" })
                if (file.ShowDialog(this) == DialogResult.OK) StartInstallation(file.FileName);
        }

        private void RestartElevated()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--reiniciar") { Verb = "runas", UseShellExecute = true });
                Exit();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223)
                    MessageBox.Show(this, ex.Message, Text);
            }
        }

        private async void Exit()
        {
            if (exiting) return;
            exiting = true;
            timer.Stop();
            tray.Visible = false;
            Hide();
            if (pending != null) await pending;
            await Task.Run(() => monitor.Dispose());
            Close();
            Application.ExitThread();
        }

        private void Render()
        {
            bool ready = File.Exists(EngineFiles.InstalledLibrary);
            var display = new List<Reading>();
            foreach (Device device in Devices)
            {
                if ((devices & device) == 0) continue;
                List<Reading> matches = latest.Where(reading => reading.Device == device).ToList();
                if (matches.Count == 0) display.Add(new Reading { Device = device });
                else display.AddRange(matches);
            }

            int width = ScalePixels(348);
            int cardWidth = width - (display.Count > 5 ? ScalePixels(20) : 0);
            int rowHeight = ScalePixels(62);
            cards.SuspendLayout();
            while (rows.Count > display.Count)
            {
                int last = rows.Count - 1;
                rows[last].Dispose();
                rows.RemoveAt(last);
            }
            for (int index = 0; index < display.Count; index++)
            {
                if (rows.Count == index)
                {
                    var row = new TemperatureRow(body, name, number);
                    rows.Add(row);
                    cards.Controls.Add(row);
                }
                Reading reading = display[index];
                rows[index].Update(reading, ready, cardWidth, rowHeight, ScalePixels(8));
            }

            cards.Size = new Size(width, Math.Min(display.Count, 5) * rowHeight);
            cards.ResumeLayout();
            int bottom = cards.Bottom;
            status.SetBounds(cards.Left, bottom + ScalePixels(5), width, ScalePixels(24));
            setupButton.SetBounds(cards.Left, bottom + ScalePixels(33), width, ScalePixels(31));
            setupButton.Visible = !ready;
            setupButton.Enabled = !installing;
            status.Text = installing ? "Baixando e preparando a fonte das leituras…" :
                !ready ? "Ative a fonte para ler os sensores do computador." :
                devices == 0 ? "Escolha os dispositivos em Opções." : "Consultando sensores…";
            ClientSize = new Size(ScalePixels(380), bottom + ScalePixels(ready ? 42 : 76));
        }

        private int ScalePixels(int pixels)
        {
            return (int)Math.Round(pixels * CurrentAutoScaleDimensions.Width / 96f);
        }

        private static string DeviceName(Device device)
        {
            switch (device)
            {
                case Device.Cpu: return "Processador";
                case Device.Gpu: return "Placa de vídeo";
                case Device.Memory: return "Memória RAM";
                default: return "Placa-mãe";
            }
        }

        private static Label NewLabel(string text, Font font, Color color)
        {
            return new Label { Text = text, Font = font, ForeColor = color, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        }

        private static Button NewButton(string text)
        {
            var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Card, ForeColor = White, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = 0;
            return button;
        }

        private static void OpenLink(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show(ex.Message, "Temperaturas"); }
        }

        private static string PreferencesPath { get { return Path.Combine(EngineFiles.Data, "dispositivos.txt"); } }

        private static Device LoadPreferences()
        {
            try
            {
                int saved;
                if (int.TryParse(File.ReadAllText(PreferencesPath), out saved) && saved >= 0 && saved <= (int)Device.All)
                    return (Device)saved;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return Device.All;
        }

        internal static Icon CreateIcon()
        {
            using (var bitmap = new Bitmap(32, 32))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var stroke = new Pen(Mint, 3))
            using (var fill = new SolidBrush(Mint))
            using (var background = new SolidBrush(Background))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillEllipse(background, 1, 1, 30, 30);
                stroke.StartCap = LineCap.Round;
                stroke.EndCap = LineCap.Round;
                graphics.DrawLine(stroke, 16, 7, 16, 21);
                graphics.FillEllipse(fill, 11, 17, 10, 10);
                graphics.DrawLine(stroke, 21, 10, 24, 10);
                graphics.DrawLine(stroke, 21, 15, 23, 15);
                IntPtr handle = bitmap.GetHicon();
                try { using (Icon original = Icon.FromHandle(handle)) return (Icon)original.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (timer != null) timer.Dispose();
                if (tray != null) tray.Dispose();
                if (menu != null) menu.Dispose();
                if (settings != null) settings.Dispose();
                if (thermometer != null) thermometer.Dispose();
            }
            base.Dispose(disposing);
            if (disposing)
            {
                body.Dispose();
                title.Dispose();
                name.Dispose();
                number.Dispose();
            }
        }

        private sealed class TemperatureRow : Panel
        {
            private readonly Label caption;
            private readonly Label detail;
            private readonly Label value;
            private readonly ToolTip tooltip = new ToolTip();

            public TemperatureRow(Font body, Font name, Font number)
            {
                BackColor = Card;
                caption = NewLabel("", name, White);
                detail = NewLabel("", body, Muted);
                value = NewLabel("", number, Mint);
                value.TextAlign = ContentAlignment.MiddleRight;
                Controls.AddRange(new Control[] { caption, detail, value });
            }

            public void Update(Reading reading, bool ready, int width, int height, int gap)
            {
                int inset = gap + 4;
                int valueWidth = width / 3;
                Margin = new Padding(0, 0, 0, gap);
                Size = new Size(width, height - gap);
                caption.SetBounds(inset, 2, width - valueWidth - inset, Height / 2);
                detail.SetBounds(inset, Height / 2, width - valueWidth - inset, Height / 2 - 3);
                value.SetBounds(width - valueWidth, 0, valueWidth - inset, Height);
                caption.Text = DeviceName(reading.Device);
                string explanation = ready ? "Sensor indisponível" : "Aguardando ativação";
                if (reading.Sensor != null) explanation = reading.Hardware + " · " + reading.Sensor;
                if (detail.Text != explanation) tooltip.SetToolTip(detail, explanation);
                detail.Text = explanation;
                value.Text = reading.Sensor == null ? "—" : reading.Celsius.ToString("0.#", Portuguese) + " °C";
                value.ForeColor = reading.Sensor == null ? Muted : Mint;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) tooltip.Dispose();
                base.Dispose(disposing);
            }
        }
    }

    internal static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string SettingsKey = @"Software\PainelTemperaturas";
        private const string Name = "PainelTemperaturas";
        private const string Configured = "InicializacaoConfigurada";
        private static string Command { get { return "\"" + Application.ExecutablePath + "\" --bandeja"; } }

        public static bool Registered
        {
            get
            {
                try { return RegisteredCommand() != null; }
                catch (Exception ex)
                {
                    if (!IsRegistrationError(ex)) throw;
                    return false;
                }
            }
        }

        public static void Configure()
        {
            string command = RegisteredCommand();
            if (command != null)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(command, Command))
                    SetEnabled(true);
                return;
            }
            using (RegistryKey settings = Registry.CurrentUser.OpenSubKey(SettingsKey))
                if (settings != null && settings.GetValue(Configured) != null) return;
            SetEnabled(true);
        }

        public static void SetEnabled(bool enabled)
        {
            if (enabled && Command.Length > 260)
                throw new IOException("Mova o executável para uma pasta com caminho mais curto e tente novamente.");
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) run.SetValue(Name, Command, RegistryValueKind.String);
                else run.DeleteValue(Name, false);
            }
            using (RegistryKey settings = Registry.CurrentUser.CreateSubKey(SettingsKey))
                settings.SetValue(Configured, 1, RegistryValueKind.DWord);
        }

        private static string RegisteredCommand()
        {
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                return run == null ? null : run.GetValue(Name) as string;
        }

        internal static bool IsRegistrationError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException;
        }
    }
}

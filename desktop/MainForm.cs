using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;

namespace AlertasMP
{
    public class MainForm : Form
    {
        private AppConfig _config;
        private readonly SpeechNotifier _notifier;
        private readonly PaymentMonitor _monitor;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _appIcon;

        private bool _isPaused;
        private bool _allowExit;
        private bool _shownTrayHint;
        private CancellationTokenSource _oauthCts;

        // Header & status
        private Panel _statusDot;
        private Label _lblStatus;
        private Label _lblAccount;

        // Tabs
        private TabControl _tabs;

        // Tab 1: Alertas
        private Button _btnTogglePause;
        private Button _btnTestAlert;
        private Button _btnHideToTray;
        private CheckBox _chkVoice;
        private CheckBox _chkChime;
        private CheckBox _chkStartup;
        private ListView _listPayments;

        // Tab 2: Mi Cuenta y Conexion
        private TextBox _txtLicenseKey;
        private Button _btnVerifyLicense;
        private Label _lblLicenseInfo;
        private Button _btnOAuthConnect;
        private TextBox _txtVoiceTemplate;
        private Button _btnSaveVoice;

        // Tray menu item
        private ToolStripMenuItem _trayPauseItem;

        private static readonly Color MpBlue = Color.FromArgb(0, 158, 227);
        private static readonly Color MpDarkBlue = Color.FromArgb(0, 119, 179);
        private static readonly Color StatusGreen = Color.FromArgb(0, 166, 80);
        private static readonly Color StatusAmber = Color.FromArgb(245, 158, 11);
        private static readonly Color StatusGray = Color.FromArgb(148, 163, 184);

        public MainForm(bool startMinimized)
        {
            _config = AppConfig.Load();
            _notifier = new SpeechNotifier();
            _monitor = new PaymentMonitor();
            _appIcon = CreateAppIcon();

            Text = "Alertas Mercado Pago";
            Icon = _appIcon;
            Size = new Size(580, 520);
            MinimumSize = new Size(540, 480);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(246, 248, 250);
            Font = new Font("Segoe UI", 9.5f);

            BuildUI();
            _trayIcon = BuildTrayIcon();

            _monitor.OnStatusChanged += HandleStatusChanged;
            _monitor.OnPaymentReceived += HandlePaymentReceived;

            LoadConfigIntoUI();

            bool hasSession = !string.IsNullOrWhiteSpace(_config.SessionToken);
            if (hasSession)
            {
                _monitor.Start(_config);
            }
            else
            {
                _tabs.SelectedIndex = 1;
                UpdateStatusUI("Ingresá tu clave de acceso y conectá Mercado Pago", StatusGray);
            }

            if (startMinimized && hasSession)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
                Load += (s, e) => Hide();
            }
        }

        private void BuildUI()
        {
            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 72,
                BackColor = MpBlue,
                Padding = new Padding(18, 12, 18, 10)
            };

            var lblTitle = new Label
            {
                Text = "Alertas Mercado Pago",
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 14f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 10)
            };

            _lblAccount = new Label
            {
                Text = "Sin cuenta vinculada",
                ForeColor = Color.FromArgb(225, 245, 254),
                Font = new Font("Segoe UI", 9f),
                AutoSize = true,
                Location = new Point(18, 40)
            };

            header.Controls.Add(lblTitle);
            header.Controls.Add(_lblAccount);

            var statusBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Color.White,
                Padding = new Padding(16, 8, 16, 8)
            };
            statusBar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(226, 232, 240)))
                {
                    e.Graphics.DrawLine(pen, 0, statusBar.Height - 1, statusBar.Width, statusBar.Height - 1);
                }
            };

            _statusDot = new Panel
            {
                Size = new Size(12, 12),
                Location = new Point(16, 12),
                BackColor = StatusGray
            };
            _statusDot.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(_statusDot.BackColor))
                {
                    e.Graphics.FillEllipse(b, 0, 0, 11, 11);
                }
            };

            _lblStatus = new Label
            {
                Text = "Iniciando...",
                ForeColor = Color.FromArgb(51, 65, 85),
                Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                AutoSize = true,
                Location = new Point(36, 9)
            };

            statusBar.Controls.Add(_statusDot);
            statusBar.Controls.Add(_lblStatus);

            _tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Padding = new Point(14, 6)
            };

            var tabAlerts = new TabPage("  Alertas en vivo  ") { BackColor = Color.FromArgb(246, 248, 250), Padding = new Padding(12) };
            var tabConfig = new TabPage("  Mi Cuenta y Conexión  ") { BackColor = Color.FromArgb(246, 248, 250), Padding = new Padding(12), AutoScroll = true };

            BuildAlertsTab(tabAlerts);
            BuildConfigTab(tabConfig);

            _tabs.TabPages.Add(tabAlerts);
            _tabs.TabPages.Add(tabConfig);

            Controls.Add(_tabs);
            Controls.Add(statusBar);
            Controls.Add(header);
        }

        private void BuildAlertsTab(TabPage tab)
        {
            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 92,
                BackColor = Color.White,
                Padding = new Padding(12)
            };

            _btnTestAlert = CreateButton("Probar alerta ($2.000)", MpBlue, Color.White, 165, 34);
            _btnTestAlert.Location = new Point(12, 12);
            _btnTestAlert.Click += (s, e) => TriggerTestPayment();

            _btnTogglePause = CreateButton("Pausar alertas", Color.FromArgb(241, 245, 249), Color.FromArgb(30, 41, 59), 130, 34);
            _btnTogglePause.Location = new Point(187, 12);
            _btnTogglePause.Click += (s, e) => TogglePause();

            _btnHideToTray = CreateButton("Dejar en 2do plano", Color.FromArgb(241, 245, 249), Color.FromArgb(30, 41, 59), 150, 34);
            _btnHideToTray.Location = new Point(327, 12);
            _btnHideToTray.Click += (s, e) => HideToTray();

            _chkVoice = new CheckBox { Text = "Anunciar con voz", AutoSize = true, Location = new Point(14, 58) };
            _chkVoice.CheckedChanged += (s, e) =>
            {
                _config.VoiceEnabled = _chkVoice.Checked;
                _config.Save();
            };

            _chkChime = new CheckBox { Text = "Sonido de aviso", AutoSize = true, Location = new Point(155, 58) };
            _chkChime.CheckedChanged += (s, e) =>
            {
                _config.ChimeEnabled = _chkChime.Checked;
                _config.Save();
            };

            _chkStartup = new CheckBox { Text = "Iniciar con Windows", AutoSize = true, Location = new Point(295, 58) };
            _chkStartup.CheckedChanged += (s, e) =>
            {
                try
                {
                    AppConfig.SetStartupEnabled(_chkStartup.Checked);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("No se pudo cambiar el inicio con Windows: " + ex.Message, "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };

            topPanel.Controls.Add(_btnTestAlert);
            topPanel.Controls.Add(_btnTogglePause);
            topPanel.Controls.Add(_btnHideToTray);
            topPanel.Controls.Add(_chkVoice);
            topPanel.Controls.Add(_chkChime);
            topPanel.Controls.Add(_chkStartup);

            var lblRecent = new Label
            {
                Text = "Últimas transferencias recibidas en esta sesión:",
                Dock = DockStyle.Top,
                Height = 28,
                TextAlign = ContentAlignment.BottomLeft,
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };

            _listPayments = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.White,
                Font = new Font("Segoe UI", 9.5f)
            };
            _listPayments.Columns.Add("Hora", 80);
            _listPayments.Columns.Add("Monto", 125);
            _listPayments.Columns.Add("Tipo", 145);
            _listPayments.Columns.Add("Cliente / Origen", 160);

            tab.Controls.Add(_listPayments);
            tab.Controls.Add(lblRecent);
            tab.Controls.Add(topPanel);
        }

        private void BuildConfigTab(TabPage tab)
        {
            // Paso 1: Clave de acceso
            var grpLicense = new GroupBox
            {
                Text = "  Paso 1: Ingresá tu Clave de Acceso  ",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(12, 10),
                Size = new Size(515, 118),
                BackColor = Color.White
            };

            var lblLicHelp = new Label
            {
                Text = "Pegá la clave que recibiste al contratar el servicio (ej: MP-7K4P-92XF):",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(71, 85, 105),
                AutoSize = true,
                Location = new Point(14, 26)
            };

            _txtLicenseKey = new TextBox
            {
                Location = new Point(14, 52),
                Width = 320,
                CharacterCasing = CharacterCasing.Upper,
                Font = new Font("Consolas", 11f, FontStyle.Bold)
            };

            _btnVerifyLicense = CreateButton("Validar clave", MpDarkBlue, Color.White, 155, 30);
            _btnVerifyLicense.Location = new Point(345, 51);
            _btnVerifyLicense.Click += async (s, e) => await VerifyLicenseAsync();

            _lblLicenseInfo = new Label
            {
                Text = "",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = StatusGreen,
                AutoSize = true,
                Location = new Point(14, 88)
            };

            grpLicense.Controls.Add(lblLicHelp);
            grpLicense.Controls.Add(_txtLicenseKey);
            grpLicense.Controls.Add(_btnVerifyLicense);
            grpLicense.Controls.Add(_lblLicenseInfo);

            // Paso 2: Conectar Mercado Pago
            var grpOAuth = new GroupBox
            {
                Text = "  Paso 2: Conectá tu cuenta de Mercado Pago  ",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(12, 138),
                Size = new Size(515, 110),
                BackColor = Color.White
            };

            _btnOAuthConnect = CreateButton("Conectar con Mercado Pago", MpBlue, Color.White, 245, 42);
            _btnOAuthConnect.Location = new Point(14, 34);
            _btnOAuthConnect.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            _btnOAuthConnect.Click += async (s, e) => await StartOAuthFlowAsync();

            var lblOAuthHint = new Label
            {
                Text = "Se abrirá tu navegador para iniciar\nsesión y autorizar de forma segura.",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(100, 116, 139),
                AutoSize = true,
                Location = new Point(272, 38)
            };

            grpOAuth.Controls.Add(_btnOAuthConnect);
            grpOAuth.Controls.Add(lblOAuthHint);

            // Paso 3: Personalizar mensaje de voz
            var grpVoice = new GroupBox
            {
                Text = "  Mensaje de voz (opcional)  ",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(12, 258),
                Size = new Size(515, 82),
                BackColor = Color.White
            };

            _txtVoiceTemplate = new TextBox
            {
                Location = new Point(14, 34),
                Width = 320,
                Font = new Font("Segoe UI", 9.5f)
            };

            _btnSaveVoice = CreateButton("Guardar y probar", Color.FromArgb(241, 245, 249), Color.FromArgb(30, 41, 59), 155, 30);
            _btnSaveVoice.Location = new Point(345, 32);
            _btnSaveVoice.Click += (s, e) =>
            {
                _config.VoiceTemplate = _txtVoiceTemplate.Text.Trim();
                if (string.IsNullOrWhiteSpace(_config.VoiceTemplate))
                {
                    _config.VoiceTemplate = "Transferencia de {monto}";
                    _txtVoiceTemplate.Text = _config.VoiceTemplate;
                }
                _config.Save();
                _notifier.AnnouncePayment(2000m, _config.VoiceTemplate, _config.ChimeEnabled, _config.VoiceEnabled);
            };

            grpVoice.Controls.Add(_txtVoiceTemplate);
            grpVoice.Controls.Add(_btnSaveVoice);

            tab.Controls.Add(grpLicense);
            tab.Controls.Add(grpOAuth);
            tab.Controls.Add(grpVoice);
        }

        private NotifyIcon BuildTrayIcon()
        {
            var menu = new ContextMenuStrip();

            var openItem = new ToolStripMenuItem("Abrir Alertas Mercado Pago");
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);
            openItem.Click += (s, e) => RestoreFromTray();

            var testItem = new ToolStripMenuItem("Probar sonido ($2.000)");
            testItem.Click += (s, e) => TriggerTestPayment();

            _trayPauseItem = new ToolStripMenuItem("Pausar alertas");
            _trayPauseItem.Click += (s, e) => TogglePause();

            var exitItem = new ToolStripMenuItem("Salir completamente");
            exitItem.Click += (s, e) =>
            {
                _allowExit = true;
                Close();
            };

            menu.Items.Add(openItem);
            menu.Items.Add(testItem);
            menu.Items.Add(_trayPauseItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            var tray = new NotifyIcon
            {
                Icon = _appIcon,
                Text = "Alertas Mercado Pago",
                ContextMenuStrip = menu,
                Visible = true
            };
            tray.DoubleClick += (s, e) => RestoreFromTray();
            return tray;
        }

        private void LoadConfigIntoUI()
        {
            _chkVoice.Checked = _config.VoiceEnabled;
            _chkChime.Checked = _config.ChimeEnabled;
            _chkStartup.Checked = AppConfig.IsStartupEnabled();

            _txtLicenseKey.Text = _config.LicenseKey;
            _txtVoiceTemplate.Text = _config.VoiceTemplate;

            bool hasLicense = !string.IsNullOrWhiteSpace(_config.LicenseKey);
            _btnOAuthConnect.Enabled = hasLicense;
            if (hasLicense && !string.IsNullOrWhiteSpace(_config.ClientName))
            {
                _lblLicenseInfo.ForeColor = StatusGreen;
                _lblLicenseInfo.Text = "Licencia activa: " + _config.ClientName;
            }

            UpdateAccountHeader();
        }

        private void UpdateAccountHeader()
        {
            if (!string.IsNullOrWhiteSpace(_config.SessionToken))
            {
                string parts = string.IsNullOrWhiteSpace(_config.ClientName) ? "" : _config.ClientName + " · ";
                string acc = string.IsNullOrWhiteSpace(_config.AccountLabel) ? "Mercado Pago" : _config.AccountLabel;
                _lblAccount.Text = parts + "MP: " + acc;
            }
            else if (!string.IsNullOrWhiteSpace(_config.ClientName))
            {
                _lblAccount.Text = _config.ClientName + " (falta conectar Mercado Pago)";
            }
            else
            {
                _lblAccount.Text = "Sin cuenta vinculada";
            }
        }

        private async System.Threading.Tasks.Task VerifyLicenseAsync()
        {
            string key = _txtLicenseKey.Text.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(key))
            {
                MessageBox.Show("Ingresá tu clave de acceso.", "Falta clave", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _btnVerifyLicense.Enabled = false;
            _btnVerifyLicense.Text = "Verificando...";
            _lblLicenseInfo.ForeColor = StatusAmber;
            _lblLicenseInfo.Text = "Verificando licencia...";

            var res = await OAuthHelper.VerifyLicenseAsync(_config.ServerUrl, key);

            _btnVerifyLicense.Enabled = true;
            _btnVerifyLicense.Text = "Validar clave";

            if (res.Ok)
            {
                _config.LicenseKey = res.LicenseKey;
                _config.ClientName = res.ClientName;
                if (!string.IsNullOrWhiteSpace(res.SessionToken))
                {
                    _config.SessionToken = res.SessionToken;
                    _config.AccountLabel = res.AccountLabel;
                }
                _config.Save();

                _lblLicenseInfo.ForeColor = StatusGreen;
                _lblLicenseInfo.Text = "✓ Licencia válida: " + res.ClientName;
                _btnOAuthConnect.Enabled = true;
                UpdateAccountHeader();

                if (!string.IsNullOrWhiteSpace(_config.SessionToken))
                {
                    _isPaused = false;
                    UpdatePauseUI();
                    _monitor.Start(_config);
                    _tabs.SelectedIndex = 0;
                    _trayIcon.ShowBalloonTip(3000, "Sesión recuperada", "Tu cuenta de Mercado Pago ya está conectada.", ToolTipIcon.Info);
                }
            }
            else
            {
                _lblLicenseInfo.ForeColor = Color.FromArgb(220, 38, 38);
                _lblLicenseInfo.Text = res.ErrorMessage;
                _btnOAuthConnect.Enabled = false;
            }
        }

        private async System.Threading.Tasks.Task StartOAuthFlowAsync()
        {
            string key = _txtLicenseKey.Text.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(key))
            {
                MessageBox.Show("Primero ingresá y validá tu clave de acceso en el Paso 1.", "Falta clave", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (_oauthCts != null) _oauthCts.Cancel();
            _oauthCts = new CancellationTokenSource(TimeSpan.FromMinutes(15));

            _btnOAuthConnect.Enabled = false;
            _btnOAuthConnect.Text = "Esperando autorización...";
            UpdateStatusUI("Completá el inicio de sesión en tu navegador...", StatusAmber);

            var result = await OAuthHelper.StartBrowserOAuthAsync(_config.ServerUrl, key, _oauthCts.Token);

            _btnOAuthConnect.Enabled = true;
            _btnOAuthConnect.Text = "Conectar con Mercado Pago";

            if (result.Success)
            {
                _config.LicenseKey = key;
                _config.SessionToken = result.SessionToken;
                _config.AccountLabel = result.AccountLabel;
                if (!string.IsNullOrWhiteSpace(result.ClientName)) _config.ClientName = result.ClientName;
                _config.Save();

                UpdateAccountHeader();
                _isPaused = false;
                UpdatePauseUI();
                _monitor.Start(_config);
                _tabs.SelectedIndex = 0;

                _trayIcon.ShowBalloonTip(3000, "Cuenta conectada", "Ya estás listo para recibir alertas de Mercado Pago.", ToolTipIcon.Info);
            }
            else
            {
                UpdateStatusUI("No se pudo conectar: " + result.ErrorMessage, StatusGray);
                MessageBox.Show("No se pudo completar la conexión con Mercado Pago.\n\nDetalle: " + result.ErrorMessage, "Error de conexión", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void TriggerTestPayment()
        {
            var testEvent = new PaymentEvent
            {
                Id = "TEST-" + DateTime.Now.Ticks,
                Amount = 2000m,
                PayerName = "Prueba de sonido",
                PaymentType = "Transferencia",
                Timestamp = DateTime.Now
            };
            HandlePaymentReceived(testEvent);
        }

        private void TogglePause()
        {
            _isPaused = !_isPaused;
            UpdatePauseUI();

            if (_isPaused)
            {
                _monitor.Stop();
                UpdateStatusUI("Alertas en pausa", StatusAmber);
            }
            else
            {
                _monitor.Start(_config);
            }
        }

        private void UpdatePauseUI()
        {
            _btnTogglePause.Text = _isPaused ? "Activar alertas" : "Pausar alertas";
            _trayPauseItem.Text = _isPaused ? "Reanudar alertas" : "Pausar alertas";
        }

        private void HandleStatusChanged(string text, bool connected)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => HandleStatusChanged(text, connected)));
                return;
            }

            if (_isPaused)
            {
                UpdateStatusUI("Alertas en pausa", StatusAmber);
                return;
            }

            UpdateStatusUI(text, connected ? StatusGreen : StatusAmber);
        }

        private void UpdateStatusUI(string text, Color dotColor)
        {
            _lblStatus.Text = text;
            _statusDot.BackColor = dotColor;
            _statusDot.Invalidate();
            string trayTip = "Alertas MP: " + text;
            _trayIcon.Text = trayTip.Length > 63 ? trayTip.Substring(0, 63) : trayTip;
        }

        private void HandlePaymentReceived(PaymentEvent ev)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => HandlePaymentReceived(ev)));
                return;
            }

            string amountDisplay = SpeechNotifier.FormatAmountDisplay(ev.Amount);

            var item = new ListViewItem(ev.Timestamp.ToString("HH:mm:ss"));
            item.SubItems.Add(amountDisplay);
            item.SubItems.Add(string.IsNullOrWhiteSpace(ev.PaymentType) ? "Transferencia" : ev.PaymentType);
            item.SubItems.Add(string.IsNullOrWhiteSpace(ev.PayerName) ? "Cliente" : ev.PayerName);
            _listPayments.Items.Insert(0, item);

            if (_listPayments.Items.Count > 50)
            {
                _listPayments.Items.RemoveAt(_listPayments.Items.Count - 1);
            }

            _notifier.AnnouncePayment(ev.Amount, _config.VoiceTemplate, _config.ChimeEnabled, _config.VoiceEnabled);

            string body = "Recibiste " + amountDisplay;
            if (!string.IsNullOrWhiteSpace(ev.PayerName) && ev.PayerName != "Cliente")
            {
                body += " de " + ev.PayerName;
            }
            _trayIcon.ShowBalloonTip(5000, "Transferencia recibida - Mercado Pago", body, ToolTipIcon.Info);
        }

        private void HideToTray()
        {
            Hide();
            ShowInTaskbar = false;
            if (!_shownTrayHint)
            {
                _shownTrayHint = true;
                _trayIcon.ShowBalloonTip(
                    3000,
                    "Alertas Mercado Pago",
                    "La aplicación sigue activa en segundo plano (al lado del reloj).",
                    ToolTipIcon.Info
                );
            }
        }

        private void RestoreFromTray()
        {
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            if (_oauthCts != null) _oauthCts.Cancel();
            _monitor.Dispose();
            _notifier.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            base.OnFormClosing(e);
        }

        private static Button CreateButton(string text, Color bg, Color fg, int width, int height)
        {
            var btn = new Button
            {
                Text = text,
                BackColor = bg,
                ForeColor = fg,
                FlatStyle = FlatStyle.Flat,
                Size = new Size(width, height),
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            btn.FlatAppearance.BorderSize = bg == MpBlue || bg == MpDarkBlue ? 0 : 1;
            return btn;
        }

        private static Icon CreateAppIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var brush = new SolidBrush(MpBlue))
                {
                    g.FillEllipse(brush, 1, 1, 30, 30);
                }
                using (var font = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("$", font, Brushes.White, new RectangleF(0, 1, 32, 30), sf);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }
}

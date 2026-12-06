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
        private Label _lblAccount;
        private StatusPill _statusPill;
        private Label _lblStatusDetail;

        // Custom Navigation
        private Button _navAlerts;
        private Button _navConfig;
        private Panel _navIndicator;
        private Panel _panelAlerts;
        private Panel _panelConfig;

        // View 1: Alertas
        private RoundedButton _btnTestAlert;
        private RoundedButton _btnTogglePause;
        private RoundedButton _btnHideToTray;
        private RoundedButton _btnClearList;
        private CheckBox _chkVoice;
        private CheckBox _chkChime;
        private CheckBox _chkStartup;
        private Label _lblListSummary;
        private ModernPaymentList _paymentList;

        // View 2: Mi Cuenta y Conexion
        private TextBox _txtLicenseKey;
        private RoundedButton _btnVerifyLicense;
        private Label _lblLicenseInfo;
        private RoundedButton _btnOAuthConnect;
        private RoundedButton _btnMobileLink;
        private RoundedButton _btnDisconnect;
        private Label _lblOAuthHint;
        private TextBox _txtVoiceTemplate;
        private RoundedButton _btnSaveVoice;
        private RoundedButton _btnCheckUpdate;
        private Label _lblVersion;

        // Tray menu item
        private ToolStripMenuItem _trayPauseItem;

        private static readonly Color NavyDark = Color.FromArgb(15, 23, 42);
        private static readonly Color MpBlue = Color.FromArgb(0, 158, 227);
        private static readonly Color MpBlueHover = Color.FromArgb(0, 134, 196);
        private static readonly Color CanvasBg = Color.FromArgb(241, 245, 249);
        private static readonly Color StatusGreen = Color.FromArgb(16, 185, 129);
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
            Size = new Size(640, 580);
            MinimumSize = new Size(580, 520);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = CanvasBg;
            Font = new Font("Segoe UI", 9.5f);

            BuildUI();
            _trayIcon = BuildTrayIcon();

            _monitor.OnStatusChanged += HandleStatusChanged;
            _monitor.OnPaymentReceived += HandlePaymentReceived;

            LoadConfigIntoUI();

            bool hasSession = !string.IsNullOrWhiteSpace(_config.SessionToken);
            if (hasSession)
            {
                SelectTab(0);
                _monitor.Start(_config);
            }
            else
            {
                SelectTab(1);
                UpdateStatusUI("Sin conectar", "Ingresá tu clave de acceso y conectá tu cuenta de Mercado Pago", StatusGray, false);
            }

            if (startMinimized && hasSession)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
                Load += (s, e) => Hide();
            }

            // Chequear actualizaciones en segundo plano unos segundos despues de abrir
            Load += async (s, e) =>
            {
                await System.Threading.Tasks.Task.Delay(4000);
                if (!IsDisposed) await CheckForUpdatesAsync(true);
            };
        }

        private void BuildUI()
        {
            // 1. HEADER OSCURO MODERNO CON LOGO Y HEALTHCHECK PILL
            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 78,
                BackColor = NavyDark
            };
            header.Paint += (s, e) =>
            {
                if (header.ClientRectangle.Width <= 0 || header.ClientRectangle.Height <= 0) return;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var grad = new LinearGradientBrush(header.ClientRectangle, Color.FromArgb(15, 23, 42), Color.FromArgb(30, 41, 59), 15f))
                {
                    g.FillRectangle(grad, header.ClientRectangle);
                }
                // Logo circular azul con $
                var logoRect = new Rectangle(18, 18, 42, 42);
                using (var logoBrush = new LinearGradientBrush(logoRect, Color.FromArgb(0, 180, 255), Color.FromArgb(0, 132, 194), 45f))
                using (var font = new Font("Segoe UI", 19f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillEllipse(logoBrush, logoRect);
                    g.DrawString("$", font, Brushes.White, logoRect, sf);
                }
            };

            var lblTitle = new Label
            {
                Text = "Alertas Mercado Pago",
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 13.5f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(72, 16)
            };

            _lblAccount = new Label
            {
                Text = "Sin cuenta vinculada",
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 9f),
                AutoSize = true,
                Location = new Point(73, 42)
            };

            _statusPill = new StatusPill
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(header.Width - 185, 24)
            };

            header.Resize += (s, e) =>
            {
                _statusPill.Location = new Point(header.Width - _statusPill.Width - 18, 25);
            };

            header.Controls.Add(lblTitle);
            header.Controls.Add(_lblAccount);
            header.Controls.Add(_statusPill);

            // 2. BARRA DE NAVEGACION LIMPIA + SUB-ESTADO
            var navBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = Color.White
            };
            navBar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(226, 232, 240)))
                {
                    e.Graphics.DrawLine(pen, 0, navBar.Height - 1, navBar.Width, navBar.Height - 1);
                }
            };

            _navAlerts = CreateNavButton("Alertas en vivo", 16, 135);
            _navAlerts.Click += (s, e) => SelectTab(0);

            _navConfig = CreateNavButton("Mi Cuenta y Conexión", 156, 170);
            _navConfig.Click += (s, e) => SelectTab(1);

            _navIndicator = new Panel
            {
                Height = 3,
                BackColor = MpBlue,
                Location = new Point(16, 43),
                Width = 135
            };

            _lblStatusDetail = new Label
            {
                Text = "",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleRight,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(335, 0),
                Size = new Size(280, 44)
            };
            navBar.Resize += (s, e) =>
            {
                _lblStatusDetail.Location = new Point(335, 0);
                _lblStatusDetail.Width = Math.Max(100, navBar.Width - 353);
            };

            navBar.Controls.Add(_navAlerts);
            navBar.Controls.Add(_navConfig);
            navBar.Controls.Add(_navIndicator);
            navBar.Controls.Add(_lblStatusDetail);

            // 3. CONTENEDOR PRINCIPAL
            var bodyHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = CanvasBg,
                Padding = new Padding(18, 16, 18, 16)
            };

            _panelAlerts = new Panel { Dock = DockStyle.Fill, BackColor = CanvasBg };
            _panelConfig = new Panel { Dock = DockStyle.Fill, BackColor = CanvasBg, AutoScroll = true, Visible = false };

            BuildAlertsView(_panelAlerts);
            BuildConfigView(_panelConfig);

            bodyHost.Controls.Add(_panelAlerts);
            bodyHost.Controls.Add(_panelConfig);

            Controls.Add(bodyHost);
            Controls.Add(navBar);
            Controls.Add(header);
        }

        private void BuildAlertsView(Panel host)
        {
            // Tarjeta de controles rapidos
            var controlsCard = new RoundedCard
            {
                Dock = DockStyle.Top,
                Height = 104,
                Padding = new Padding(16)
            };

            _btnTestAlert = new RoundedButton
            {
                Text = "Probar alerta ($22.222)",
                FillColor = MpBlue,
                HoverColor = MpBlueHover,
                ForeColor = Color.White,
                Size = new Size(188, 38),
                Location = new Point(16, 14)
            };
            _btnTestAlert.Click += (s, e) => TriggerTestPayment();

            _btnTogglePause = new RoundedButton
            {
                Text = "Pausar alertas",
                FillColor = Color.FromArgb(248, 250, 252),
                HoverColor = Color.FromArgb(241, 245, 249),
                BorderColor = Color.FromArgb(203, 213, 225),
                ForeColor = Color.FromArgb(30, 41, 59),
                Size = new Size(136, 38),
                Location = new Point(208, 14)
            };
            _btnTogglePause.Click += (s, e) => TogglePause();

            _btnHideToTray = new RoundedButton
            {
                Text = "Minimizar al reloj",
                FillColor = Color.FromArgb(248, 250, 252),
                HoverColor = Color.FromArgb(241, 245, 249),
                BorderColor = Color.FromArgb(203, 213, 225),
                ForeColor = Color.FromArgb(30, 41, 59),
                Size = new Size(150, 38),
                Location = new Point(354, 14)
            };
            _btnHideToTray.Click += (s, e) => HideToTray();

            _chkVoice = new CheckBox
            {
                Text = "Anunciar con voz",
                AutoSize = true,
                ForeColor = Color.FromArgb(51, 65, 85),
                BackColor = Color.White,
                Location = new Point(18, 66)
            };
            _chkVoice.CheckedChanged += (s, e) =>
            {
                _config.VoiceEnabled = _chkVoice.Checked;
                _config.Save();
            };

            _chkChime = new CheckBox
            {
                Text = "Sonido de aviso",
                AutoSize = true,
                ForeColor = Color.FromArgb(51, 65, 85),
                BackColor = Color.White,
                Location = new Point(165, 66)
            };
            _chkChime.CheckedChanged += (s, e) =>
            {
                _config.ChimeEnabled = _chkChime.Checked;
                _config.Save();
            };

            _chkStartup = new CheckBox
            {
                Text = "Iniciar con Windows",
                AutoSize = true,
                ForeColor = Color.FromArgb(51, 65, 85),
                BackColor = Color.White,
                Location = new Point(310, 66)
            };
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

            controlsCard.Controls.Add(_btnTestAlert);
            controlsCard.Controls.Add(_btnTogglePause);
            controlsCard.Controls.Add(_btnHideToTray);
            controlsCard.Controls.Add(_chkVoice);
            controlsCard.Controls.Add(_chkChime);
            controlsCard.Controls.Add(_chkStartup);

            // Cabecera del listado + resumen + boton Limpiar
            var listHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 42,
                BackColor = CanvasBg
            };

            var lblRecent = new Label
            {
                Text = "Transferencias recibidas",
                ForeColor = Color.FromArgb(15, 23, 42),
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(2, 14)
            };

            _lblListSummary = new Label
            {
                Text = "0 cobros · $ 0,00",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
                AutoSize = true,
                Location = new Point(185, 16)
            };

            _btnClearList = new RoundedButton
            {
                Text = "Limpiar lista",
                FillColor = Color.White,
                HoverColor = Color.FromArgb(254, 242, 242),
                BorderColor = Color.FromArgb(226, 232, 240),
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                BorderRadius = 7,
                Size = new Size(98, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(listHeader.Width - 100, 10)
            };
            listHeader.Resize += (s, e) =>
            {
                _btnClearList.Location = new Point(listHeader.Width - _btnClearList.Width - 2, 10);
            };
            _btnClearList.Click += (s, e) =>
            {
                _paymentList.ClearPayments();
                UpdateListSummary();
            };

            listHeader.Controls.Add(lblRecent);
            listHeader.Controls.Add(_lblListSummary);
            listHeader.Controls.Add(_btnClearList);

            // Listado moderno de tarjetas
            _paymentList = new ModernPaymentList
            {
                Dock = DockStyle.Fill
            };

            host.Controls.Add(_paymentList);
            host.Controls.Add(listHeader);
            host.Controls.Add(controlsCard);
        }

        private void BuildConfigView(Panel host)
        {
            // Paso 1: Clave de acceso
            var cardLicense = new RoundedCard
            {
                Location = new Point(0, 0),
                Size = new Size(582, 132),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            var lblStep1 = new Label
            {
                Text = "1. Clave de acceso (Suscripción)",
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                BackColor = Color.White,
                AutoSize = true,
                Location = new Point(18, 14)
            };

            var lblLicHelp = new Label
            {
                Text = "Pegá la clave que recibiste al contratar el servicio (ej: MP-7K4P-92XF):",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(100, 116, 139),
                BackColor = Color.White,
                AutoSize = true,
                Location = new Point(18, 38)
            };

            _txtLicenseKey = new TextBox
            {
                Location = new Point(18, 64),
                Width = 365,
                CharacterCasing = CharacterCasing.Upper,
                Font = new Font("Consolas", 11.5f, FontStyle.Bold),
                BorderStyle = BorderStyle.FixedSingle
            };

            _btnVerifyLicense = new RoundedButton
            {
                Text = "Validar clave",
                FillColor = NavyDark,
                HoverColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.White,
                Size = new Size(160, 32),
                Location = new Point(396, 62)
            };
            _btnVerifyLicense.Click += async (s, e) => await VerifyLicenseAsync();

            _lblLicenseInfo = new Label
            {
                Text = "",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = StatusGreen,
                BackColor = Color.White,
                AutoSize = true,
                Location = new Point(18, 102)
            };

            cardLicense.Controls.Add(lblStep1);
            cardLicense.Controls.Add(lblLicHelp);
            cardLicense.Controls.Add(_txtLicenseKey);
            cardLicense.Controls.Add(_btnVerifyLicense);
            cardLicense.Controls.Add(_lblLicenseInfo);

            // Paso 2: Conectar Mercado Pago
            var cardOAuth = new RoundedCard
            {
                Location = new Point(0, 146),
                Size = new Size(582, 134),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            var lblStep2 = new Label
            {
                Text = "2. Vincular cuenta de Mercado Pago",
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                BackColor = Color.White,
                AutoSize = true,
                Location = new Point(18, 14)
            };

            _btnOAuthConnect = new RoundedButton
            {
                Text = "Conectar en esta PC",
                FillColor = MpBlue,
                HoverColor = MpBlueHover,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Size = new Size(185, 40),
                Location = new Point(18, 46)
            };
            _btnOAuthConnect.Click += async (s, e) => await StartOAuthFlowAsync();

            _btnMobileLink = new RoundedButton
            {
                Text = "Vincular desde celular",
                FillColor = Color.FromArgb(248, 250, 252),
                HoverColor = Color.FromArgb(241, 245, 249),
                BorderColor = Color.FromArgb(203, 213, 225),
                ForeColor = Color.FromArgb(15, 23, 42),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Size = new Size(185, 40),
                Location = new Point(213, 46)
            };
            _btnMobileLink.Click += async (s, e) => await StartMobileLinkWaitAsync();

            _btnDisconnect = new RoundedButton
            {
                Text = "Desconectar",
                FillColor = Color.FromArgb(254, 242, 242),
                HoverColor = Color.FromArgb(254, 226, 226),
                BorderColor = Color.FromArgb(254, 202, 202),
                ForeColor = Color.FromArgb(185, 28, 28),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Size = new Size(148, 40),
                Location = new Point(408, 46)
            };
            _btnDisconnect.Click += (s, e) => DisconnectLocalSession();

            _lblOAuthHint = new Label
            {
                Text = "Usá \"Vincular desde celular\" para autorizar desde el teléfono del dueño sin abrir Mercado Pago en esta PC.",
                Font = new Font("Segoe UI", 8.2f),
                ForeColor = Color.FromArgb(100, 116, 139),
                BackColor = Color.White,
                AutoSize = true,
                Location = new Point(18, 96)
            };

            cardOAuth.Controls.Add(lblStep2);
            cardOAuth.Controls.Add(_btnOAuthConnect);
            cardOAuth.Controls.Add(_btnMobileLink);
            cardOAuth.Controls.Add(_btnDisconnect);
            cardOAuth.Controls.Add(_lblOAuthHint);

            // Paso 3: Personalizar frase de voz
            var cardVoice = new RoundedCard
            {
                Location = new Point(0, 294),
                Size = new Size(582, 102),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            var lblStep3 = new Label
            {
                Text = "3. Frase de voz personalizada (usá {monto})",
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                BackColor = Color.White,
                AutoSize = true,
                Location = new Point(18, 14)
            };

            _txtVoiceTemplate = new TextBox
            {
                Location = new Point(18, 48),
                Width = 365,
                Font = new Font("Segoe UI", 10f),
                BorderStyle = BorderStyle.FixedSingle
            };

            _btnSaveVoice = new RoundedButton
            {
                Text = "Guardar y probar",
                FillColor = Color.FromArgb(248, 250, 252),
                HoverColor = Color.FromArgb(241, 245, 249),
                BorderColor = Color.FromArgb(203, 213, 225),
                ForeColor = Color.FromArgb(30, 41, 59),
                Size = new Size(160, 32),
                Location = new Point(396, 46)
            };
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

            cardVoice.Controls.Add(lblStep3);
            cardVoice.Controls.Add(_txtVoiceTemplate);
            cardVoice.Controls.Add(_btnSaveVoice);

            // Actualizaciones y version
            var cardUpdate = new RoundedCard
            {
                Location = new Point(0, 410),
                Size = new Size(582, 66),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _lblVersion = new Label
            {
                Text = "Versión instalada: v" + AppConfig.AppVersion,
                Font = new Font("Segoe UI", 9f),
                ForeColor = Color.FromArgb(71, 85, 105),
                BackColor = Color.White,
                AutoSize = true,
                Location = new Point(18, 24)
            };

            _btnCheckUpdate = new RoundedButton
            {
                Text = "Buscar actualización",
                FillColor = Color.FromArgb(248, 250, 252),
                HoverColor = Color.FromArgb(241, 245, 249),
                BorderColor = Color.FromArgb(203, 213, 225),
                ForeColor = NavyDark,
                Size = new Size(165, 34),
                Location = new Point(391, 16)
            };
            _btnCheckUpdate.Click += async (s, e) => await CheckForUpdatesAsync(false);

            cardUpdate.Controls.Add(_lblVersion);
            cardUpdate.Controls.Add(_btnCheckUpdate);

            host.Controls.Add(cardLicense);
            host.Controls.Add(cardOAuth);
            host.Controls.Add(cardVoice);
            host.Controls.Add(cardUpdate);
        }

        private Button CreateNavButton(string text, int x, int width)
        {
            var btn = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Location = new Point(x, 0),
                Size = new Size(width, 43),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(248, 250, 252);
            return btn;
        }

        private void SelectTab(int index)
        {
            bool isAlerts = index == 0;
            _panelAlerts.Visible = isAlerts;
            _panelConfig.Visible = !isAlerts;

            _navAlerts.ForeColor = isAlerts ? MpBlue : Color.FromArgb(100, 116, 139);
            _navConfig.ForeColor = !isAlerts ? MpBlue : Color.FromArgb(100, 116, 139);

            _navIndicator.Location = isAlerts ? new Point(_navAlerts.Left, 43) : new Point(_navConfig.Left, 43);
            _navIndicator.Width = isAlerts ? _navAlerts.Width : _navConfig.Width;
        }

        private NotifyIcon BuildTrayIcon()
        {
            var menu = new ContextMenuStrip();

            var openItem = new ToolStripMenuItem("Abrir Alertas Mercado Pago");
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);
            openItem.Click += (s, e) => RestoreFromTray();

            var testItem = new ToolStripMenuItem("Probar sonido ($22.222)");
            testItem.Click += (s, e) => TriggerTestPayment();

            _trayPauseItem = new ToolStripMenuItem("Pausar alertas");
            _trayPauseItem.Click += (s, e) => TogglePause();

            var updateItem = new ToolStripMenuItem("Buscar actualización");
            updateItem.Click += async (s, e) => await CheckForUpdatesAsync(false);

            var exitItem = new ToolStripMenuItem("Salir completamente");
            exitItem.Click += (s, e) =>
            {
                _allowExit = true;
                Close();
            };

            menu.Items.Add(openItem);
            menu.Items.Add(testItem);
            menu.Items.Add(_trayPauseItem);
            menu.Items.Add(updateItem);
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
            _btnMobileLink.Enabled = hasLicense;
            _btnDisconnect.Enabled = !string.IsNullOrWhiteSpace(_config.SessionToken);
            if (hasLicense && !string.IsNullOrWhiteSpace(_config.ClientName))
            {
                _lblLicenseInfo.ForeColor = StatusGreen;
                _lblLicenseInfo.Text = "✓ Licencia activa: " + _config.ClientName;
            }

            UpdateAccountHeader();
            UpdateListSummary();
        }

        private void UpdateAccountHeader()
        {
            if (_btnDisconnect != null)
            {
                _btnDisconnect.Enabled = !string.IsNullOrWhiteSpace(_config.SessionToken);
            }
            if (!string.IsNullOrWhiteSpace(_config.SessionToken))
            {
                string parts = string.IsNullOrWhiteSpace(_config.ClientName) ? "" : _config.ClientName + "  ·  ";
                string acc = string.IsNullOrWhiteSpace(_config.AccountLabel) ? "Mercado Pago" : _config.AccountLabel;
                _lblAccount.Text = parts + "MP: " + acc;
            }
            else if (!string.IsNullOrWhiteSpace(_config.ClientName))
            {
                _lblAccount.Text = _config.ClientName + " · Falta conectar Mercado Pago";
            }
            else
            {
                _lblAccount.Text = "Sin cuenta vinculada";
            }
        }

        private void UpdateListSummary()
        {
            int n = _paymentList.Count;
            string word = n == 1 ? "cobro" : "cobros";
            _lblListSummary.Text = n + " " + word + "  ·  Total: " + SpeechNotifier.FormatAmountDisplay(_paymentList.TotalAmount);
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
                _btnMobileLink.Enabled = true;
                UpdateAccountHeader();

                if (!string.IsNullOrWhiteSpace(_config.SessionToken))
                {
                    _isPaused = false;
                    UpdatePauseUI();
                    _monitor.Start(_config);
                    SelectTab(0);
                    _trayIcon.ShowBalloonTip(3000, "Sesión recuperada", "Tu cuenta de Mercado Pago ya está conectada.", ToolTipIcon.Info);
                }
            }
            else
            {
                _lblLicenseInfo.ForeColor = Color.FromArgb(220, 38, 38);
                _lblLicenseInfo.Text = res.ErrorMessage;
                _btnOAuthConnect.Enabled = false;
                _btnMobileLink.Enabled = false;
            }
        }

        private void DisconnectLocalSession()
        {
            if (MessageBox.Show(
                "¿Desconectar la cuenta de Mercado Pago en esta computadora?\n\n(Tu clave de acceso seguirá guardada para que puedas volver a vincularla desde la PC o el celular).",
                "Desconectar cuenta",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question
            ) != DialogResult.Yes)
            {
                return;
            }

            if (_oauthCts != null) _oauthCts.Cancel();
            _monitor.Stop();
            _config.SessionToken = "";
            _config.AccountLabel = "";
            _config.Save();

            UpdateAccountHeader();
            UpdateStatusUI("Sin conectar", "Cuenta desconectada. Podés volver a vincularla en el Paso 2.", StatusGray, false);
        }

        private async System.Threading.Tasks.Task StartMobileLinkWaitAsync()
        {
            string key = _txtLicenseKey.Text.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(key))
            {
                MessageBox.Show("Primero ingresá y validá tu clave de acceso en el Paso 1.", "Falta clave", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string mobileUrl = _config.ServerUrl.TrimEnd('/') + "/vincular/" + Uri.EscapeDataString(key);

            if (_oauthCts != null) _oauthCts.Cancel();
            _oauthCts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            var ct = _oauthCts.Token;

            using (var qrDialog = new Form())
            {
                qrDialog.Text = "Vincular desde el celular";
                qrDialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                qrDialog.MaximizeBox = false;
                qrDialog.MinimizeBox = false;
                qrDialog.StartPosition = FormStartPosition.CenterParent;
                qrDialog.Size = new Size(390, 470);
                qrDialog.BackColor = Color.White;
                qrDialog.Font = new Font("Segoe UI", 9.5f);

                var lblHead = new Label
                {
                    Text = "Escaneá el QR con tu celular",
                    Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                    ForeColor = NavyDark,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Dock = DockStyle.Top,
                    Height = 42,
                    Padding = new Padding(0, 14, 0, 0)
                };

                var lblSub = new Label
                {
                    Text = "Apuntá la cámara de tu teléfono para autorizar\nMercado Pago sin abrir tu cuenta en esta PC.",
                    Font = new Font("Segoe UI", 8.8f),
                    ForeColor = Color.FromArgb(100, 116, 139),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Dock = DockStyle.Top,
                    Height = 42
                };

                var picQr = new PictureBox
                {
                    Size = new Size(230, 230),
                    Location = new Point(72, 94),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    BackColor = Color.FromArgb(248, 250, 252),
                    BorderStyle = BorderStyle.FixedSingle
                };

                var lblWaiting = new Label
                {
                    Text = "Generando código QR...",
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    ForeColor = MpBlue,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Location = new Point(16, 336),
                    Size = new Size(342, 24)
                };

                var btnCopy = new RoundedButton
                {
                    Text = "Copiar link",
                    FillColor = Color.FromArgb(248, 250, 252),
                    HoverColor = Color.FromArgb(241, 245, 249),
                    BorderColor = Color.FromArgb(203, 213, 225),
                    ForeColor = NavyDark,
                    Size = new Size(155, 36),
                    Location = new Point(26, 374)
                };
                btnCopy.Click += (s, e) =>
                {
                    try
                    {
                        Clipboard.SetText(mobileUrl);
                        btnCopy.Text = "✓ Link copiado";
                    }
                    catch { }
                };

                var btnCancel = new RoundedButton
                {
                    Text = "Cancelar",
                    FillColor = Color.FromArgb(241, 245, 249),
                    HoverColor = Color.FromArgb(226, 232, 240),
                    ForeColor = Color.FromArgb(71, 85, 105),
                    Size = new Size(155, 36),
                    Location = new Point(193, 374)
                };
                btnCancel.Click += (s, e) =>
                {
                    _oauthCts.Cancel();
                    qrDialog.Close();
                };

                qrDialog.Controls.Add(lblWaiting);
                qrDialog.Controls.Add(picQr);
                qrDialog.Controls.Add(btnCopy);
                qrDialog.Controls.Add(btnCancel);
                qrDialog.Controls.Add(lblSub);
                qrDialog.Controls.Add(lblHead);

                qrDialog.FormClosed += (s, e) =>
                {
                    try { _oauthCts.Cancel(); } catch { }
                };

                LicenseVerifyResult linkedResult = null;

                qrDialog.Shown += async (s, e) =>
                {
                    // 1. Descargar imagen QR en segundo plano
                    try
                    {
                        string qrApiUrl = "https://api.qrserver.com/v1/create-qr-code/?size=240x240&margin=10&data=" + Uri.EscapeDataString(mobileUrl);
                        using (var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                        {
                            byte[] imgBytes = await http.GetByteArrayAsync(qrApiUrl);
                            if (!qrDialog.IsDisposed)
                            {
                                using (var ms = new System.IO.MemoryStream(imgBytes))
                                using (var tmp = Image.FromStream(ms))
                                {
                                    picQr.Image = new Bitmap(tmp);
                                }
                                lblWaiting.Text = "Esperando autorización desde el celular...";
                            }
                        }
                    }
                    catch
                    {
                        if (!qrDialog.IsDisposed)
                        {
                            lblWaiting.ForeColor = StatusAmber;
                            lblWaiting.Text = "No se pudo cargar el QR. Usá \"Copiar link\".";
                        }
                    }

                    // 2. Esperar hasta que el dueño autorice en el celular
                    try
                    {
                        while (!ct.IsCancellationRequested && !qrDialog.IsDisposed)
                        {
                            var res = await OAuthHelper.VerifyLicenseAsync(_config.ServerUrl, key);
                            if (res.Ok && !string.IsNullOrWhiteSpace(res.SessionToken))
                            {
                                linkedResult = res;
                                if (!qrDialog.IsDisposed)
                                {
                                    qrDialog.DialogResult = DialogResult.OK;
                                    qrDialog.Close();
                                }
                                break;
                            }
                            await System.Threading.Tasks.Task.Delay(2500, ct);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Cerrado o cancelado
                    }
                };

                qrDialog.ShowDialog(this);

                if (linkedResult != null)
                {
                    _config.LicenseKey = linkedResult.LicenseKey;
                    _config.ClientName = linkedResult.ClientName;
                    _config.SessionToken = linkedResult.SessionToken;
                    _config.AccountLabel = linkedResult.AccountLabel;
                    _config.Save();

                    UpdateAccountHeader();
                    _isPaused = false;
                    UpdatePauseUI();
                    _monitor.Start(_config);
                    SelectTab(0);
                    _trayIcon.ShowBalloonTip(3000, "Cuenta vinculada desde celular", "Ya estás listo para recibir alertas de Mercado Pago.", ToolTipIcon.Info);
                }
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
            UpdateStatusUI("Autorizando...", "Completá el inicio de sesión en tu navegador", StatusAmber, false);

            var result = await OAuthHelper.StartBrowserOAuthAsync(_config.ServerUrl, key, _oauthCts.Token);

            _btnOAuthConnect.Enabled = true;
            _btnOAuthConnect.Text = "Conectar en esta PC";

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
                SelectTab(0);

                _trayIcon.ShowBalloonTip(3000, "Cuenta conectada", "Ya estás listo para recibir alertas de Mercado Pago.", ToolTipIcon.Info);
            }
            else
            {
                UpdateStatusUI("Sin conectar", result.ErrorMessage, StatusGray, false);
                MessageBox.Show("No se pudo completar la conexión con Mercado Pago.\n\nDetalle: " + result.ErrorMessage, "Error de conexión", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private async System.Threading.Tasks.Task CheckForUpdatesAsync(bool silent)
        {
            if (_btnCheckUpdate != null)
            {
                _btnCheckUpdate.Enabled = false;
                _btnCheckUpdate.Text = "Buscando...";
            }

            var info = await Updater.CheckForUpdateAsync(_config.ServerUrl);

            if (!IsDisposed && _btnCheckUpdate != null)
            {
                _btnCheckUpdate.Enabled = true;
                _btnCheckUpdate.Text = "Buscar actualización";
            }

            if (IsDisposed) return;

            if (!string.IsNullOrWhiteSpace(info.Error))
            {
                if (!silent)
                {
                    MessageBox.Show("No se pudo comprobar si hay actualizaciones:\n" + info.Error, "Actualizaciones", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }

            if (!info.HasUpdate)
            {
                if (!silent)
                {
                    MessageBox.Show("Ya tenés la última versión instalada (v" + AppConfig.AppVersion + ").", "Actualizaciones", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }

            string msg = "Hay una nueva versión disponible: v" + info.LatestVersion + " (actual: v" + AppConfig.AppVersion + ").";
            if (!string.IsNullOrWhiteSpace(info.Notes))
            {
                msg += "\n\nNovedades:\n" + info.Notes;
            }
            msg += "\n\n¿Querés actualizar ahora? La aplicación se reiniciará sola en 2 segundos sin perder tu configuración.";

            if (MessageBox.Show(msg, "Nueva actualización disponible", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                if (_btnCheckUpdate != null)
                {
                    _btnCheckUpdate.Enabled = false;
                    _btnCheckUpdate.Text = "Descargando...";
                }

                string err = await Updater.DownloadAndApplyUpdateAsync(info.DownloadUrl);
                if (err != null)
                {
                    if (!IsDisposed && _btnCheckUpdate != null)
                    {
                        _btnCheckUpdate.Enabled = true;
                        _btnCheckUpdate.Text = "Buscar actualización";
                    }
                    MessageBox.Show("No se pudo descargar la actualización:\n" + err, "Error al actualizar", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                _allowExit = true;
                Close();
            }
        }

        private void TriggerTestPayment()
        {
            var testEvent = new PaymentEvent
            {
                Id = "TEST-" + DateTime.Now.Ticks,
                Amount = 22222m,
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
                UpdateStatusUI("En pausa", "Alertas pausadas manualmente", StatusAmber, false);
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
                UpdateStatusUI("En pausa", "Alertas pausadas manualmente", StatusAmber, false);
                return;
            }

            if (connected)
            {
                UpdateStatusUI("En vivo", "Conectado en tiempo real", StatusGreen, true);
            }
            else
            {
                string shortLabel = text.Contains("Suscripción") ? "Suscripción inactiva" : "Reconectando...";
                UpdateStatusUI(shortLabel, text, StatusAmber, false);
            }
        }

        private void UpdateStatusUI(string pillText, string detailText, Color dotColor, bool isOnline)
        {
            Color pillBg = isOnline
                ? Color.FromArgb(6, 78, 59)
                : dotColor == StatusAmber
                    ? Color.FromArgb(120, 53, 15)
                    : Color.FromArgb(51, 65, 85);

            Color pillFg = isOnline
                ? Color.FromArgb(167, 243, 208)
                : dotColor == StatusAmber
                    ? Color.FromArgb(254, 243, 199)
                    : Color.FromArgb(203, 213, 225);

            _statusPill.SetState(pillText, dotColor, pillBg, pillFg);
            if (_statusPill.Parent != null)
            {
                _statusPill.Location = new Point(_statusPill.Parent.Width - _statusPill.Width - 18, 25);
            }

            _lblStatusDetail.Text = detailText;
            string trayTip = "Alertas MP · " + pillText;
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

            _paymentList.AddPayment(ev);
            UpdateListSummary();

            string amountDisplay = SpeechNotifier.FormatAmountDisplay(ev.Amount);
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

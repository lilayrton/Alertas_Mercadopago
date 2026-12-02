using System;
using System.IO;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AlertasMP
{
    public class AppConfig
    {
        // Si compilas el .exe para repartir a clientes con tu servidor ya publicado,
        // cambia esta constante por tu URL publica (ej: "https://tu-app.onrender.com").
        public const string DefaultServerUrl = "http://localhost:3000";

        // "direct" (Access Token local) o "server" (OAuth + Webhooks via mini-servidor)
        public string Mode { get; set; }
        public string AccessToken { get; set; }
        public string ServerUrl { get; set; }
        public string SessionToken { get; set; }
        public string AccountLabel { get; set; }
        public int PollIntervalSeconds { get; set; }
        public bool VoiceEnabled { get; set; }
        public bool ChimeEnabled { get; set; }
        public string VoiceTemplate { get; set; }
        public bool StartMinimized { get; set; }

        public AppConfig()
        {
            Mode = "direct";
            AccessToken = "";
            ServerUrl = DefaultServerUrl;
            SessionToken = "";
            AccountLabel = "";
            PollIntervalSeconds = 4;
            VoiceEnabled = true;
            ChimeEnabled = true;
            VoiceTemplate = "Transferencia de {monto}";
            StartMinimized = false;
        }

        private static string ConfigDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "AlertasMP"
                );
            }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(ConfigDir, "config.json"); }
        }

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var serializer = new JavaScriptSerializer();
                    var cfg = serializer.Deserialize<AppConfig>(json);
                    if (cfg != null)
                    {
                        if (cfg.PollIntervalSeconds < 2) cfg.PollIntervalSeconds = 4;
                        if (string.IsNullOrWhiteSpace(cfg.ServerUrl)) cfg.ServerUrl = DefaultServerUrl;
                        if (string.IsNullOrWhiteSpace(cfg.VoiceTemplate)) cfg.VoiceTemplate = "Transferencia de {monto}";
                        if (cfg.Mode != "direct" && cfg.Mode != "server") cfg.Mode = "direct";
                        return cfg;
                    }
                }
            }
            catch
            {
                // Si el archivo esta corrupto, usamos valores por defecto.
            }
            return new AppConfig();
        }

        public void Save()
        {
            Directory.CreateDirectory(ConfigDir);
            var serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(this);
            File.WriteAllText(ConfigPath, json);
        }

        private const string StartupRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupAppName = "AlertasMercadoPago";

        public static bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(StartupAppName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetStartupEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, true))
            {
                if (key == null) return;
                if (enabled)
                {
                    string exePath = System.Windows.Forms.Application.ExecutablePath;
                    key.SetValue(StartupAppName, "\"" + exePath + "\" --minimized");
                }
                else
                {
                    key.DeleteValue(StartupAppName, false);
                }
            }
        }
    }
}

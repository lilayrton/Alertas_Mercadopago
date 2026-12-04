using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AlertasMP
{
    public class AppConfig
    {
        // Version actual de AlertasMP.exe (subir este numero y server/version.json al publicar mejoras)
        public const string AppVersion = "1.0.1";

        // URL publica de tu servidor en Render
        public const string DefaultServerUrl = "https://alertas-mercadopago.onrender.com";

        public string ServerUrl { get; set; }
        public string LicenseKey { get; set; }
        public string ClientName { get; set; }
        public string SessionToken { get; set; }
        public string AccountLabel { get; set; }
        public bool VoiceEnabled { get; set; }
        public bool ChimeEnabled { get; set; }
        public string VoiceTemplate { get; set; }

        public AppConfig()
        {
            ServerUrl = DefaultServerUrl;
            LicenseKey = "";
            ClientName = "";
            SessionToken = "";
            AccountLabel = "";
            VoiceEnabled = true;
            ChimeEnabled = true;
            VoiceTemplate = "Transferencia de {monto}";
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
                        if (string.IsNullOrWhiteSpace(cfg.ServerUrl) || cfg.ServerUrl == "http://localhost:3000")
                            cfg.ServerUrl = DefaultServerUrl;
                        if (string.IsNullOrWhiteSpace(cfg.VoiceTemplate))
                            cfg.VoiceTemplate = "Transferencia de {monto}";
                        if (cfg.LicenseKey == null) cfg.LicenseKey = "";
                        if (cfg.ClientName == null) cfg.ClientName = "";
                        if (cfg.SessionToken == null) cfg.SessionToken = "";
                        if (cfg.AccountLabel == null) cfg.AccountLabel = "";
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

        public static string GetDeviceName()
        {
            try
            {
                return Environment.MachineName ?? "PC-Windows";
            }
            catch
            {
                return "PC-Windows";
            }
        }

        public static string GetDeviceId()
        {
            string raw = "";
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("MachineGuid");
                        if (v != null) raw = v.ToString();
                    }
                }
            }
            catch
            {
                // fallback
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = Environment.MachineName + "|" + Environment.UserName + "|" + Environment.OSVersion.VersionString;
            }

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("AlertasMP::" + raw));
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}

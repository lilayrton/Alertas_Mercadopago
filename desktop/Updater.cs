using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace AlertasMP
{
    public class UpdateInfo
    {
        public bool HasUpdate { get; set; }
        public string LatestVersion { get; set; }
        public string Notes { get; set; }
        public string DownloadUrl { get; set; }
        public string Error { get; set; }
    }

    public static class Updater
    {
        public static async Task<UpdateInfo> CheckForUpdateAsync(string serverUrl)
        {
            try
            {
                string cleanUrl = (serverUrl ?? AppConfig.DefaultServerUrl).TrimEnd('/');
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                {
                    string body = await http.GetStringAsync(cleanUrl + "/api/version");
                    var serializer = new JavaScriptSerializer();
                    var dict = serializer.Deserialize<Dictionary<string, object>>(body);
                    if (dict == null || !dict.ContainsKey("version"))
                    {
                        return new UpdateInfo { Error = "Respuesta inválida del servidor." };
                    }

                    string latestStr = Convert.ToString(dict["version"]).Trim();
                    string notes = dict.ContainsKey("notes") && dict["notes"] != null ? Convert.ToString(dict["notes"]) : "";
                    string dlUrl = dict.ContainsKey("downloadUrl") && dict["downloadUrl"] != null
                        ? Convert.ToString(dict["downloadUrl"])
                        : cleanUrl + "/download/AlertasMP.exe";

                    Version currentV, latestV;
                    bool hasUpdate = Version.TryParse(AppConfig.AppVersion, out currentV)
                                  && Version.TryParse(latestStr, out latestV)
                                  && latestV > currentV;

                    return new UpdateInfo
                    {
                        HasUpdate = hasUpdate,
                        LatestVersion = latestStr,
                        Notes = notes,
                        DownloadUrl = dlUrl
                    };
                }
            }
            catch (Exception ex)
            {
                return new UpdateInfo { Error = ex.Message };
            }
        }

        public static async Task<string> DownloadAndApplyUpdateAsync(string downloadUrl)
        {
            try
            {
                string currentExe = Application.ExecutablePath;
                string newExe = currentExe + ".new";

                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) })
                {
                    byte[] bytes = await http.GetByteArrayAsync(downloadUrl);
                    // Validar cabecera PE ('MZ') y tamaño minimo para evitar sobrescribir con un error HTML
                    if (bytes == null || bytes.Length < 10000 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                    {
                        return "El archivo descargado no es un ejecutable válido.";
                    }
                    File.WriteAllBytes(newExe, bytes);
                }

                string batPath = Path.Combine(Path.GetTempPath(), "update_alertasmp_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".cmd");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("timeout /t 2 /nobreak >nul");
                sb.AppendLine("move /y \"" + newExe + "\" \"" + currentExe + "\" >nul");
                sb.AppendLine("if errorlevel 1 (");
                sb.AppendLine("  timeout /t 2 /nobreak >nul");
                sb.AppendLine("  move /y \"" + newExe + "\" \"" + currentExe + "\" >nul");
                sb.AppendLine(")");
                sb.AppendLine("start \"\" \"" + currentExe + "\"");
                sb.AppendLine("del \"%~f0\"");

                File.WriteAllText(batPath, sb.ToString(), Encoding.Default);

                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + batPath + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
                return null; // OK
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}

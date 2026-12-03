using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AlertasMP
{
    public class OAuthResult
    {
        public bool Success { get; set; }
        public string SessionToken { get; set; }
        public string AccountLabel { get; set; }
        public string ClientName { get; set; }
        public string ErrorMessage { get; set; }
    }

    public class LicenseVerifyResult
    {
        public bool Ok { get; set; }
        public string ClientName { get; set; }
        public string LicenseKey { get; set; }
        public string ExpiresAt { get; set; }
        public string SessionToken { get; set; }
        public string AccountLabel { get; set; }
        public string ErrorMessage { get; set; }
    }

    public static class OAuthHelper
    {
        public static async Task<LicenseVerifyResult> VerifyLicenseAsync(string serverUrl, string licenseKey)
        {
            try
            {
                string cleanServer = serverUrl.TrimEnd('/');
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) })
                {
                    var serializer = new JavaScriptSerializer();
                    string payload = serializer.Serialize(new
                    {
                        licenseKey = (licenseKey ?? "").Trim(),
                        deviceId = AppConfig.GetDeviceId(),
                        deviceName = AppConfig.GetDeviceName()
                    });
                    var content = new StringContent(payload, Encoding.UTF8, "application/json");
                    using (var resp = await http.PostAsync(cleanServer + "/api/license/verify", content))
                    {
                        string body = await resp.Content.ReadAsStringAsync();
                        var dict = serializer.Deserialize<Dictionary<string, object>>(body) ?? new Dictionary<string, object>();

                        bool ok = resp.IsSuccessStatusCode && dict.ContainsKey("ok") && Convert.ToBoolean(dict["ok"]);
                        if (ok)
                        {
                            return new LicenseVerifyResult
                            {
                                Ok = true,
                                ClientName = GetStr(dict, "clientName"),
                                LicenseKey = GetStr(dict, "licenseKey"),
                                ExpiresAt = GetStr(dict, "expiresAt"),
                                SessionToken = GetStr(dict, "sessionToken"),
                                AccountLabel = GetStr(dict, "accountLabel")
                            };
                        }

                        string err = GetStr(dict, "error");
                        return new LicenseVerifyResult
                        {
                            Ok = false,
                            ErrorMessage = string.IsNullOrWhiteSpace(err) ? "Error HTTP " + (int)resp.StatusCode : err
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                return new LicenseVerifyResult
                {
                    Ok = false,
                    ErrorMessage = "No se pudo conectar con el servidor: " + ex.Message
                };
            }
        }

        public static Task<OAuthResult> StartBrowserOAuthAsync(string serverUrl, string licenseKey, CancellationToken ct)
        {
            return Task.Run(() =>
            {
                HttpListener listener = null;
                try
                {
                    string cleanServer = serverUrl.TrimEnd('/');
                    int port = FindAvailablePort();
                    string prefix = "http://127.0.0.1:" + port + "/";

                    listener = new HttpListener();
                    listener.Prefixes.Add(prefix);
                    listener.Start();

                    string loginUrl = cleanServer
                        + "/auth/login?local_port=" + port
                        + "&license=" + Uri.EscapeDataString((licenseKey ?? "").Trim())
                        + "&device=" + Uri.EscapeDataString(AppConfig.GetDeviceId());
                    Process.Start(new ProcessStartInfo(loginUrl) { UseShellExecute = true });

                    using (ct.Register(() =>
                    {
                        try { listener.Stop(); } catch { }
                    }))
                    {
                        while (true)
                        {
                            HttpListenerContext ctx = listener.GetContext();

                            if (ctx.Request.Url != null && ctx.Request.Url.AbsolutePath.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase))
                            {
                                ctx.Response.StatusCode = 204;
                                ctx.Response.Close();
                                continue;
                            }

                            string session = ctx.Request.QueryString["session"];
                            string account = ctx.Request.QueryString["account"];
                            string client = ctx.Request.QueryString["client"];
                            string error = ctx.Request.QueryString["error"];

                            bool ok = !string.IsNullOrWhiteSpace(session) && string.IsNullOrWhiteSpace(error);
                            string html = ok
                                ? "<!doctype html><html><head><meta charset='utf-8'><title>Conectado</title></head>"
                                  + "<body style='font-family:Segoe UI,sans-serif;text-align:center;padding:50px;background:#f5f7fa;'>"
                                  + "<h2 style='color:#00a650;'>¡Cuenta conectada correctamente!</h2>"
                                  + "<p>Ya podés cerrar esta pestaña y volver a la aplicación <b>Alertas Mercado Pago</b>.</p>"
                                  + "</body></html>"
                                : "<!doctype html><html><head><meta charset='utf-8'><title>Error</title></head>"
                                  + "<body style='font-family:Segoe UI,sans-serif;text-align:center;padding:50px;background:#f5f7fa;'>"
                                  + "<h2 style='color:#d93025;'>No se pudo conectar la cuenta</h2>"
                                  + "<p>" + WebUtility.HtmlEncode(error ?? "Error desconocido") + "</p>"
                                  + "</body></html>";

                            byte[] buf = Encoding.UTF8.GetBytes(html);
                            ctx.Response.ContentType = "text/html; charset=utf-8";
                            ctx.Response.ContentLength64 = buf.Length;
                            ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                            ctx.Response.OutputStream.Close();

                            if (ok)
                            {
                                return new OAuthResult
                                {
                                    Success = true,
                                    SessionToken = session,
                                    AccountLabel = string.IsNullOrWhiteSpace(account) ? "Cuenta conectada" : account,
                                    ClientName = client ?? ""
                                };
                            }

                            return new OAuthResult
                            {
                                Success = false,
                                ErrorMessage = error ?? "No se recibió el token de sesión."
                            };
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        return new OAuthResult { Success = false, ErrorMessage = "Conexión cancelada." };
                    }
                    return new OAuthResult { Success = false, ErrorMessage = ex.Message };
                }
                finally
                {
                    if (listener != null)
                    {
                        try { listener.Close(); } catch { }
                    }
                }
            }, ct);
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return Convert.ToString(dict[key]);
        }

        private static int FindAvailablePort()
        {
            var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();
            return port;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AlertasMP
{
    public class PaymentEvent
    {
        public string Id { get; set; }
        public decimal Amount { get; set; }
        public string PayerName { get; set; }
        public string PaymentType { get; set; }
        public DateTime Timestamp { get; set; }
    }

    public class PaymentMonitor : IDisposable
    {
        private readonly HashSet<string> _seenIds = new HashSet<string>();
        private CancellationTokenSource _cts;

        public event Action<PaymentEvent> OnPaymentReceived;
        public event Action<string, bool> OnStatusChanged; // (mensaje, estaConectado)

        public void Start(AppConfig config)
        {
            Stop();
            _seenIds.Clear();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            if (string.IsNullOrWhiteSpace(config.SessionToken))
            {
                NotifyStatus("Ingresá tu clave y conectá tu cuenta de Mercado Pago", false);
                return;
            }

            Task.Run(() => RunServerSseLoop(config, ct), ct);
        }

        public void Stop()
        {
            if (_cts != null)
            {
                try { _cts.Cancel(); } catch { }
                _cts.Dispose();
                _cts = null;
            }
            NotifyStatus("Detenido", false);
        }

        private async Task RunServerSseLoop(AppConfig config, CancellationToken ct)
        {
            var serializer = new JavaScriptSerializer();
            string cleanUrl = config.ServerUrl.TrimEnd('/');
            string sseUrl = cleanUrl
                + "/events?session=" + Uri.EscapeDataString(config.SessionToken)
                + "&device=" + Uri.EscapeDataString(AppConfig.GetDeviceId());

            using (var sseClient = new HttpClient())
            {
                sseClient.Timeout = Timeout.InfiniteTimeSpan;
                int consecutiveFailures = 0;

                while (!ct.IsCancellationRequested)
                {
                    int retryDelayMs = consecutiveFailures == 0 ? 500 : (consecutiveFailures == 1 ? 2000 : 4000);
                    bool connectedThisAttempt = false;
                    try
                    {
                        NotifyStatus("Conectando con el servidor de alertas...", false);
                        using (var req = new HttpRequestMessage(HttpMethod.Get, sseUrl))
                        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            connectCts.CancelAfter(15000);
                            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                            using (var resp = await sseClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token))
                            {
                                if (!resp.IsSuccessStatusCode)
                                {
                                    consecutiveFailures++;
                                    string errBody = await resp.Content.ReadAsStringAsync();
                                    string msg = ExtractError(serializer, errBody);

                                    if ((int)resp.StatusCode == 403)
                                    {
                                        NotifyStatus(string.IsNullOrWhiteSpace(msg) ? "Suscripción vencida o pausada" : msg, false);
                                        retryDelayMs = 30000; // Reintentar cada 30s por si se renueva
                                    }
                                    else if ((int)resp.StatusCode == 401)
                                    {
                                        NotifyStatus("Sesión desvinculada. Volvé a conectar tu cuenta.", false);
                                        retryDelayMs = 20000;
                                    }
                                    else
                                    {
                                        NotifyStatus("Servidor iniciando (" + (int)resp.StatusCode + "), reintentando...", false);
                                        retryDelayMs = consecutiveFailures == 1 ? 2000 : 4000;
                                    }
                                }
                                else
                                {
                                    connectedThisAttempt = true;
                                    consecutiveFailures = 0;
                                    retryDelayMs = 500;
                                    NotifyStatus("Conectado en tiempo real - Esperando transferencias", true);
                                    using (var stream = await resp.Content.ReadAsStreamAsync())
                                    using (var reader = new StreamReader(stream))
                                    {
                                        string currentEvent = "message";
                                        while (!ct.IsCancellationRequested)
                                        {
                                            // El servidor envia ": ping" cada 25s. Si pasan 60s sin datos,
                                            // el socket TCP murio en silencio -> cerrar y reconectar automaticamente.
                                            var readTask = reader.ReadLineAsync();
                                            var timeoutTask = Task.Delay(60000, ct);
                                            var finished = await Task.WhenAny(readTask, timeoutTask);
                                            if (finished != readTask)
                                            {
                                                NotifyStatus("Conexión interrumpida, reconectando...", false);
                                                break;
                                            }

                                            string line = await readTask;
                                            if (line == null) break;

                                            if (line.StartsWith("event:"))
                                            {
                                                currentEvent = line.Substring(6).Trim();
                                            }
                                            else if (line.StartsWith("data:"))
                                            {
                                                string json = line.Substring(5).Trim();
                                                if (currentEvent == "payment" && !string.IsNullOrEmpty(json))
                                                {
                                                    var dict = serializer.Deserialize<Dictionary<string, object>>(json);
                                                    string id = GetString(dict, "id");
                                                    if (!string.IsNullOrEmpty(id) && !_seenIds.Contains(id))
                                                    {
                                                        _seenIds.Add(id);
                                                        var ev = new PaymentEvent
                                                        {
                                                            Id = id,
                                                            Amount = GetDecimal(dict, "amount"),
                                                            PayerName = GetString(dict, "payerName"),
                                                            PaymentType = GetString(dict, "paymentType"),
                                                            Timestamp = DateTime.Now
                                                        };
                                                        if (ev.Amount > 0)
                                                        {
                                                            var handler = OnPaymentReceived;
                                                            if (handler != null) handler(ev);
                                                        }
                                                    }
                                                }
                                                else if (currentEvent == "revoked" && !string.IsNullOrEmpty(json))
                                                {
                                                    var dict = serializer.Deserialize<Dictionary<string, object>>(json);
                                                    string reason = GetString(dict, "reason");
                                                    NotifyStatus(string.IsNullOrWhiteSpace(reason) ? "Suscripción pausada o vencida" : reason, false);
                                                    retryDelayMs = 30000;
                                                    break;
                                                }
                                                currentEvent = "message";
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (!connectedThisAttempt) consecutiveFailures++;
                        retryDelayMs = consecutiveFailures == 0 ? 500 : (consecutiveFailures == 1 ? 2000 : 4000);
                        NotifyStatus("Tiempo de espera agotado, reconectando...", false);
                    }
                    catch
                    {
                        if (!connectedThisAttempt) consecutiveFailures++;
                        retryDelayMs = consecutiveFailures == 0 ? 500 : (consecutiveFailures == 1 ? 2000 : 4000);
                        NotifyStatus("Reconectando al servidor de alertas...", false);
                    }

                    try
                    {
                        await Task.Delay(retryDelayMs, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) break;
                        NotifyStatus("Tiempo de espera agotado, reconectando...", false);
                    }
                }
            }
        }

        private static string ExtractError(JavaScriptSerializer serializer, string body)
        {
            try
            {
                var dict = serializer.Deserialize<Dictionary<string, object>>(body);
                return GetString(dict, "error");
            }
            catch
            {
                return "";
            }
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return Convert.ToString(dict[key], CultureInfo.InvariantCulture);
        }

        private static decimal GetDecimal(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return 0m;
            decimal val;
            if (decimal.TryParse(Convert.ToString(dict[key], CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out val))
            {
                return val;
            }
            return 0m;
        }

        private void NotifyStatus(string text, bool connected)
        {
            var handler = OnStatusChanged;
            if (handler != null) handler(text, connected);
        }

        public void Dispose()
        {
            Stop();
        }
    }
}

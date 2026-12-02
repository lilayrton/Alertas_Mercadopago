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
        private readonly HttpClient _http;
        private readonly HashSet<string> _seenIds = new HashSet<string>();
        private CancellationTokenSource _cts;
        private bool _seeded;

        public event Action<PaymentEvent> OnPaymentReceived;
        public event Action<string, bool> OnStatusChanged; // (mensaje, estaConectado)

        public PaymentMonitor()
        {
            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(15);
        }

        public void Start(AppConfig config)
        {
            Stop();
            _seenIds.Clear();
            _seeded = false;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            if (config.Mode == "server")
            {
                if (string.IsNullOrWhiteSpace(config.SessionToken))
                {
                    NotifyStatus("Sin cuenta conectada (usá 'Conectar con Mercado Pago')", false);
                    return;
                }
                Task.Run(() => RunServerSseLoop(config, ct), ct);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(config.AccessToken))
                {
                    NotifyStatus("Falta configurar el Access Token", false);
                    return;
                }
                Task.Run(() => RunDirectPollingLoop(config, ct), ct);
            }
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

        private async Task RunDirectPollingLoop(AppConfig config, CancellationToken ct)
        {
            NotifyStatus("Conectando con Mercado Pago...", false);
            var serializer = new JavaScriptSerializer();
            string myUserId = await FetchCurrentUserIdAsync(config.AccessToken.Trim(), ct);

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    string url = "https://api.mercadopago.com/v1/payments/search?sort=date_approved&criteria=desc&status=approved&limit=15";
                    if (!string.IsNullOrEmpty(myUserId))
                    {
                        url += "&collector.id=" + Uri.EscapeDataString(myUserId);
                    }
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.AccessToken.Trim());
                        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                        using (var resp = await _http.SendAsync(req, ct))
                        {
                            string body = await resp.Content.ReadAsStringAsync();

                            if (!resp.IsSuccessStatusCode)
                            {
                                if ((int)resp.StatusCode == 401)
                                {
                                    NotifyStatus("Access Token inválido o vencido (Error 401)", false);
                                }
                                else
                                {
                                    NotifyStatus("Error de Mercado Pago (" + (int)resp.StatusCode + "), reintentando...", false);
                                }
                            }
                            else
                            {
                                var root = serializer.Deserialize<Dictionary<string, object>>(body);
                                var results = root != null && root.ContainsKey("results")
                                    ? root["results"] as System.Collections.ArrayList
                                    : null;

                                if (!_seeded)
                                {
                                    if (results != null)
                                    {
                                        foreach (var item in results)
                                        {
                                            var dict = item as Dictionary<string, object>;
                                            string id = GetString(dict, "id");
                                            if (!string.IsNullOrEmpty(id)) _seenIds.Add(id);
                                        }
                                    }
                                    _seeded = true;
                                    NotifyStatus("Conectado (Modo Directo) - Esperando transferencias", true);
                                }
                                else
                                {
                                    NotifyStatus("Conectado (Modo Directo) - Esperando transferencias", true);

                                    if (results != null)
                                    {
                                        // Recorrer del mas viejo al mas nuevo dentro del lote nuevo
                                        var newPayments = new List<PaymentEvent>();
                                        foreach (var item in results)
                                        {
                                            var dict = item as Dictionary<string, object>;
                                            string id = GetString(dict, "id");
                                            if (string.IsNullOrEmpty(id) || _seenIds.Contains(id)) continue;

                                            _seenIds.Add(id);
                                            var ev = ParseMercadoPagoPayment(dict);
                                            if (ev != null && ev.Amount > 0)
                                            {
                                                newPayments.Add(ev);
                                            }
                                        }

                                        newPayments.Reverse();
                                        foreach (var ev in newPayments)
                                        {
                                            var handler = OnPaymentReceived;
                                            if (handler != null) handler(ev);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    NotifyStatus("Sin conexión (" + ex.Message + "), reintentando...", false);
                }

                try
                {
                    await Task.Delay(config.PollIntervalSeconds * 1000, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task RunServerSseLoop(AppConfig config, CancellationToken ct)
        {
            var serializer = new JavaScriptSerializer();
            string cleanUrl = config.ServerUrl.TrimEnd('/');
            string sseUrl = cleanUrl + "/events?session=" + Uri.EscapeDataString(config.SessionToken);

            // Cliente dedicado sin timeout para mantener el stream SSE abierto
            using (var sseClient = new HttpClient())
            {
                sseClient.Timeout = Timeout.InfiniteTimeSpan;

                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        NotifyStatus("Conectando en tiempo real...", false);
                        using (var req = new HttpRequestMessage(HttpMethod.Get, sseUrl))
                        {
                            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                            using (var resp = await sseClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                            {
                                if (!resp.IsSuccessStatusCode)
                                {
                                    NotifyStatus("Sesión inválida o servidor no disponible (" + (int)resp.StatusCode + ")", false);
                                }
                                else
                                {
                                    NotifyStatus("Conectado en tiempo real (Webhooks activos)", true);
                                    using (var stream = await resp.Content.ReadAsStreamAsync())
                                    using (var reader = new StreamReader(stream))
                                    {
                                        string currentEvent = "message";
                                        while (!ct.IsCancellationRequested)
                                        {
                                            string line = await reader.ReadLineAsync();
                                            if (line == null) break; // Stream cerrado por el servidor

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
                        break;
                    }
                    catch
                    {
                        NotifyStatus("Reconectando al servidor de alertas...", false);
                    }

                    try
                    {
                        await Task.Delay(4000, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        private async Task<string> FetchCurrentUserIdAsync(string accessToken, CancellationToken ct)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://api.mercadopago.com/users/me"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    using (var resp = await _http.SendAsync(req, ct))
                    {
                        if (!resp.IsSuccessStatusCode) return "";
                        string body = await resp.Content.ReadAsStringAsync();
                        var serializer = new JavaScriptSerializer();
                        var dict = serializer.Deserialize<Dictionary<string, object>>(body);
                        return GetString(dict, "id");
                    }
                }
            }
            catch
            {
                return "";
            }
        }

        private static PaymentEvent ParseMercadoPagoPayment(Dictionary<string, object> dict)
        {
            if (dict == null) return null;

            string id = GetString(dict, "id");
            decimal amount = GetDecimal(dict, "transaction_amount");
            string typeId = GetString(dict, "payment_type_id");
            string opType = GetString(dict, "operation_type");

            string payerName = "";
            if (dict.ContainsKey("payer") && dict["payer"] is Dictionary<string, object>)
            {
                var payer = (Dictionary<string, object>)dict["payer"];
                string first = GetString(payer, "first_name");
                string last = GetString(payer, "last_name");
                string email = GetString(payer, "email");
                payerName = (first + " " + last).Trim();
                if (string.IsNullOrEmpty(payerName)) payerName = email;
            }

            string friendlyType = "Transferencia / Pago";
            if (opType == "money_transfer" || typeId == "bank_transfer") friendlyType = "Transferencia";
            else if (typeId == "account_money") friendlyType = "Dinero en cuenta / QR";
            else if (typeId == "debit_card") friendlyType = "Débito";
            else if (typeId == "credit_card") friendlyType = "Crédito";

            return new PaymentEvent
            {
                Id = id,
                Amount = amount,
                PayerName = string.IsNullOrWhiteSpace(payerName) ? "Cliente" : payerName,
                PaymentType = friendlyType,
                Timestamp = DateTime.Now
            };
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
            _http.Dispose();
        }
    }
}

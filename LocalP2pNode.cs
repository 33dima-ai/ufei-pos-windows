using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace UfeiPos
{
    public class LocalP2pNode : IDisposable
    {
        private readonly bool _isMaster;
        private readonly string _configDir;
        private readonly string _ordersFile;
        private readonly string _menuFile;
        private readonly Func<string> _getRemoteUrl;
        private readonly CancellationTokenSource _cts = new();
        private HttpListener? _listener;
        private readonly List<JsonObject> _chatMessages = new();
        private readonly object _lock = new();
        private int _localSeq = 5000;

        public string DiscoveredMasterUrl { get; private set; } = "";

        public LocalP2pNode(bool isMaster, string configDir, Func<string> getRemoteUrl)
        {
            _isMaster = isMaster;
            _configDir = configDir;
            _getRemoteUrl = getRemoteUrl;
            _ordersFile = Path.Combine(_configDir, "p2p_orders.json");
            _menuFile = Path.Combine(_configDir, "p2p_menu.json");
            if (_isMaster) DiscoveredMasterUrl = "http://127.0.0.1:8080";
        }

        public void Start()
        {
            if (_isMaster)
            {
                StartMasterHttpServer(8080);
                _ = Task.Run(() => SyncLoopAsync(_cts.Token));
            }
            else
            {
                _ = Task.Run(() => DiscoverMasterLoopAsync(_cts.Token));
            }
        }

        private void StartMasterHttpServer(int port)
        {
            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://+:{port}/");
                _listener.Start();
                _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
            }
            catch
            {
                try
                {
                    _listener = new HttpListener();
                    _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                    _listener.Start();
                    _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
                }
                catch { }
            }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
            {
                try
                {
                    var ctx = await _listener.GetContextAsync();
                    _ = Task.Run(() => HandleRequestAsync(ctx), ct);
                }
                catch { break; }
            }
        }
               private async Task HandleRequestAsync(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            resp.AddHeader("Access-Control-Allow-Origin", "*");
            resp.AddHeader("Access-Control-Allow-Headers", "Content-Type, Authorization");
            resp.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");

            if (req.HttpMethod == "OPTIONS")
            {
                resp.StatusCode = 200;
                resp.Close();
                return;
            }

            string path = req.Url?.AbsolutePath ?? "";
            string body = "";
            if (req.HasEntityBody)
            {
                using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
                body = await reader.ReadToEndAsync();
            }

            string jsonOut = "{\"ok\":true}";
            try
            {
                if (path.EndsWith("/p2p/ping"))
                {
                    jsonOut = "{\"ok\":true,\"role\":\"master\"}";
                }
                else if (path.EndsWith("/p2p/chat") || path.EndsWith("/ff-pos/v1/chat"))
                {
                    lock (_lock)
                    {
                        if (req.HttpMethod == "POST" && !string.IsNullOrWhiteSpace(body))
                        {
                            var obj = JsonNode.Parse(body)?.AsObject();
                            string text = obj?["text"]?.ToString().Trim() ?? "";
                            if (!string.IsNullOrEmpty(text))
                            {
                                _chatMessages.Add(new JsonObject
                                {
                                    ["id"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                                    ["sender"] = obj?["sender"]?.ToString() ?? "Касса",
                                    ["text"] = text,
                                    ["time"] = DateTime.Now.ToString("HH:mm")
                                });
                                if (_chatMessages.Count > 50) _chatMessages.RemoveAt(0);
                            }
                            jsonOut = "{\"ok\":true}";
                        }
                        else
                        {
                            var arr = new JsonArray();
                            foreach (var m in _chatMessages) arr.Add(JsonNode.Parse(m.ToJsonString()));
                            jsonOut = arr.ToJsonString();
                        }
                    }
                }
                else if (path.EndsWith("/ff-pos/v1/menu"))
                {
                    jsonOut = File.Exists(_menuFile) ? await File.ReadAllTextAsync(_menuFile) : "[]";
                }
                else if (path.EndsWith("/ff-pos/v1/promotions"))
                {
                    jsonOut = "[]";
                }
                else if (path.EndsWith("/ff-pos/v1/kitchen/orders") || path.EndsWith("/ff-pos/v1/kitchen"))
                {
                    var all = LoadOrders();
                    var active = new JsonArray();
                    foreach (var item in all)
                    {
                        if (item is not JsonObject o) continue;
                        string st = o["status"]?.ToString() ?? "";
                        if (st == "new_online" || st == "cooking" || st == "ready")
                            active.Add(JsonNode.Parse(o.ToJsonString()));
                    }
                    var resObj = new JsonObject { ["orders"] = active, ["recipes"] = new JsonObject() };
                    jsonOut = resObj.ToJsonString();
                }
                else if (path.EndsWith("/ff-pos/v1/public-queue"))
                {
                    var all = LoadOrders();
                    var q = new JsonArray();
                    foreach (var item in all)
                    {
                        if (item is not JsonObject o) continue;
                        string st = o["status"]?.ToString() ?? "";
                        if (st == "cooking" || st == "ready" || st == "delivering")
                            q.Add(JsonNode.Parse(o.ToJsonString()));
                    }
                    jsonOut = q.ToJsonString();
                }
                else if (path.EndsWith("/ff-pos/v1/online-orders"))
                {
                    var all = LoadOrders();
                    var onl = new JsonArray();
                    foreach (var item in all)
                    {
                        if (item is JsonObject o && (o["status"]?.ToString() ?? "") == "new_online")
                            onl.Add(JsonNode.Parse(o.ToJsonString()));
                    }
                    jsonOut = onl.ToJsonString();
                }
                else if (path.EndsWith("/ff-pos/v1/history"))
                {
                    var all = LoadOrders();
                    var rev = new JsonArray();
                    for (int i = all.Count - 1; i >= 0; i--)
                        if (all[i] != null) rev.Add(JsonNode.Parse(all[i]!.ToJsonString()));
                    jsonOut = rev.ToJsonString();
                }
                else if (path.EndsWith("/ff-pos/v1/checkout") && req.HttpMethod == "POST")
                {
                    jsonOut = HandleLocalCheckout(body);
                }
                else if (path.EndsWith("/ff-pos/v1/kitchen/status") && req.HttpMethod == "POST")
                {
                    var obj = JsonNode.Parse(body)?.AsObject();
                    int oid = obj?["order_id"]?.GetValue<int>() ?? 0;
                    string newSt = obj?["status"]?.ToString() ?? "";
                    lock (_lock)
                    {
                        var all = LoadOrders();
                        foreach (var item in all)
                        {
                            if (item is JsonObject o && (o["id"]?.GetValue<int>() ?? 0) == oid && !string.IsNullOrEmpty(newSt))
                            {
                                o["status"] = newSt;
                                o["status_dirty"] = true;
                            }
                        }
                        SaveOrders(all);
                    }
                    jsonOut = "{\"ok\":true}";
                }
            }
            catch { }

            byte[] outBytes = Encoding.UTF8.GetBytes(jsonOut);
            resp.ContentType = "application/json; charset=utf-8";
            resp.StatusCode = 200;
            resp.ContentLength64 = outBytes.Length;
            await resp.OutputStream.WriteAsync(outBytes);
            resp.Close();
        }

        private string HandleLocalCheckout(string body)
        {
            var reqObj = JsonNode.Parse(body)?.AsObject() ?? new JsonObject();
            int existingId = reqObj["existing_order_id"]?.GetValue<int>() ?? 0;
            lock (_lock)
            {
                var list = LoadOrders();
                if (existingId > 0)
                {
                    double foundTotal = 0;
                    foreach (var item in list)
                    {
                        if (item is JsonObject o && (o["id"]?.GetValue<int>() ?? 0) == existingId)
                        {
                            foundTotal = o["total"]?.GetValue<double>() ?? 0;
                            o["status"] = "done";
                            o["paid_at_pos"] = true;
                            o["synced"] = false;
                        }
                    }
                    SaveOrders(list);
                    return $"{{\"ok\":true,\"order_id\":{existingId},\"daily_num\":{existingId},\"total\":{foundTotal}}}";
                }

                _localSeq++;
                int nextId = _localSeq;
                string dailyNumStr = "ОФ-" + ((_localSeq % 99) + 1);
                string src = reqObj["source"]?.ToString() ?? "pos";
                string status = (src == "app" || src == "site") ? "new_online" : "cooking";
                string timeStr = DateTime.Now.ToString("HH:mm");

                var items = reqObj["items"]?.AsArray() ?? new JsonArray();
                double total = 0;
                var parts = new List<string>();
                foreach (var itNode in items)
                {
                    if (itNode is not JsonObject it) continue;
                    int q = it["qty"]?.GetValue<int>() ?? 1;
                    double pr = it["price"]?.GetValue<double>() ?? 0;
                    total += pr * q;
                    parts.Add($"{it["name"]?.ToString() ?? "Блюдо"} ×{q}");
                }
                double disc = reqObj["discount_sum"]?.GetValue<double>() ?? 0;
                total = Math.Max(0, total - disc);

                var record = new JsonObject
                {
                    ["id"] = nextId,
                    ["daily_num"] = dailyNumStr,
                    ["status"] = status,
                    ["source"] = src,
                    ["total"] = total,
                    ["discount"] = disc,
                    ["created_at"] = timeStr,
                    ["time"] = timeStr,
                    ["customer_name"] = reqObj["customer_name"]?.ToString() ?? "Гость",
                    ["customer_phone"] = reqObj["customer_phone"]?.ToString() ?? "",
                    ["items"] = JsonNode.Parse(items.ToJsonString()),
                    ["items_text"] = string.Join(", ", parts),
                    ["raw_payload"] = JsonNode.Parse(reqObj.ToJsonString()),
                    ["synced"] = false
                };

                list.Add(record);
                SaveOrders(list);
                return $"{{\"ok\":true,\"order_id\":{nextId},\"daily_num\":\"{dailyNumStr}\",\"total\":{total}}}";
            }
        }

        private JsonArray LoadOrders()
        {
            if (!File.Exists(_ordersFile)) return new JsonArray();
            try { return JsonNode.Parse(File.ReadAllText(_ordersFile))?.AsArray() ?? new JsonArray(); }
            catch { return new JsonArray(); }
        }

        private void SaveOrders(JsonArray arr) => File.WriteAllText(_ordersFile, arr.ToJsonString());

        private async Task SyncLoopAsync(CancellationToken ct)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "UfeiFoodPOS/1.0");
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    string baseUrl = _getRemoteUrl().Trim().TrimEnd('/');
                    if (!string.IsNullOrEmpty(baseUrl))
                    {
                        var menuResp = await http.GetStringAsync($"{baseUrl}/wp-json/ff-pos/v1/menu", ct);
                        if (menuResp.StartsWith("[")) await File.WriteAllTextAsync(_menuFile, menuResp, ct);

                        JsonArray list;
                        lock (_lock) { list = LoadOrders(); }
                        bool changed = false;

                        foreach (var item in list)
                        {
                            if (item is not JsonObject ord) continue;
                            bool synced = ord["synced"]?.GetValue<bool>() ?? true;
                            if (!synced && ord["raw_payload"] != null)
                            {
                                var content = new StringContent(ord["raw_payload"]!.ToJsonString(), Encoding.UTF8, "application/json");
                                var r = await http.PostAsync($"{baseUrl}/wp-json/ff-pos/v1/checkout", content, ct);
                                if (r.IsSuccessStatusCode) { ord["synced"] = true; changed = true; }
                            }
                            if (ord["status_dirty"]?.GetValue<bool>() ?? false)
                            {
                                var stObj = new JsonObject
                                {
                                    ["order_id"] = ord["id"]?.GetValue<int>() ?? 0,
                                    ["status"] = ord["status"]?.ToString() ?? ""
                                };
                                var content = new StringContent(stObj.ToJsonString(), Encoding.UTF8, "application/json");
                                var r = await http.PostAsync($"{baseUrl}/wp-json/ff-pos/v1/kitchen/status", content, ct);
                                if (r.IsSuccessStatusCode) { ord["status_dirty"] = false; changed = true; }
                            }
                        }
                        if (changed) { lock (_lock) { SaveOrders(list); } }

                        var kStr = await http.GetStringAsync($"{baseUrl}/wp-json/ff-pos/v1/kitchen/orders", ct);
                        var kObj = JsonNode.Parse(kStr)?.AsObject();
                        var remoteOrders = kObj?["orders"]?.AsArray() ?? new JsonArray();
                        lock (_lock)
                        {
                            var cur = LoadOrders();
                            var merged = new JsonArray();
                            foreach (var loc in cur)
                            {
                                if (loc is JsonObject lo && (!(lo["synced"]?.GetValue<bool>() ?? true) || (lo["status_dirty"]?.GetValue<bool>() ?? false)))
                                    merged.Add(JsonNode.Parse(lo.ToJsonString()));
                            }
                            foreach (var ro in remoteOrders)
                            {
                                if (ro is JsonObject rItem) { rItem["synced"] = true; merged.Add(JsonNode.Parse(rItem.ToJsonString())); }
                            }
                            SaveOrders(merged);
                        }
                    }
                }
                catch { }
                await Task.Delay(10000, ct);
            }
        }

        private async Task DiscoverMasterLoopAsync(CancellationToken ct)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(800) };
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var tasks = new List<Task<string?>>();
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                            byte[] bytes = ua.Address.GetAddressBytes();
                            string prefix = $"{bytes[0]}.{bytes[1]}.{bytes[2]}.";
                            for (int i = 1; i <= 254; i++)
                            {
                                string candidate = $"http://{prefix}{i}:8080";
                                tasks.Add(Task.Run(async () =>
                                {
                                    try
                                    {
                                        var ping = await http.GetStringAsync($"{candidate}/p2p/ping", ct);
                                        return ping.Contains("master") ? candidate : null;
                                    }
                                    catch { return null; }
                                }, ct));
                            }
                        }
                    }

                    if (tasks.Count > 0)
                    {
                        var results = await Task.WhenAll(tasks);
                        var found = Array.Find(results, r => !string.IsNullOrEmpty(r));
                        if (!string.IsNullOrEmpty(found))
                        {
                            DiscoveredMasterUrl = found;
                        }
                    }
                }
                catch { }
                await Task.Delay(5000, ct);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener?.Stop(); } catch { }
        }
    }
}

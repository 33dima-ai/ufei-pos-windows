using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading.Tasks;
using Photino.NET;

namespace UfeiPos
{
    internal static class Program
    {
        private static string _rolePath = "/pos";
        private static string _appTitle = "Ufei Food POS — Касса";
        private static string _configDir = "";
        private static string _urlFile = "";
        private static string _offlineFile = "";
        private static LocalP2pNode? _p2pNode;
        private static PhotinoWindow? _window;
        private static bool _isRealOnline = false;

        [STAThread]
        static void Main(string[] args)
        {
                    string procPath = Environment.ProcessPath ?? AppDomain.CurrentDomain.FriendlyName;
         string exeName = (Path.GetFileNameWithoutExtension(procPath) + " " + string.Join(" ", args)).ToLowerInvariant();
         if (exeName.Contains("kitchen")) { _rolePath = "/kitchen"; _appTitle = "Ufei Food POS — Кухня"; }
         else if (exeName.Contains("queue")) { _rolePath = "/queue"; _appTitle = "Ufei Food POS — Очередь"; }
         else if (exeName.Contains("courier")) { _rolePath = "/courier"; _appTitle = "Ufei Food POS — Курьер"; }
         else if (exeName.Contains("client")) { _rolePath = "/app"; _appTitle = "Ufei Food — Меню покупателя"; }


            _configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "UfeiFoodPOS");
            Directory.CreateDirectory(_configDir);
            _urlFile = Path.Combine(_configDir, "server_url.txt");
            _offlineFile = Path.Combine(_configDir, "offline_" + _rolePath.Trim('/') + ".html");

            if (!File.Exists(_urlFile)) File.WriteAllText(_urlFile, "https://ufei.ru");

            bool isMaster = _rolePath == "/pos";
            _p2pNode = new LocalP2pNode(isMaster, _configDir, GetSavedBaseUrl);
            _p2pNode.Start();

            _window = new PhotinoWindow()
                .SetTitle(_appTitle)
                .SetUseOsDefaultSize(false)
                .SetSize(1280, 800)
                .Center()
                .SetResizable(true)
                .SetDevToolsEnabled(true)
                .RegisterWebMessageReceivedHandler(OnWebMessage)
                .Load(BuildStartUrl());

            _ = Task.Run(MonitorLoopAsync);

            _window.WaitForClose();
            _p2pNode.Dispose();
        }
        private static string GetSavedBaseUrl() => File.Exists(_urlFile) ? File.ReadAllText(_urlFile).Trim() : "https://ufei.ru";

        private static string BuildStartUrl()
        {
            string baseUrl = GetSavedBaseUrl().TrimEnd('/');
            if (!baseUrl.StartsWith("http://") && !baseUrl.StartsWith("https://")) baseUrl = "https://" + baseUrl;
            if (_isRealOnline || !File.Exists(_offlineFile)) return baseUrl + _rolePath;
            return new Uri(_offlineFile).AbsoluteUri;
        }

        private static void OnWebMessage(object? sender, string message)
        {
            if (message.StartsWith("SAVE_URL:"))
            {
                string newUrl = message.Substring("SAVE_URL:".Length).Trim();
                if (!string.IsNullOrEmpty(newUrl))
                {
                    File.WriteAllText(_urlFile, newUrl);
                    _window?.Load(BuildStartUrl());
                }
            }
            else if (message.StartsWith("CACHE_HTML:"))
            {
                try
                {
                    string html = message.Substring("CACHE_HTML:".Length);
                    if (!string.IsNullOrWhiteSpace(html) && html.Contains("Ufei"))
                        File.WriteAllText(_offlineFile, "<!DOCTYPE html>\n" + html, Encoding.UTF8);
                }
                catch { }
            }
        }

        private static async Task MonitorLoopAsync()
        {
            var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.Zero };
            using var http = new HttpClient(handler);
            http.Timeout = TimeSpan.FromMilliseconds(2200);
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "UfeiFoodPOS-Linux/1.0");
            http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

            bool wasOffline = false;

            while (true)
            {
                bool ok = false;
                if (NetworkInterface.GetIsNetworkAvailable())
                {
                    try
                    {
                        string u = GetSavedBaseUrl().TrimEnd('/');
                        if (!u.StartsWith("http")) u = "https://" + u;
                        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        var r = await http.GetAsync(u + "/wp-json/ff-pos/v1/menu?ping=" + ts);
                        if (r.IsSuccessStatusCode)
                        {
                            string txt = await r.Content.ReadAsStringAsync();
                            ok = txt.TrimStart().StartsWith("[");
                        }
                    }
                    catch { ok = false; }
                }

                if (!ok && File.Exists(_offlineFile) && !wasOffline)
                {
                    wasOffline = true;
                    _window?.Load(new Uri(_offlineFile).AbsoluteUri);
                }
                else if (ok && wasOffline)
                {
                    wasOffline = false;
                    _window?.Load(BuildStartUrl());
                }

                _isRealOnline = ok;
                string p2pUrl = _p2pNode?.DiscoveredMasterUrl ?? "";
                string flag = ok ? "true" : "false";
                string failFlag = (!ok) ? "true" : "false";
                string savedUrl = GetSavedBaseUrl();

                string script = "(function(){" +
                    "window.__ufeiRealOnline=" + flag + ";" +
                    "window.__ufeiApiFailed=" + failFlag + ";" +
                    "window.__ufeiP2pBase='" + p2pUrl + "';" +
                    "if(typeof updateNetBadge==='function')updateNetBadge();" +
                    "if(!window.__ufeiLinuxBridge){" +
                    "window.__ufeiLinuxBridge=true;" +
                    "const origFetch=window.fetch;" +
                    "window.fetch=async function(resource,init){" +
                    "const urlStr=(typeof resource==='string')?resource:(resource&&resource.url?resource.url:'');" +
                    "if(urlStr.indexOf('ff-pos/v1')!==-1&&urlStr.indexOf('direct_ping')===-1){" +
                    "const p2pBase=window.__ufeiP2pBase||'';let endpoint='';const idx=urlStr.indexOf('/ff-pos/v1');" +
                    "if(idx!==-1){endpoint='/wp-json'+urlStr.substring(idx);if(endpoint.indexOf('?')===-1&&endpoint.indexOf('&')!==-1)endpoint=endpoint.replace('&','?');}" +
                    "if(window.__ufeiRealOnline===false&&p2pBase&&endpoint)return origFetch(p2pBase+endpoint,init);" +
                    "try{const ctrl=new AbortController();const t=setTimeout(()=>ctrl.abort(),2000);const opts=Object.assign({},init||{},{signal:ctrl.signal,cache:'no-store'});const res=await origFetch(resource,opts);clearTimeout(t);if(res&&res.ok)return res;}catch(err){}" +
                    "if(p2pBase&&endpoint)return origFetch(p2pBase+endpoint,init);" +
                    "}return origFetch(resource,init);};" +
                    "window.addEventListener('keydown',function(e){if(e.ctrlKey&&e.shiftKey&&e.key.toLowerCase()==='u'){const cur=prompt('Адрес сервера Ufei Food POS:','" + savedUrl + "');if(cur&&cur.trim())window.external.sendMessage('SAVE_URL:'+cur.trim());}});" +
                    "setTimeout(function(){if(window.__ufeiRealOnline&&!document.querySelector('input[name=\"ff_pin_input\"]'))window.external.sendMessage('CACHE_HTML:'+document.documentElement.outerHTML);},2500);" +
                    "}})();";

                try { _window?.SendWebMessage("STATE|" + flag + "|" + p2pUrl + "|" + savedUrl); } catch { }

                await Task.Delay(2000);
            }
        }
    }
}

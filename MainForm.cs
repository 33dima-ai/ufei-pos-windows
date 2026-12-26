using System;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace UfeiPos
{
    public class MainForm : Form
    {
        private readonly string _rolePath;
        private readonly string _appTitle;
        private readonly string _configDir;
        private readonly string _urlFile;
        private readonly string _offlineFile;
        private readonly WebView2 _webView;
        private readonly LocalP2pNode _p2pNode;
        private bool _isFullscreen = false;
        private bool _isRealOnline = false;
        private bool _loadedFromOfflineCache = false;

        public MainForm(string rolePath, string appTitle)
        {
            _rolePath = rolePath;
            _appTitle = appTitle;

            _configDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "UfeiFoodPOS"
            );
            Directory.CreateDirectory(_configDir);
            _urlFile = Path.Combine(_configDir, "server_url.txt");
            _offlineFile = Path.Combine(_configDir, "offline_" + _rolePath.Trim('/') + ".html");

            bool isMaster = _rolePath == "/pos";
            _p2pNode = new LocalP2pNode(isMaster, _configDir, GetSavedBaseUrl);
            _p2pNode.Start();

            Text = _appTitle;
            Width = 1280;
            Height = 800;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 36);
            KeyPreview = true;

            var topStrip = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = Color.FromArgb(20, 20, 30) };
            var titleLbl = new Label
            {
                Text = "  " + _appTitle,
                ForeColor = Color.FromArgb(180, 180, 200),
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                AutoSize = false,
                Width = 300,
                Height = 28,
                TextAlign = ContentAlignment.MiddleLeft,
                Dock = DockStyle.Left
            };

            var btnFull = new Button
            {
                Text = "⛶ Весь экран",
                Width = 105,
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(45, 45, 65),
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnFull.FlatAppearance.BorderSize = 0;
            btnFull.Click += (_, _) => ToggleFullscreen();

            var btnServer = new Button
            {
                Text = "⚙️ Адрес сервера",
                Width = 130,
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.FromArgb(255, 213, 79),
                BackColor = Color.FromArgb(45, 45, 65),
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnServer.FlatAppearance.BorderSize = 0;
            btnServer.Click += (_, _) => ChangeServerUrl();

            topStrip.Controls.Add(titleLbl);
            topStrip.Controls.Add(btnServer);
            topStrip.Controls.Add(btnFull);

            _webView = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(_webView);
            Controls.Add(topStrip);

            KeyDown += MainForm_KeyDown;
            FormClosing += (_, _) => _p2pNode.Dispose();
            Load += async (_, _) => await InitAsync();
        }

        private void ChangeServerUrl()
        {
            string? newUrl = PromptServerUrl(GetSavedBaseUrl());
            if (!string.IsNullOrWhiteSpace(newUrl))
            {
                File.WriteAllText(_urlFile, newUrl);
                NavigateToApp(newUrl);
            }
        }

        private void MainForm_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11) ToggleFullscreen();
            else if (e.Control && e.Shift && e.KeyCode == Keys.U) ChangeServerUrl();
        }

        private void ToggleFullscreen()
        {
            _isFullscreen = !_isFullscreen;
            if (_isFullscreen) { FormBorderStyle = FormBorderStyle.None; WindowState = FormWindowState.Maximized; }
            else { FormBorderStyle = FormBorderStyle.Sizable; WindowState = FormWindowState.Normal; }
        }
        private async Task InitAsync()
        {
            string baseUrl = GetSavedBaseUrl();
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                baseUrl = PromptServerUrl("https://ufei.ru") ?? "https://ufei.ru";
                File.WriteAllText(_urlFile, baseUrl);
            }

            _ = Task.Run(MonitorInternetLoopAsync);

            try
            {
                var options = new CoreWebView2EnvironmentOptions("--allow-running-insecure-content --ignore-certificate-errors --kiosk-printing");
                string userDataFolder = Path.Combine(_configDir, "WebView2_p2p_" + _rolePath.Trim('/'));
                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);

                await _webView.EnsureCoreWebView2Async(env);
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;

                bool serveNextFromCache = false;

                _webView.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
                _webView.CoreWebView2.WebResourceRequested += (_, args) =>
                {
                    if (serveNextFromCache && File.Exists(_offlineFile) && args.Request.Uri.Contains(_rolePath))
                    {
                        serveNextFromCache = false;
                        _loadedFromOfflineCache = true;
                        byte[] bytes = File.ReadAllBytes(_offlineFile);
                        var ms = new MemoryStream(bytes);
                        args.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(ms, 200, "OK", "Content-Type: text/html; charset=utf-8");
                    }
                };

                _webView.CoreWebView2.NavigationCompleted += async (_, args) =>
                {
                    if (!args.IsSuccess && File.Exists(_offlineFile))
                    {
                        serveNextFromCache = true;
                        _webView.Reload();
                        return;
                    }
                    if (args.IsSuccess)
                    {
                        await InjectP2pBridgeAsync();
                        if (!_loadedFromOfflineCache)
                        {
                            await Task.Delay(1200);
                            await CaptureAuthorizedPageAsync();
                        }
                    }
                };

                _webView.CoreWebView2.ContextMenuRequested += (_, args) =>
                {
                    var item = _webView.CoreWebView2.Environment.CreateContextMenuItem("⚙️ Сменить адрес сервера Ufei Food", null, CoreWebView2ContextMenuItemKind.Command);
                    item.CustomItemSelected += (_, _) => BeginInvoke(new Action(ChangeServerUrl));
                    args.MenuItems.Insert(0, item);
                };

                NavigateToApp(baseUrl);
            }
            catch (Exception)
            {
                MessageBox.Show("Не установлен Microsoft Edge WebView2 Runtime.", _appTitle);
                Close();
            }
        }

              private async Task MonitorInternetLoopAsync()
        {
            var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
            using var http = new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(5);
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "UfeiFoodPOS/1.0");
            http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

            int failCount = 0;
            int successCount = 0;
            bool stableOnline = true;

            while (!IsDisposed)
            {
                bool pingOk = false;
                if (NetworkInterface.GetIsNetworkAvailable())
                {
                    try
                    {
                        string u = GetSavedBaseUrl().Trim().TrimEnd('/');
                        if (!string.IsNullOrEmpty(u))
                        {
                            if (!u.StartsWith("http")) u = "https://" + u;
                            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            var r = await http.GetAsync(u + "/wp-json/ff-pos/v1/menu?ping=" + ts);
                            if (r.IsSuccessStatusCode)
                            {
                                string txt = await r.Content.ReadAsStringAsync();
                                pingOk = txt.TrimStart().StartsWith("[");
                            }
                        }
                    }
                    catch { pingOk = false; }
                }

                if (pingOk)
                {
                    failCount = 0;
                    successCount++;
                    if (successCount >= 2) stableOnline = true;
                }
                else
                {
                    successCount = 0;
                    failCount++;
                    if (failCount >= 3) stableOnline = false;
                }

                bool switchedToOnline = stableOnline && !_isRealOnline;
                _isRealOnline = stableOnline;
                string p2pUrl = _p2pNode.DiscoveredMasterUrl;

                try
                {
                    if (_webView?.CoreWebView2 != null)
                    {
                        BeginInvoke(new Action(async () =>
                        {
                            try
                            {
                                if (switchedToOnline && _loadedFromOfflineCache)
                                {
                                    _loadedFromOfflineCache = false;
                                    NavigateToApp(GetSavedBaseUrl());
                                    return;
                                }
                                string flag = stableOnline ? "true" : "false";
                                string failFlag = (!stableOnline) ? "true" : "false";
                                await _webView.ExecuteScriptAsync(
                                    "window.__ufeiRealOnline=" + flag +
                                    ";window.__ufeiApiFailed=" + failFlag +
                                    ";window.__ufeiP2pBase='" + p2pUrl +
                                    "';if(typeof updateNetBadge==='function')updateNetBadge();"
                                );
                            }
                            catch { }
                        }));
                    }
                }
                catch { }
                await Task.Delay(3000);
            }
        }
        private async Task InjectP2pBridgeAsync()
        {
            string p2pUrl = _p2pNode.DiscoveredMasterUrl;
            string onlineStr = _isRealOnline ? "true" : "false";
            string js = $$"""
(function(){
    if(window.__ufeiWinP2pInstalled) return;
    window.__ufeiWinP2pInstalled = true;
    window.__ufeiRealOnline = {{onlineStr}};
    window.__ufeiP2pBase = '{{p2pUrl}}';
    const origFetch = window.fetch;
    window.fetch = async function(resource, init){
        const urlStr = (typeof resource === 'string') ? resource : (resource && resource.url ? resource.url : '');
        if(urlStr.indexOf('ff-pos/v1') !== -1 && urlStr.indexOf('direct_ping') === -1){
            const p2pBase = window.__ufeiP2pBase || '';
            let endpoint = '';
            const idx = urlStr.indexOf('/ff-pos/v1');
            if(idx !== -1){
                endpoint = '/wp-json' + urlStr.substring(idx);
                if(endpoint.indexOf('?') === -1 && endpoint.indexOf('&') !== -1) endpoint = endpoint.replace('&','?');
            }
            if(window.__ufeiRealOnline === false && p2pBase && endpoint){
                return origFetch(p2pBase + endpoint, init);
            }
            try{
                const ctrl = new AbortController();
                const t = setTimeout(() => ctrl.abort(), 2000);
                const opts = Object.assign({}, init || {}, {signal: ctrl.signal, cache: 'no-store'});
                const res = await origFetch(resource, opts);
                clearTimeout(t);
                if(res && res.ok) return res;
            }catch(err){}
            if(p2pBase && endpoint){
                return origFetch(p2pBase + endpoint, init);
            }
        }
        return origFetch(resource, init);
    };
})();
""";
            await _webView.ExecuteScriptAsync(js);
        }

        private async Task CaptureAuthorizedPageAsync()
        {
            try
            {
                string isPin = await _webView.ExecuteScriptAsync("Boolean(document.querySelector('input[name=\"ff_pin_input\"]'))");
                if (isPin == "true") return;

                string rawJson = await _webView.ExecuteScriptAsync("document.documentElement.outerHTML");
                string? html = JsonSerializer.Deserialize<string>(rawJson);
                if (string.IsNullOrWhiteSpace(html) || !html.Contains("Ufei")) return;

                html = "<!DOCTYPE html>\n" + html;
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                var matches = Regex.Matches(html, @"<script[^>]+src=[""']([^""']+)[""'][^>]*>\s*</script>", RegexOptions.IgnoreCase);
                foreach (Match m in matches)
                {
                    string src = m.Groups[1].Value;
                    if (src.Contains("ufei-food-pos"))
                    {
                        try
                        {
                            string jsCode = await http.GetStringAsync(src);
                            html = html.Replace(m.Value, "<script>\n" + jsCode + "\n</script>");
                        }
                        catch { }
                    }
                }
                await File.WriteAllTextAsync(_offlineFile, html, Encoding.UTF8);
            }
            catch { }
        }

        private void NavigateToApp(string baseUrl)
        {
            _loadedFromOfflineCache = false;
            string cleanBase = baseUrl.Trim().TrimEnd('/');
            if (!cleanBase.StartsWith("http://") && !cleanBase.StartsWith("https://")) cleanBase = "https://" + cleanBase;
            _webView.Source = new Uri(cleanBase + _rolePath);
        }

        private string GetSavedBaseUrl()
        {
            return File.Exists(_urlFile) ? File.ReadAllText(_urlFile).Trim() : "";
        }

        private string? PromptServerUrl(string defaultUrl)
        {
            using var prompt = new Form();
            prompt.Width = 420;
            prompt.Height = 195;
            prompt.FormBorderStyle = FormBorderStyle.FixedDialog;
            prompt.Text = _appTitle + " — Настройка сервера";
            prompt.StartPosition = FormStartPosition.CenterScreen;
            prompt.MaximizeBox = false;
            prompt.MinimizeBox = false;
            prompt.BackColor = Color.FromArgb(30, 30, 46);
            prompt.ForeColor = Color.White;

            var label = new Label();
            label.Left = 20;
            label.Top = 18;
            label.Width = 365;
            label.Text = "Введите адрес вашего сайта (например, https://ufei.ru):";

            var textBox = new TextBox();
            textBox.Left = 20;
            textBox.Top = 48;
            textBox.Width = 365;
            textBox.Text = string.IsNullOrWhiteSpace(defaultUrl) ? "https://ufei.ru" : defaultUrl;
            textBox.Font = new Font("Segoe UI", 12F);

            var okBtn = new Button();
            okBtn.Text = "Сохранить и войти";
            okBtn.Left = 215;
            okBtn.Width = 170;
            okBtn.Top = 98;
            okBtn.Height = 38;
            okBtn.DialogResult = DialogResult.OK;
            okBtn.BackColor = Color.FromArgb(40, 167, 69);
            okBtn.ForeColor = Color.White;
            okBtn.FlatStyle = FlatStyle.Flat;
            okBtn.Font = new Font("Segoe UI", 10F, FontStyle.Bold);

            prompt.Controls.Add(label);
            prompt.Controls.Add(textBox);
            prompt.Controls.Add(okBtn);
            prompt.AcceptButton = okBtn;

            return prompt.ShowDialog() == DialogResult.OK ? textBox.Text.Trim() : null;
        }
    }
}

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Http;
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

            var topStrip = new Panel
            {
                Dock = DockStyle.Top,
                Height = 28,
                BackColor = Color.FromArgb(20, 20, 30)
            };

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

            _webView = new WebView2
            {
                Dock = DockStyle.Fill
            };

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
            if (_isFullscreen)
            {
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Maximized;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                WindowState = FormWindowState.Normal;
            }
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
                var options = new CoreWebView2EnvironmentOptions(
                    "--allow-running-insecure-content --ignore-certificate-errors --kiosk-printing"
                );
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
                        byte[] bytes = File.ReadAllBytes(_offlineFile);
                        var ms = new MemoryStream(bytes);
                        args.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                            ms, 200, "OK", "Content-Type: text/html; charset=utf-8"
                        );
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
                        await Task.Delay(1200);
                        await CaptureAuthorizedPageAsync();
                    }
                };

                _webView.CoreWebView2.ContextMenuRequested += (_, args) =>
                {
                    var item = _webView.CoreWebView2.Environment.CreateContextMenuItem(
                        "⚙️ Сменить адрес сервера Ufei Food",
                        null,
                        CoreWebView2ContextMenuItemKind.Command
                    );
                    item.CustomItemSelected += (_, _) => BeginInvoke(new Action(ChangeServerUrl));
                    args.MenuItems.Insert(0, item);
                };

                NavigateToApp(baseUrl);
            }
            catch (Exception)
            {
                var res = MessageBox.Show(
                    "На этом компьютере не установлен компонент Microsoft Edge WebView2 Runtime.\nНажмите «ОК», чтобы открыть страницу его загрузки.",
                    _appTitle,
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning
                );
                if (res == DialogResult.OK)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "https://microsoft.com",
                        UseShellExecute = true
                    });
                }
                Close();
            }
        }

        private async Task MonitorInternetLoopAsync()
        {
            var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.Zero };
            using var http = new HttpClient(handler);
            http.Timeout = TimeSpan.FromMilliseconds(2200);
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "UfeiFoodPOS/1.0");
            http.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };

            while (!IsDisposed)
            {
                bool ok = false;
                if (System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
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
                                ok = txt.TrimStart().StartsWith("[");
                            }
                        }
                    }
                    catch
                    {
                        ok = false;
                    }
                }

                _isRealOnline = ok;
                string p2pUrl = _p2pNode.DiscoveredMasterUrl;
                try
                {
                    if (_webView?.CoreWebView2 != null)
                    {
                        BeginInvoke(new Action(async () =>
                        {
                            try
                            {
                                string flag = ok ? "true" : "false";
                                await _webView.ExecuteScriptAsync(
                                    "window.__ufeiRealOnline=" + flag + ";window.__ufeiApiFailed=" + (!ok ? "true" : "false") + ";window.__ufeiP2pBase='" + p2pUrl + "';if(typeof updateNetBadge==='function')updateNetBadge();"
                                );
                            }
                            catch { }
                        }));
                    }
                }
                catch { }
                await Task.Delay(1500);
            }
        }
            prompt.Controls.Add(label); prompt.Controls.Add(textBox); prompt.Controls.Add(okBtn); prompt.AcceptButton = okBtn;
            return prompt.ShowDialog() == DialogResult.OK ? textBox.Text.Trim() : null;
        }
    }
}


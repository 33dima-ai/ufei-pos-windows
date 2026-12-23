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
        private bool _isFullscreen = false;
        private bool _forceOfflineServe = false;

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
            Load += async (_, _) => await InitAsync();
        }

        private void ChangeServerUrl()
        {
            string? newUrl = PromptServerUrl(GetSavedBaseUrl());
            if (!string.IsNullOrWhiteSpace(newUrl))
            {
                File.WriteAllText(_urlFile, newUrl);
                _forceOfflineServe = false;
                NavigateToApp(newUrl);
            }
        }

        private void MainForm_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11)
            {
                ToggleFullscreen();
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.U)
            {
                ChangeServerUrl();
            }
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

            try
            {
                var options = new CoreWebView2EnvironmentOptions(
                    "--allow-running-insecure-content --ignore-certificate-errors --kiosk-printing"
                );
                string userDataFolder = Path.Combine(_configDir, "WebView2_v5_" + _rolePath.Trim('/'));
                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);

                await _webView.EnsureCoreWebView2Async(env);
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;

                // 1. Отдаём локальную копию под доменом https://ufei.ru, если сети нет (сохраняет единый localStorage)
                _webView.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
                _webView.CoreWebView2.WebResourceRequested += (_, args) =>
                {
                    if (_forceOfflineServe && File.Exists(_offlineFile) && args.Request.Uri.Contains(_rolePath))
                    {
                        byte[] bytes = File.ReadAllBytes(_offlineFile);
                        var ms = new MemoryStream(bytes);
                        args.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                            ms, 200, "OK", "Content-Type: text/html; charset=utf-8"
                        );
                    }
                };

                // 2. После успешной загрузки (и ввода пароля) сохраняем рабочий экран на диск; при ошибке сети — включаем офлайн-копию
                _webView.CoreWebView2.NavigationCompleted += async (_, args) =>
                {
                    if (!args.IsSuccess && !_forceOfflineServe && File.Exists(_offlineFile))
                    {
                        _forceOfflineServe = true;
                        _webView.Reload();
                        return;
                    }

                    if (args.IsSuccess && !_forceOfflineServe)
                    {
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

        private async Task CaptureAuthorizedPageAsync()
        {
            try
            {
                // Сохраняем страницу только если пользователь уже вошёл (не экран ввода PIN-кода)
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
            string cleanBase = baseUrl.Trim().TrimEnd('/');
            if (!cleanBase.StartsWith("http://") && !cleanBase.StartsWith("https://"))
            {
                cleanBase = "https://" + cleanBase;
            }
            _webView.Source = new Uri(cleanBase + _rolePath);
        }

        private string GetSavedBaseUrl()
        {
            if (File.Exists(_urlFile))
            {
                return File.ReadAllText(_urlFile).Trim();
            }
            return "";
        }

        private string? PromptServerUrl(string defaultUrl)
        {
            using var prompt = new Form
            {
                Width = 420,
                Height = 195,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                Text = _appTitle + " — Настройка сервера",
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false,
                MinimizeBox = false,
                BackColor = Color.FromArgb(30, 30, 46),
                ForeColor = Color.White
            };

            var label = new Label
            {
                Left = 20,
                Top = 18,
                Width = 365,
                Text = "Введите адрес вашего сайта (например, https://ufei.ru):"
            };
            var textBox = new TextBox
            {
                Left = 20,
                Top = 48,
                Width = 365,
                Text = string.IsNullOrWhiteSpace(defaultUrl) ? "https://ufei.ru" : defaultUrl,
                Font = new Font("Segoe UI", 12F)
            };
            var okBtn = new Button
            {
                Text = "Сохранить и войти",
                Left = 215,
                Width = 170,
                Top = 98,
                Height = 38,
                DialogResult = DialogResult.OK,
                BackColor = Color.FromArgb(40, 167, 69),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };

            prompt.Controls.Add(label);
            prompt.Controls.Add(textBox);
            prompt.Controls.Add(okBtn);
            prompt.AcceptButton = okBtn;

            return prompt.ShowDialog() == DialogResult.OK ? textBox.Text.Trim() : null;
        }
    }
}

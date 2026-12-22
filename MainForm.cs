using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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
        private readonly WebView2 _webView;
        private readonly Panel _touchBar;
        private bool _isFullscreen = false;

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

            Text = _appTitle;
            Width = 1280;
            Height = 800;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 36);
            KeyPreview = true;

            _webView = new WebView2
            {
                Dock = DockStyle.Fill
            };

            // Компактная сенсорная панель в правом нижнем углу (не перекрывает кнопки кассы и меню)
            _touchBar = new Panel
            {
                Width = 136,
                Height = 34,
                BackColor = Color.FromArgb(42, 42, 62),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };

            var btnServer = new Button
            {
                Text = "⚙️ Адрес",
                Width = 88,
                Height = 30,
                Left = 2,
                Top = 2,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(58, 58, 82),
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnServer.FlatAppearance.BorderSize = 0;
            btnServer.Click += (_, _) => ChangeServerUrl();

            var btnFull = new Button
            {
                Text = "⛶",
                Width = 40,
                Height = 30,
                Left = 94,
                Top = 2,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(58, 58, 82),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnFull.FlatAppearance.BorderSize = 0;
            btnFull.Click += (_, _) => ToggleFullscreen();

            _touchBar.Controls.Add(btnServer);
            _touchBar.Controls.Add(btnFull);

            Controls.Add(_webView);
            Controls.Add(_touchBar);
            _touchBar.BringToFront();

            Resize += (_, _) => PositionTouchBar();
            KeyDown += MainForm_KeyDown;
            Load += async (_, _) =>
            {
                PositionTouchBar();
                await InitAsync();
            };
        }

        private void PositionTouchBar()
        {
            _touchBar.Left = ClientSize.Width - _touchBar.Width - 10;
            _touchBar.Top = ClientSize.Height - _touchBar.Height - 10;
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
            PositionTouchBar();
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
                    "--allow-running-insecure-content --disable-web-security"
                );
                string userDataFolder = Path.Combine(_configDir, "WebView2_" + _rolePath.Trim('/'));
                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);

                await _webView.EnsureCoreWebView2Async(env);
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;

                // Добавляем пункт «Сменить адрес сервера» и в контекстное меню (долгое нажатие пальцем)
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

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using static HellClockQoLSetup.Setup;

namespace HellClockQoLSetup
{
    internal static class Program
    {
        // Usage: HellClockQoL-Setup.exe [--install|--uninstall "<game dir>"] (no window; also used after elevation)
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && (args[0] == "--install" || args[0] == "--uninstall"))
            {
                try
                {
                    if (args[0] == "--install") Install(args[1], Console.WriteLine);
                    else Uninstall(args[1], Console.WriteLine);
                    return 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }
    }

    internal sealed class SetupForm : Form
    {
        readonly TextBox _path = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
        readonly Button _browse = new Button { Text = "...", Width = 36 };
        readonly Button _install = new Button { AutoSize = true };
        readonly Button _uninstall = new Button { AutoSize = true };
        readonly TextBox _log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

        public SetupForm()
        {
            Text = "Hell Clock QoL 0.8.0 — " + T("установка", "setup");
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(560, 330);
            MinimumSize = new Size(480, 300);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 2, RowCount = 5 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var intro = new Label
            {
                AutoSize = true, MaximumSize = new Size(530, 0), Margin = new Padding(0, 0, 0, 8),
                Text = T("Мод-оверлей: счётчик DPS, метки сундуков, роллы реликвий, оценка DPS благословений, рекомендации билда (F10 — импорт с maxroll).\nУстанавливает BepInEx 5.4.23.6, полные corlibs и мод. Игру нужно закрыть.",
                         "Overlay mod: DPS meter, chest markers, relic roll ranges, blessing DPS estimates, build advice (F10 imports from maxroll).\nInstalls BepInEx 5.4.23.6, full corlibs and the mod. Close the game first.")
            };
            layout.Controls.Add(intro, 0, 0); layout.SetColumnSpan(intro, 2);
            layout.Controls.Add(new Label { AutoSize = true, Text = T("Папка игры (где Hell Clock.exe):", "Game folder (with Hell Clock.exe):") }, 0, 1);
            layout.Controls.Add(_path, 0, 2);
            layout.Controls.Add(_browse, 1, 2);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 6) };
            buttons.Controls.Add(_install);
            buttons.Controls.Add(_uninstall);
            layout.Controls.Add(buttons, 0, 3); layout.SetColumnSpan(buttons, 2);
            layout.Controls.Add(_log, 0, 4); layout.SetColumnSpan(_log, 2);
            Controls.Add(layout);

            _browse.Click += (s, e) => Browse();
            _install.Click += (s, e) => Run(true);
            _uninstall.Click += (s, e) => Run(false);
            _path.TextChanged += (s, e) => Refresh();

            string found = FindGame();
            _path.Text = found ?? "";
            Log(found != null
                ? T("Игра найдена через Steam.", "Game found through Steam.")
                : T("Игра не найдена автоматически — укажите папку кнопкой «...».", "Game not found automatically: pick its folder with \"...\"."));
            Refresh();
        }

        new void Refresh()
        {
            string dir = _path.Text.Trim();
            bool game = IsGameDir(dir);
            bool installed = game && IsInstalled(dir);
            _install.Enabled = game;
            _uninstall.Enabled = installed;
            _install.Text = installed ? T("Переустановить / обновить", "Reinstall / update") : T("Установить", "Install");
            _uninstall.Text = T("Удалить", "Uninstall");
        }

        void Browse()
        {
            using (var d = new OpenFileDialog { Filter = "Hell Clock.exe|Hell Clock.exe", Title = T("Выберите Hell Clock.exe", "Select Hell Clock.exe") })
            {
                if (IsGameDir(_path.Text.Trim())) d.InitialDirectory = _path.Text.Trim();
                if (d.ShowDialog(this) == DialogResult.OK) _path.Text = Path.GetDirectoryName(d.FileName);
            }
        }

        void Log(string line) => _log.AppendText(line + Environment.NewLine);

        void Run(bool install)
        {
            string dir = _path.Text.Trim();
            if (GameRunning())
            {
                MessageBox.Show(this, T("Закройте игру и повторите.", "Close the game and try again."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!install && MessageBox.Show(this,
                    T("Удалить мод? Если BepInEx ставился этим установщиком и других модов нет, он будет удалён вместе с настройками и профилем билда.",
                      "Uninstall the mod? If BepInEx was installed by this setup and there are no other mods, it is removed too, with its settings and build profile."),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            try
            {
                if (install) Install(dir, Log); else Uninstall(dir, Log);
                Log(install
                    ? T("Готово. Запустите игру — первый запуск чуть дольше. F10 — импорт билда по ссылке maxroll из буфера обмена.",
                        "Done. Start the game; the first launch takes a bit longer. F10 imports a build from a maxroll link in the clipboard.")
                    : T("Готово.", "Done."));
            }
            catch (UnauthorizedAccessException)
            {
                Log(T("Нет прав на запись в папку игры — запрашиваю права администратора.", "No write access to the game folder: asking for administrator rights."));
                RunElevated(install, dir);
            }
            catch (Exception ex)
            {
                Log(T("Ошибка: ", "Error: ") + ex.Message);
            }
            Refresh();
        }

        void RunElevated(bool install, string dir)
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, $"{(install ? "--install" : "--uninstall")} \"{dir}\"")
                { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit();
                    Log(p.ExitCode == 0 ? T("Готово (с правами администратора).", "Done (as administrator).") : T("Не удалось, код " + p.ExitCode, "Failed, code " + p.ExitCode));
                }
            }
            catch (Win32Exception) { Log(T("Отменено.", "Cancelled.")); }
        }
    }
}

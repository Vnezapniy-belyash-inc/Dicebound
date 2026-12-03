using System.Diagnostics;

internal static class Program
{
    private const string Title = "Установка Dicebound";

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            if (args.Length != 0)
                return RunSetup(args);

            using var dialog = new Form
            {
                Text = Title,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                AutoScaleMode = AutoScaleMode.Dpi,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterScreen
            };
            using var path = new TextBox
            {
                Width = 360,
                Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dicebound")
            };
            using var browse = new Button { Text = "Обзор…", AutoSize = true };
            using var install = new Button { Text = "Установить", AutoSize = true };
            using var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
            using var actions = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
            actions.Controls.AddRange([install, cancel]);
            using var layout = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                Padding = new Padding(12),
                Dock = DockStyle.Fill
            };
            layout.Controls.Add(new Label { Text = "Папка установки", AutoSize = true }, 0, 0);
            layout.Controls.Add(path, 0, 1);
            layout.Controls.Add(browse, 1, 1);
            layout.Controls.Add(actions, 0, 2);
            layout.SetColumnSpan(actions, 2);
            dialog.Controls.Add(layout);
            dialog.AcceptButton = install;
            dialog.CancelButton = cancel;

            browse.Click += (_, _) =>
            {
                using var picker = new FolderBrowserDialog
                {
                    Description = "Выберите папку для установки Dicebound",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = true,
                    InitialDirectory = Directory.Exists(path.Text) ? path.Text : ""
                };
                if (picker.ShowDialog(dialog) == DialogResult.OK)
                    path.Text = picker.SelectedPath;
            };
            install.Click += (_, _) =>
            {
                try
                {
                    path.Text = GetInstallPath(path.Text);
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    MessageBox.Show(dialog, error.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    path.Focus();
                }
            };

            return dialog.ShowDialog() == DialogResult.OK ? RunSetup(["--installto", path.Text]) : 0;
        }
        catch (Exception error)
        {
            MessageBox.Show($"Не удалось запустить установку Dicebound.\n\n{error.Message}",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static string GetInstallPath(string input)
    {
        input = input.Trim();
        if (!Path.IsPathFullyQualified(input))
            throw new ArgumentException("Укажите полный путь к папке установки.");

        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (path == Path.GetPathRoot(path))
            throw new ArgumentException("Выберите отдельную папку внутри диска.");

        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
            && !(File.Exists(Path.Combine(path, "Update.exe"))
                && File.Exists(Path.Combine(path, "current", "DiceboundLauncher.exe"))))
        {
            throw new ArgumentException("Выберите пустую папку или папку с установленным Dicebound.");
        }

        return path;
    }

    private static int RunSetup(string[] args)
    {
        using var payload = typeof(Program).Assembly.GetManifestResourceStream("VelopackSetup.exe")
            ?? throw new InvalidOperationException("В установщике отсутствует пакет Dicebound.");
        var tempDirectory = Directory.CreateTempSubdirectory("DiceboundSetup-");
        string setupPath = Path.Combine(tempDirectory.FullName, "Dicebound-win-Setup.exe");

        try
        {
            using (var file = File.OpenWrite(setupPath))
                payload.CopyTo(file);

            var start = new ProcessStartInfo(setupPath) { UseShellExecute = false };
            foreach (string argument in args)
                start.ArgumentList.Add(argument);

            using var setup = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить Velopack.");
            setup.WaitForExit();
            return setup.ExitCode;
        }
        finally
        {
            try
            {
                File.Delete(setupPath);
                tempDirectory.Delete();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

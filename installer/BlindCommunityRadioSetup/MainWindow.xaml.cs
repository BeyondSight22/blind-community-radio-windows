using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Microsoft.Win32;

namespace BlindCommunityRadioSetup;

public partial class MainWindow : Window
{
    private const string AppName = "Blind Community Radio";
    private const string AppVersion = "0.1.12";

    private static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", AppName);

    private bool _installed;
    private bool _installing;

    public MainWindow()
    {
        InitializeComponent();
        ShowWelcome();
        Loaded += (_, _) => PrimaryButton.Focus();
    }

    private void ShowWelcome()
    {
        HeadingText.Text = "Welcome to Blind Community Radio Setup";
        AutomationProperties.SetName(HeadingText,
            $"Welcome to Blind Community Radio Setup, version {AppVersion}");
        StepText.Text = "Step 1 of 3: Welcome";
        AutomationProperties.SetName(StepText, "Step 1 of 3, Welcome");
        SetStatus(
            $"This installs Blind Community Radio {AppVersion} for your user account only, " +
            $"in {InstallDir}. No administrator password is needed. " +
            "Start Menu and Desktop shortcuts will be added, with an uninstall entry. " +
            "The app is not signed yet, so Windows SmartScreen may warn when you first run setup: " +
            "choose More info, then Run anyway. Press Enter to install.");
        PrimaryButton.Content = "Install";
        AutomationProperties.SetName(PrimaryButton, "Install Blind Community Radio");
        SecondaryButton.Content = "Cancel";
        AutomationProperties.SetName(SecondaryButton, "Cancel setup");
    }

    private void OnSecondaryClick(object sender, RoutedEventArgs e)
    {
        if (!_installing)
        {
            Close();
        }
    }

    private async void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (_installed)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(InstallDir, "Blind Community Radio.exe"),
                    WorkingDirectory = InstallDir,
                    UseShellExecute = true
                });
                Close();
            }
            catch (Exception ex)
            {
                SetStatus($"Blind Community Radio is installed, but it could not be started: {ex.Message} " +
                          "You can start it from the Start Menu or Desktop shortcut, or press Close.");
                SecondaryButton.Focus();
            }
            return;
        }

        if (_installing)
        {
            return;
        }

        _installing = true;
        PrimaryButton.IsEnabled = false;
        SecondaryButton.IsEnabled = false;
        HeadingText.Text = "Installing Blind Community Radio";
        AutomationProperties.SetName(HeadingText, "Installing Blind Community Radio");
        StepText.Text = "Step 2 of 3: Installing";
        AutomationProperties.SetName(StepText, "Step 2 of 3, Installing");
        InstallProgress.Value = 0;
        InstallProgress.Visibility = Visibility.Visible;
        SetStatus("Installing Blind Community Radio. Please wait.");

        var progress = new Progress<(int Percent, string Message)>(report =>
        {
            InstallProgress.Value = report.Percent;
            AutomationProperties.SetName(InstallProgress,
                $"Installation progress, {report.Percent} percent");
            if (!string.IsNullOrEmpty(report.Message))
            {
                SetStatus(report.Message);
            }
        });

        try
        {
            await Task.Run(() => Install(progress));
            _installed = true;
            _installing = false;
            InstallProgress.Value = 100;
            AutomationProperties.SetName(InstallProgress, "Installation progress, 100 percent");
            HeadingText.Text = "Blind Community Radio is installed";
            AutomationProperties.SetName(HeadingText, "Blind Community Radio is installed");
            StepText.Text = "Step 3 of 3: Finish";
            AutomationProperties.SetName(StepText, "Step 3 of 3, Finish");
            SetStatus(
                $"Blind Community Radio {AppVersion} is installed in {InstallDir}, " +
                "with Start Menu and Desktop shortcuts. " +
                "Press Enter to launch it now, or Tab to Close to finish without launching.");
            PrimaryButton.Content = "Launch now";
            AutomationProperties.SetName(PrimaryButton, "Launch Blind Community Radio now");
            SecondaryButton.Content = "Close";
            AutomationProperties.SetName(SecondaryButton, "Close setup");
            PrimaryButton.IsEnabled = true;
            SecondaryButton.IsEnabled = true;
            PrimaryButton.Focus();
        }
        catch (Exception ex)
        {
            _installing = false;
            InstallProgress.Visibility = Visibility.Collapsed;
            HeadingText.Text = "Installation did not finish";
            AutomationProperties.SetName(HeadingText, "Installation did not finish");
            StepText.Text = "Step 1 of 3: Welcome";
            AutomationProperties.SetName(StepText, "Step 1 of 3, Welcome");
            SetStatus($"Installation failed: {ex.Message} Press Enter to try installing again, or Tab to Cancel.");
            PrimaryButton.Content = "Install";
            AutomationProperties.SetName(PrimaryButton, "Install Blind Community Radio");
            PrimaryButton.IsEnabled = true;
            SecondaryButton.IsEnabled = true;
            PrimaryButton.Focus();
        }
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
        AutomationProperties.SetName(StatusText, message);
        var peer = FrameworkElementAutomationPeer.FromElement(StatusText)
                   ?? FrameworkElementAutomationPeer.CreatePeerForElement(StatusText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static void Install(IProgress<(int Percent, string Message)> progress)
    {
        var installDir = InstallDir;
        Directory.CreateDirectory(installDir);

        // Stop a running copy so its files can be replaced on upgrade.
        foreach (var process in Process.GetProcessesByName("Blind Community Radio"))
        {
            try
            {
                process.Kill();
                process.WaitForExit(5000);
            }
            catch
            {
                // If it will not stop, extraction below reports the locked file.
            }
        }

        using var payload = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("Installer payload is missing.");
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        var total = Math.Max(1, archive.Entries.Count);
        var done = 0;
        var lastAnnounced = -1;
        foreach (var entry in archive.Entries)
        {
            var destination = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
            if (destination.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destination);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: true);
                }
            }

            done++;
            var percent = done * 80 / total;
            // Announce in quarters so progress is heard without chatter.
            var quarter = percent / 20;
            if (quarter != lastAnnounced && percent < 80)
            {
                lastAnnounced = quarter;
                progress.Report((percent,
                    percent == 0
                        ? "Installing Blind Community Radio. Copying files."
                        : $"Installing. {percent} percent."));
            }
            else
            {
                progress.Report((percent, ""));
            }
        }

        var exePath = Path.Combine(installDir, "Blind Community Radio.exe");
        progress.Report((85, "Files copied. Adding Start Menu and Desktop shortcuts."));
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Blind Community Radio.lnk"),
            exePath, installDir);
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Blind Community Radio.lnk"),
            exePath, installDir);
        progress.Report((95, "Shortcuts added. Adding the uninstall entry."));
        WriteUninstaller(installDir, exePath);
        progress.Report((100, ""));
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows Script Host is unavailable.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetPath;
        shortcut.WorkingDirectory = workingDirectory;
        shortcut.Description = "Blind Community Radio";
        shortcut.Save();
    }

    private static void WriteUninstaller(string installDir, string exePath)
    {
        var startShortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Blind Community Radio.lnk");
        var desktopShortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Blind Community Radio.lnk");
        var uninstallScript = Path.Combine(installDir, "Uninstall Blind Community Radio.bat");
        // No pause at the end: the window closes itself. A detached helper
        // removes the install folder after this script has let go of it.
        File.WriteAllText(uninstallScript, string.Join("\r\n",
            "@echo off",
            "echo Removing Blind Community Radio...",
            "taskkill /IM \"Blind Community Radio.exe\" /F >nul 2>&1",
            "timeout /t 1 /nobreak >nul",
            $"del \"{startShortcut}\" 2>nul",
            $"del \"{desktopShortcut}\" 2>nul",
            "reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BlindCommunityRadio\" /f >nul 2>&1",
            $"cd /d \"{Path.GetTempPath()}\"",
            $"start \"\" /min cmd /c \"timeout /t 2 /nobreak >nul & rmdir /s /q \"\"{installDir}\"\"\"",
            "echo Blind Community Radio has been removed.",
            "timeout /t 2 /nobreak >nul",
            ""));

        using var key = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BlindCommunityRadio");
        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", AppVersion);
        key.SetValue("Publisher", "Blind Community Radio");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", exePath);
        key.SetValue("UninstallString", $"\"{uninstallScript}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }
}

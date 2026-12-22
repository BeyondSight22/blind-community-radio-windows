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
    private const string AppVersion = "0.1.5";

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => InstallButton.Focus();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        SetStatus("Installing Blind Community Radio. Please wait.");

        try
        {
            var installDir = await Task.Run(Install);
            SetStatus("Blind Community Radio is installed. Starting it now.");
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(installDir, "Blind Community Radio.exe"),
                WorkingDirectory = installDir,
                UseShellExecute = true
            });
            await Task.Delay(1200);
            Close();
        }
        catch (Exception ex)
        {
            SetStatus($"Installation failed: {ex.Message}");
            InstallButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            InstallButton.Focus();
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

    private static string Install()
    {
        var installDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", AppName);
        Directory.CreateDirectory(installDir);

        using var payload = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("Installer payload is missing.");
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            var destination = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
            if (!destination.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }

        var exePath = Path.Combine(installDir, "Blind Community Radio.exe");
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Blind Community Radio.lnk"),
            exePath, installDir);
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Blind Community Radio.lnk"),
            exePath, installDir);
        WriteUninstaller(installDir, exePath);
        return installDir;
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
        var uninstallScript = Path.Combine(installDir, "Uninstall Blind Community Radio.bat");
        File.WriteAllText(uninstallScript, string.Join("\r\n",
            "@echo off",
            "echo Removing Blind Community Radio...",
            $"del \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Blind Community Radio.lnk")}\" 2>nul",
            $"del \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Blind Community Radio.lnk")}\" 2>nul",
            "reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BlindCommunityRadio\" /f >nul 2>&1",
            $"cd /d \"{Path.GetTempPath()}\"",
            $"rmdir /s /q \"{installDir}\"",
            "echo Blind Community Radio has been removed.",
            "pause",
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

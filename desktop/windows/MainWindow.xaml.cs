using System.Diagnostics;
using System.IO;
using System.Windows;

namespace XtMapper.Windows;

public sealed class AndroidDevice
{
    public string Serial { get; init; } = "";
    public string State { get; init; } = "";
    public string Model { get; init; } = "";
    public string DisplayName => string.IsNullOrWhiteSpace(Model) ? $"{Serial} ({State})" : $"{Model} — {Serial} ({State})";
}

public partial class MainWindow : Window
{
    private Process? _mirrorProcess;
    private string? _adbPath;
    private string? _scrcpyPath;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshDevicesAsync();
        Closed += (_, _) => StopMirror();
    }

    private static string? FindExecutable(string name, string? localPath)
    {
        if (!string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath)) return localPath;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private string? FindRuntime(string relative)
    {
        var candidates = new[] { Path.Combine(AppContext.BaseDirectory, "runtime", relative), Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "runtime", relative)) };
        return candidates.FirstOrDefault(File.Exists);
    }

    private async Task RefreshDevicesAsync()
    {
        RefreshButton.IsEnabled = false;
        DeviceHint.Text = "Procurando dispositivos autorizados…";
        try
        {
            _adbPath = FindExecutable("adb.exe", FindRuntime(Path.Combine("platform-tools", "adb.exe")));
            _scrcpyPath = FindExecutable("scrcpy.exe", FindRuntime(Path.Combine("scrcpy", "scrcpy.exe")));
            if (_adbPath is null)
            {
                DevicePicker.ItemsSource = null;
                DeviceHint.Text = "ADB não encontrado. Instale Android Platform Tools ou coloque adb.exe em runtime/platform-tools.";
                SetStatus("ADB não localizado", "O cliente precisa do Android Platform Tools para detectar o celular.");
                return;
            }
            var output = await RunCaptureAsync(_adbPath, "devices -l");
            var devices = ParseDevices(output);
            DevicePicker.ItemsSource = devices;
            DevicePicker.SelectedIndex = devices.Count > 0 ? 0 : -1;
            DeviceHint.Text = devices.Count == 0 ? "Nenhum Android autorizado. Confira o cabo, a depuração USB e a autorização na tela do celular." : $"{devices.Count} dispositivo(s) detectado(s).";
            if (devices.Count > 0) SetStatus("Dispositivo pronto", "Selecione o aparelho e clique em Espelhar tela.");
            else SetStatus("Aguardando Android", "Conecte o celular por USB e autorize a chave RSA do computador.");
        }
        catch (Exception ex) { DeviceHint.Text = ex.Message; SetStatus("Falha ao consultar ADB", ex.Message); }
        finally { RefreshButton.IsEnabled = true; }
    }

    private static List<AndroidDevice> ParseDevices(string output)
    {
        var result = new List<AndroidDevice>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[1] != "device") continue;
            var modelPart = parts.FirstOrDefault(p => p.StartsWith("model:", StringComparison.Ordinal));
            result.Add(new AndroidDevice { Serial = parts[0], State = parts[1], Model = modelPart is null ? "" : modelPart["model:".Length..].Replace('_', ' ') });
        }
        return result;
    }

    private static async Task<string> RunCaptureAsync(string file, string arguments)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(file, arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException(await stderr);
        return await stdout;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (DevicePicker.SelectedItem is not AndroidDevice device) { SetStatus("Selecione um dispositivo", "Atualize a lista e escolha um Android autorizado."); return; }
        if (_scrcpyPath is null) { SetStatus("scrcpy não localizado", "Instale uma versão recente do scrcpy e adicione scrcpy.exe ao PATH ou coloque-o em runtime/scrcpy."); return; }
        StopMirror();
        try
        {
            var start = new ProcessStartInfo(_scrcpyPath) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(_scrcpyPath)! };
            start.ArgumentList.Add("--serial"); start.ArgumentList.Add(device.Serial);
            start.ArgumentList.Add("--no-control"); start.ArgumentList.Add("--window-title");
            start.ArgumentList.Add($"XtMapper — {(string.IsNullOrWhiteSpace(device.Model) ? device.Serial : device.Model)}");
            _mirrorProcess = Process.Start(start) ?? throw new InvalidOperationException("Não foi possível iniciar o scrcpy.");
            _mirrorProcess.EnableRaisingEvents = true;
            _mirrorProcess.Exited += (_, _) => Dispatcher.Invoke(() =>
            {
                DisconnectButton.IsEnabled = false; ConnectButton.IsEnabled = true;
                SetStatus("Espelhamento encerrado", "A janela scrcpy foi fechada.");
            });
            ConnectButton.IsEnabled = false; DisconnectButton.IsEnabled = true;
            SetStatus("Espelhamento iniciado", $"Vídeo de {device.DisplayName}. O scrcpy está em modo --no-control.");
        }
        catch (Exception ex) { SetStatus("Não foi possível iniciar", ex.Message); }
    }

    private void Disconnect_Click(object sender, RoutedEventArgs e) => StopMirror();

    private void StopMirror()
    {
        try
        {
            if (_mirrorProcess is { HasExited: false }) { _mirrorProcess.Kill(entireProcessTree: true); _mirrorProcess.WaitForExit(2000); }
        }
        catch { }
        finally
        {
            _mirrorProcess?.Dispose(); _mirrorProcess = null;
            if (IsLoaded) { DisconnectButton.IsEnabled = false; ConnectButton.IsEnabled = true; }
        }
    }

    private void SetStatus(string title, string details) { StatusTitle.Text = title; StatusText.Text = details; }
}
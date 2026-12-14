using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Input;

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
    private TcpClient? _inputClient;
    private StreamWriter? _inputWriter;
    private readonly object _inputLock = new();
    private readonly HashSet<int> _pressedHostKeys = new();
    private Point? _lastMousePosition;

    private static readonly Dictionary<int, int> EvdevKeyCodes = new()
    {
        [0x41]=30,[0x42]=48,[0x43]=46,[0x44]=32,[0x45]=18,[0x46]=33,[0x47]=34,
        [0x48]=35,[0x49]=23,[0x4A]=36,[0x4B]=37,[0x4C]=38,[0x4D]=50,[0x4E]=49,
        [0x4F]=24,[0x50]=25,[0x51]=16,[0x52]=19,[0x53]=31,[0x54]=20,[0x55]=22,
        [0x56]=47,[0x57]=17,[0x58]=45,[0x59]=21,[0x5A]=44,
        [0x30]=11,[0x31]=2,[0x32]=3,[0x33]=4,[0x34]=5,[0x35]=6,[0x36]=7,
        [0x37]=8,[0x38]=9,[0x39]=10,
        [0x20]=57,[0x0D]=28,[0x1B]=1,[0x09]=15,[0x08]=14,
        [0x10]=42,[0xA0]=42,[0xA1]=54,[0x11]=29,[0xA2]=29,[0xA3]=97,[0x12]=56,[0xA4]=56,[0xA5]=100,
        [0x25]=105,[0x26]=103,[0x27]=106,[0x28]=108,
        [0x21]=104,[0x22]=109,[0x24]=102,[0x23]=107,[0x2D]=110,[0x2E]=111,
        [0x70]=59,[0x71]=60,[0x72]=61,[0x73]=62,[0x74]=63,[0x75]=64,
        [0x76]=65,[0x77]=66,[0x78]=67,[0x79]=68,[0x7A]=87,[0x7B]=88
    };

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshDevicesAsync();
        Closed += (_, _) => { DisconnectInputBridge(); StopMirror(); };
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


    private async void InputBridge_Click(object sender, RoutedEventArgs e)
    {
        if (_inputClient is not null) { DisconnectInputBridge(); return; }
        if (DevicePicker.SelectedItem is not AndroidDevice device || _adbPath is null)
        {
            InputStatus.Text = "Conecte e selecione um Android antes de ativar o controle.";
            return;
        }
        try
        {
            InputStatus.Text = "Preparando canal seguro do XtMapper…";
            await RunCaptureAsync(_adbPath, "forward tcp:27183 localabstract:xtmapper-input");
            var token = (await RunCaptureAsync(_adbPath, "shell cat /data/local/tmp/xtmapper-input.token")).Trim();
            if (token.Length != 64) throw new InvalidOperationException("Token do XtMapper não encontrado. Inicie primeiro o serviço de mapeamento no Android.");
            var client = new TcpClient();
            Exception? connectError = null;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    await client.ConnectAsync("127.0.0.1", 27183).WaitAsync(TimeSpan.FromSeconds(3));
                    connectError = null;
                    break;
                }
                catch (Exception ex)
                {
                    connectError = ex;
                    client.Dispose();
                    client = new TcpClient();
                    await Task.Delay(300);
                }
            }
            if (connectError is not null) throw new InvalidOperationException("O serviço Android ainda não abriu o canal de entrada. Confirme se o mapeamento está ativo.", connectError);
            client.ReceiveTimeout = 5000;
            var writer = new StreamWriter(client.GetStream(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            var reader = new StreamReader(client.GetStream(), System.Text.Encoding.UTF8, false, 1024, leaveOpen: true);
            await writer.WriteLineAsync($"AUTH {token}");
            var response = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (response != "OK 1") { client.Dispose(); throw new InvalidOperationException("O Android rejeitou a autenticação do canal de controle."); }
            _inputClient = client;
            _inputWriter = writer;
            InputBridgeButton.Content = "Desconectar controle";
            InputStatus.Text = $"Controle conectado a {device.DisplayName}. Clique nesta janela para enviar teclado e mouse.";
            Activate();
            Focus();
        }
        catch (Exception ex)
        {
            try { await RunCaptureAsync(_adbPath, "forward --remove tcp:27183"); } catch { }
            InputStatus.Text = "Falha no controle: " + ex.Message;
        }
    }

    private void SendInputCommand(string command)
    {
        lock (_inputLock)
        {
            try
            {
                if (_inputWriter is null) return;
                _inputWriter.WriteLine(command);
            }
            catch (Exception ex) { InputStatus.Text = "Canal de controle interrompido: " + ex.Message; }
        }
    }

    private static int? GetEvdevKey(Key key)
    {
        if (key == Key.System) return null;
        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        return EvdevKeyCodes.TryGetValue(virtualKey, out var code) ? code : null;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var code = GetEvdevKey(e.Key);
        if (_inputClient is null || code is null || e.IsRepeat) return;
        if (_pressedHostKeys.Add(code.Value)) SendInputCommand($"KEY {code.Value} DOWN");
        e.Handled = true;
    }

    private void Window_KeyUp(object sender, KeyEventArgs e)
    {
        var code = GetEvdevKey(e.Key);
        if (_inputClient is null || code is null) return;
        if (_pressedHostKeys.Remove(code.Value)) SendInputCommand($"KEY {code.Value} UP");
        e.Handled = true;
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_inputClient is null) return;
        var position = e.GetPosition(this);
        if (_lastMousePosition is Point previous)
        {
            var dx = Math.Clamp((int)Math.Round(position.X - previous.X), -2000, 2000);
            var dy = Math.Clamp((int)Math.Round(position.Y - previous.Y), -2000, 2000);
            if (dx != 0) SendInputCommand($"MOUSE 0 {dx}");
            if (dy != 0) SendInputCommand($"MOUSE 1 {dy}");
        }
        _lastMousePosition = position;
    }

    private void Window_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_inputClient is null) return;
        var code = e.ChangedButton switch { MouseButton.Left => 272, MouseButton.Right => 273, MouseButton.Middle => 274, _ => 0 };
        if (code != 0) SendInputCommand($"MOUSE {code} 1");
    }

    private void Window_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_inputClient is null) return;
        var code = e.ChangedButton switch { MouseButton.Left => 272, MouseButton.Right => 273, MouseButton.Middle => 274, _ => 0 };
        if (code != 0) SendInputCommand($"MOUSE {code} 0");
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_inputClient is null) return;
        var steps = e.Delta / 120;
        if (steps != 0) SendInputCommand($"MOUSE 8 {steps}");
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_inputClient is null) return;
        SendInputCommand("RELEASE");
        _pressedHostKeys.Clear();
        _lastMousePosition = null;
    }

    private void DisconnectInputBridge()
    {
        SendInputCommand("RELEASE");
        lock (_inputLock)
        {
            try { _inputWriter?.Dispose(); } catch { }
            try { _inputClient?.Dispose(); } catch { }
            _inputWriter = null;
            _inputClient = null;
            _pressedHostKeys.Clear();
            _lastMousePosition = null;
        }
        if (_adbPath is not null)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(_adbPath, "forward --remove tcp:27183") { UseShellExecute = false, CreateNoWindow = true });
                process?.WaitForExit(1500);
            }
            catch { }
        }
        if (IsLoaded)
        {
            InputBridgeButton.Content = "Conectar teclado/mouse";
            InputStatus.Text = "Controle do Windows: desconectado";
        }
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
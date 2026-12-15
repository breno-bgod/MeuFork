using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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

public sealed record ProfileEntry(string Name, string PackageName, bool Enabled)
{
    public override string ToString() => $"{Name} — {PackageName}";
}

public partial class MainWindow : Window
{
    private Process? _mirrorProcess;
    private string? _adbPath;
    private string? _scrcpyPath;
    private string? _mirrorWindowTitle;
    private MirrorWindowHost? _mirrorHost;
    private TcpClient? _inputClient;
    private int? _inputForwardPort;
    private StreamWriter? _inputWriter;
    private StreamReader? _inputReader;
    private string? _loadedProfileName;
    private string? _loadedProfileRevision;
    private readonly object _inputLock = new();
    private readonly HashSet<int> _pressedHostKeys = new();
    private readonly HashSet<int> _pressedHostButtons = new();
    private Point? _lastMousePosition;
    private Point? _lastHookMousePosition;
    private IntPtr _keyboardHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;
    private readonly HookProc _keyboardHookProc;
    private readonly HookProc _mouseHookProc;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardHookData { public uint VirtualKey; public uint ScanCode; public uint Flags; public uint Time; public UIntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookData { public NativePoint Point; public uint MouseData; public uint Flags; public uint Time; public UIntPtr ExtraInfo; }

    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_MOUSEWHEEL = 0x020A;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string windowName);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    private static readonly Dictionary<int, int> EvdevKeyCodes = new()
    {
        [0x41]=30,[0x42]=48,[0x43]=46,[0x44]=32,[0x45]=18,[0x46]=33,[0x47]=34,
        [0x48]=35,[0x49]=23,[0x4A]=36,[0x4B]=37,[0x4C]=38,[0x4D]=50,[0x4E]=49,
        [0x4F]=24,[0x50]=25,[0x51]=16,[0x52]=19,[0x53]=31,[0x54]=20,[0x55]=22,
        [0x56]=47,[0x57]=17,[0x58]=45,[0x59]=21,[0x5A]=44,
        [0x30]=11,[0x31]=2,[0x32]=3,[0x33]=4,[0x34]=5,[0x35]=6,[0x36]=7,
        [0x37]=8,[0x38]=9,[0x39]=10,
        [0x20]=57,[0x0D]=28,[0x1B]=1,[0x09]=15,[0x08]=14,
        [0x10]=42,[0xA0]=42,[0xA1]=54,[0x11]=29,[0xA2]=29,[0xA3]=97,
        [0x25]=105,[0x26]=103,[0x27]=106,[0x28]=108,
        [0x21]=104,[0x22]=109,[0x24]=102,[0x23]=107,[0x2D]=110,[0x2E]=111,
        [0x70]=59,[0x71]=60,[0x72]=61,[0x73]=62,[0x74]=63,[0x75]=64,
        [0x76]=65,[0x77]=66,[0x78]=67,[0x79]=68,[0x7A]=87,[0x7B]=88
    };

    public MainWindow()
    {
        _keyboardHookProc = KeyboardHookCallback;
        _mouseHookProc = MouseHookCallback;
        InitializeComponent();
        _mirrorHost = new MirrorWindowHost();
        MirrorHostSlot.Content = _mirrorHost;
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

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (DevicePicker.SelectedItem is not AndroidDevice device) { SetStatus("Selecione um dispositivo", "Atualize a lista e escolha um Android autorizado."); return; }
        if (_scrcpyPath is null) { SetStatus("scrcpy não localizado", "Instale uma versão recente do scrcpy e adicione scrcpy.exe ao PATH ou coloque-o em runtime/scrcpy."); return; }
        StopMirror();
        try
        {
            var start = new ProcessStartInfo(_scrcpyPath) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(_scrcpyPath)! };
            start.ArgumentList.Add("--serial"); start.ArgumentList.Add(device.Serial);
            var mirrorTitle = $"XtMapper Mirror — {device.Serial}";
            _mirrorWindowTitle = mirrorTitle;
            start.ArgumentList.Add("--no-control");
            start.ArgumentList.Add("--window-borderless");
            start.ArgumentList.Add("--window-title");
            start.ArgumentList.Add(mirrorTitle);
            _mirrorProcess = Process.Start(start) ?? throw new InvalidOperationException("Não foi possível iniciar o scrcpy.");
            _mirrorProcess.EnableRaisingEvents = true;
            _mirrorProcess.Exited += (_, _) => Dispatcher.Invoke(() =>
            {
                ReleaseHostInput();
                _mirrorHost?.Detach();
                MirrorPlaceholder.Visibility = Visibility.Visible;
                DisconnectButton.IsEnabled = false; ConnectButton.IsEnabled = true;
                SetStatus("Espelhamento encerrado", "A janela scrcpy foi fechada.");
            });
            ConnectButton.IsEnabled = false; DisconnectButton.IsEnabled = true;
            SetStatus("Conectando vídeo", $"Preparando a tela de {device.DisplayName} dentro desta janela…");
            var attached = await AttachMirrorWindowAsync(mirrorTitle, _mirrorProcess.Id);
            if (attached)
            {
                MirrorPlaceholder.Visibility = Visibility.Collapsed;
                SetStatus("Espelhamento iniciado", $"Tela de {device.DisplayName} integrada ao XtMapper.");
            }
            else
            {
                SetStatus("Vídeo não integrado", "O scrcpy abriu, mas sua janela não foi localizada para incorporação. Verifique se está usando uma versão compatível.");
            }
        }
        catch (Exception ex) { SetStatus("Não foi possível iniciar", ex.Message); }
    }


    private async Task<bool> AttachMirrorWindowAsync(string title, int processId)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (_mirrorProcess is null || _mirrorProcess.HasExited) return false;
            var window = FindWindow(null, title);
            if (window != IntPtr.Zero)
            {
                GetWindowThreadProcessId(window, out var ownerProcessId);
                if (ownerProcessId == (uint)processId && _mirrorHost?.Attach(window) == true)
                    return true;
            }
            await Task.Delay(250);
        }
        return false;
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
            var forwardResult = (await RunCaptureAsync(_adbPath, "forward tcp:0 localabstract:xtmapper-input")).Trim();
            if (!int.TryParse(forwardResult, out var forwardPort) || forwardPort is < 1 or > 65535)
                throw new InvalidOperationException("O ADB não retornou uma porta local válida para o canal de controle.");
            _inputForwardPort = forwardPort;
            var token = (await RunCaptureAsync(_adbPath, "shell cat /data/local/tmp/xtmapper-input.token")).Trim();
            if (token.Length != 64) throw new InvalidOperationException("Token do XtMapper não encontrado. Inicie primeiro o serviço de mapeamento no Android.");
            var client = new TcpClient();
            Exception? connectError = null;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    await client.ConnectAsync("127.0.0.1", _inputForwardPort!.Value).WaitAsync(TimeSpan.FromSeconds(3));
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
            _inputReader = reader;
            InstallInputHooks();
            InputBridgeButton.Content = "Desconectar controle";
            InputStatus.Text = $"Controle conectado a {device.DisplayName}. Foque a janela do espelhamento scrcpy para jogar; a janela XtMapper também recebe comandos quando estiver em foco.";
            Activate();
            Focus();
        }
        catch (Exception ex)
        {
            DisconnectInputBridge();
            InputStatus.Text = "Falha no controle: " + ex.Message;
        }
    }

    private static string EncodeProtocol(string value) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));

    private static string DecodeProtocol(string value) =>
        System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value));

    private async Task<string> SendProfileRequestAsync(string command)
    {
        if (_inputWriter is null || _inputReader is null || _inputClient is null)
            throw new InvalidOperationException("Conecte primeiro a ponte de controle Android.");
        lock (_inputLock) _inputWriter.WriteLine(command);
        var first = await _inputReader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
        if (first is null || first.StartsWith("ERR", StringComparison.Ordinal))
            throw new InvalidOperationException(first ?? "O Android encerrou a conexão.");
        return first;
    }

    private async void LoadProfiles_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ProfileStatus.Text = "Lendo perfis salvos no Android…";
            var first = await SendProfileRequestAsync("PROFILE_LIST");
            if (!first.StartsWith("PROFILE_COUNT ", StringComparison.Ordinal))
                throw new InvalidOperationException("Resposta inesperada ao listar perfis.");
            var entries = new List<ProfileEntry>();
            while (true)
            {
                var line = await _inputReader!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
                if (line is null || line == "END") break;
                var parts = line.Split(' ');
                if (parts.Length != 4 || parts[0] != "PROFILE") continue;
                entries.Add(new ProfileEntry(DecodeProtocol(parts[1]), parts[2] == "-" ? "" : DecodeProtocol(parts[2]), parts[3] == "1"));
            }
            ProfilePicker.ItemsSource = entries;
            ProfilePicker.SelectedIndex = entries.Count > 0 ? 0 : -1;
            ProfileStatus.Text = $"{entries.Count} perfil(is) carregado(s) do Android.";
        }
        catch (Exception ex) { ProfileStatus.Text = "Falha ao listar perfis: " + ex.Message; }
    }

    private async void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilePicker.SelectedItem is not ProfileEntry profile) return;
        try
        {
            var first = await SendProfileRequestAsync("PROFILE_GET " + EncodeProtocol(profile.Name));
            var fields = first.Split(' ', 3);
            if (fields.Length != 3 || fields[0] != "PROFILE_DATA" || fields[1].Length != 64)
                throw new InvalidOperationException("Resposta inesperada ao abrir perfil.");
            _loadedProfileName = profile.Name;
            _loadedProfileRevision = fields[1];
            ProfileLines.Text = DecodeProtocol(fields[2]);
            var end = await _inputReader!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if (end != "END") throw new InvalidOperationException("Fim de resposta do perfil não recebido.");
            ProfileStatus.Text = $"Editando “{profile.Name}”. Regras desconhecidas são preservadas se mantidas no texto.";
        }
        catch (Exception ex) { ProfileStatus.Text = "Falha ao abrir perfil: " + ex.Message; }
    }

    private async void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilePicker.SelectedItem is not ProfileEntry profile) return;
        if (_loadedProfileName != profile.Name || string.IsNullOrWhiteSpace(_loadedProfileRevision))
        {
            ProfileStatus.Text = "Abra o perfil novamente antes de salvar para obter a revisão atual.";
            return;
        }
        try
        {
            var lines = ProfileLines.Text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var packageName = lines.FirstOrDefault(line => line.StartsWith("APPLICATION ", StringComparison.Ordinal))
                ?.Substring("APPLICATION ".Length).Trim() ?? profile.PackageName;
            var enabled = lines.Any(line => line.Trim() == "ENABLED");
            var size = lines.FirstOrDefault(line => line.StartsWith("SCREENSIZE ", StringComparison.Ordinal))?.Split(' ');
            var width = size is { Length: >= 3 } && int.TryParse(size[1], out var parsedWidth) ? parsedWidth : 0;
            var height = size is { Length: >= 3 } && int.TryParse(size[2], out var parsedHeight) ? parsedHeight : 0;
            var payload = string.Join("\n", lines);
            if (payload.Length > 180000) throw new InvalidOperationException("O perfil excede o limite de segurança de 180 KB.");
            var command = $"PROFILE_SAVE {EncodeProtocol(profile.Name)} {EncodeProtocol(packageName)} {(enabled ? 1 : 0)} {width} {height} {_loadedProfileRevision} {EncodeProtocol(payload)}";
            var response = await SendProfileRequestAsync(command);
            if (response != "OK PROFILE_SAVED") throw new InvalidOperationException("O Android não confirmou a gravação.");
            ProfileStatus.Text = "Perfil salvo no Android e recarregado no motor XtMapper.";
            _loadedProfileRevision = null;
            _loadedProfileName = null;
            await Task.Delay(250);
            LoadProfiles_Click(sender, e);
        }
        catch (Exception ex) { ProfileStatus.Text = "Falha ao salvar perfil: " + ex.Message; }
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


    private void InstallInputHooks()
    {
        var module = GetModuleHandle(null);
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardHookProc, module, 0);
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, module, 0);
        if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            UninstallInputHooks();
            throw new InvalidOperationException($"Não foi possível ativar a captura de entrada do Windows (erro {error}).");
        }
    }

    private void UninstallInputHooks()
    {
        if (_keyboardHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyboardHook); _keyboardHook = IntPtr.Zero; }
        if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        _lastHookMousePosition = null;
    }

    private bool IsMirrorWindowForeground()
    {
        if (_mirrorProcess is null || _mirrorProcess.HasExited) return false;
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        GetWindowThreadProcessId(foreground, out var processId);
        return processId == (uint)_mirrorProcess.Id ||
            (processId == (uint)Environment.ProcessId && _mirrorHost?.IsCursorInsideMirror() == true);
    }

    private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _inputClient is not null)
        {
            if (!IsMirrorWindowForeground())
            {
                if (_pressedHostKeys.Count > 0 || _pressedHostButtons.Count > 0) ReleaseHostInput();
                return CallNextHookEx(_keyboardHook, code, wParam, lParam);
            }
            var message = wParam.ToInt32();
            // Leave Alt/system shortcuts (Alt+Tab, Alt+F4, etc.) to Windows.
            if (message is WM_KEYDOWN or WM_KEYUP)
            {
                var data = Marshal.PtrToStructure<KeyboardHookData>(lParam);
                if (EvdevKeyCodes.TryGetValue((int)data.VirtualKey, out var evdevCode))
                {
                    var down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
                    if (down)
                    {
                        if (_pressedHostKeys.Add(evdevCode)) SendInputCommand($"KEY {evdevCode} DOWN");
                    }
                    else if (_pressedHostKeys.Remove(evdevCode)) SendInputCommand($"KEY {evdevCode} UP");
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _inputClient is not null && IsMirrorWindowForeground())
        {
            var message = wParam.ToInt32();
            var data = Marshal.PtrToStructure<MouseHookData>(lParam);
            if (message == WM_MOUSEMOVE)
            {
                var current = new Point(data.Point.X, data.Point.Y);
                if (_lastHookMousePosition is Point previous)
                {
                    var dx = Math.Clamp(current.X - previous.X, -2000, 2000);
                    var dy = Math.Clamp(current.Y - previous.Y, -2000, 2000);
                    if (dx != 0) SendInputCommand($"MOUSE 0 {(int)dx}");
                    if (dy != 0) SendInputCommand($"MOUSE 1 {(int)dy}");
                }
                _lastHookMousePosition = current;
            }
            else if (message is WM_LBUTTONDOWN or WM_LBUTTONUP or WM_RBUTTONDOWN or WM_RBUTTONUP or WM_MBUTTONDOWN or WM_MBUTTONUP)
            {
                var codeValue = message is WM_LBUTTONDOWN or WM_LBUTTONUP ? 272 :
                    message is WM_RBUTTONDOWN or WM_RBUTTONUP ? 273 : 274;
                var down = message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN;
                if (down) _pressedHostButtons.Add(codeValue);
                else _pressedHostButtons.Remove(codeValue);
                SendInputCommand($"MOUSE {codeValue} {(down ? 1 : 0)}");
                return new IntPtr(1);
            }
            else if (message == WM_MOUSEWHEEL)
            {
                var delta = unchecked((short)((data.MouseData >> 16) & 0xffff));
                var steps = delta / 120;
                if (steps != 0) SendInputCommand($"MOUSE 8 {steps}");
                return new IntPtr(1);
            }
        }
        else if (code >= 0 && _inputClient is not null && (_pressedHostKeys.Count > 0 || _pressedHostButtons.Count > 0))
        {
            ReleaseHostInput();
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private void ReleaseHostInput()
    {
        SendInputCommand("RELEASE");
        _pressedHostKeys.Clear();
        _pressedHostButtons.Clear();
        _lastHookMousePosition = null;
        _lastMousePosition = null;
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
        if (_inputClient is null || code is null || e.IsRepeat || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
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
        ReleaseHostInput();
    }

    private void DisconnectInputBridge()
    {
        ReleaseHostInput();
        UninstallInputHooks();
        lock (_inputLock)
        {
            try { _inputWriter?.Dispose(); } catch { }
            try { _inputClient?.Dispose(); } catch { }
            _inputWriter = null;
            _inputReader = null;
            _inputClient = null;
            _pressedHostKeys.Clear();
            _pressedHostButtons.Clear();
            _lastMousePosition = null;
            _lastHookMousePosition = null;
        }
        if (_adbPath is not null && _inputForwardPort is int forwardPort)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(_adbPath, $"forward --remove tcp:{forwardPort}") { UseShellExecute = false, CreateNoWindow = true });
                process?.WaitForExit(1500);
            }
            catch { }
        }
        _inputForwardPort = null;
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
            _mirrorHost?.Detach();
        MirrorPlaceholder.Visibility = Visibility.Visible;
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
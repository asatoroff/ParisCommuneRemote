using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Forms;

namespace ParisCommune.DesktopAgent;

public partial class MainWindow : Window
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private X509Certificate2? _certificate;
    private string _token = "";
    private static readonly string ConfigDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParisCommuneRemote");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "desktop-agent.json");
    private AgentConfig _config = new();
    private SettingsChangeMonitor? _settingsMonitor;
    private static readonly string SettingsAuditPath = Path.Combine(ConfigDir, "settings-change-audit.log");
    private NotifyIcon? _trayIcon;
    private bool _allowExit;
    private DateTime? _lastConnectionUtc;
    private int _activeSessions;
    private DateTime _agentStartedUtc = DateTime.UtcNow;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => { InitializeTrayIcon(); LoadConfig(); StartSettingsMonitor(); };
        Closing += MainWindow_Closing;
    }

    private void InitializeTrayIcon()
    {
        if (_trayIcon != null) return;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть агент", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Отключить удалённый доступ", null, (_, _) => Dispatcher.Invoke(StopAgent));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Полностью завершить работу", null, (_, _) =>
        {
            var answer = System.Windows.MessageBox.Show(
                "Агент остановит удалённый доступ и завершит работу. Продолжить?",
                "Завершение агента", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes)
            {
                _allowExit = true;
                Dispatcher.Invoke(Close);
            }
        });
        var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty) ?? System.Drawing.SystemIcons.Application;
        _trayIcon = new NotifyIcon { Icon = icon, Text = "Парижская коммуна — агент", Visible = true, ContextMenuStrip = menu };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(RestoreFromTray); return; }
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowExit) return;
        e.Cancel = true;
        Hide();
        _trayIcon?.ShowBalloonTip(1800, "Агент продолжает работать",
            "Окно скрыто в системный трей. Для завершения используйте меню значка агента.",
            ToolTipIcon.Info);
    }

    private void LoadConfig()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return;
            _config = JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(ConfigPath)) ?? new AgentConfig();
            UnattendedCheck.IsChecked = _config.Unattended;
            AutoStartCheck.IsChecked = _config.AutoStart;
            AllowRemoteConfigCheck.IsChecked = _config.AllowRemoteConfiguration;
            if (_config.Port is >= 1 and <= 65535) PortBox.Text = _config.Port.ToString();
            if (!string.IsNullOrEmpty(_config.ProtectedToken))
            {
                var clear = ProtectedData.Unprotect(Convert.FromBase64String(_config.ProtectedToken), null, DataProtectionScope.CurrentUser);
                TokenBox.Password = Encoding.UTF8.GetString(clear);
                CryptographicOperations.ZeroMemory(clear);
            }
            if (_config.AutoStart && _config.Unattended && TokenBox.Password.Length >= 8)
                StartAgent(showConfirmation: false);
        }
        catch (Exception ex) { StatusText.Text = "Не удалось загрузить настройки доступа: " + ex.Message; }
    }

    private void SaveConfig()
    {
        Directory.CreateDirectory(ConfigDir);
        _config = new AgentConfig(UnattendedCheck.IsChecked == true, AutoStartCheck.IsChecked == true,
            int.TryParse(PortBox.Text, out var savedPort) ? savedPort : 47833,
            string.IsNullOrWhiteSpace(TokenBox.Password) ? _config.ProtectedToken :
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(TokenBox.Password), null, DataProtectionScope.CurrentUser)),
            AllowRemoteConfigCheck.IsChecked == true);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_config));
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (_config.AutoStart)
            key.SetValue("ParisCommuneDesktopAgent", $"\"{Environment.ProcessPath}\"");
        else
            key.DeleteValue("ParisCommuneDesktopAgent", false);
    }

    private void AllowRemoteConfigCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) SaveConfig();
    }

    private void Start_Click(object sender, RoutedEventArgs e) => StartAgent(showConfirmation: true);

    private void StartAgent(bool showConfirmation)
    {
        _token = TokenBox.Password;
        if (_token.Length < 8) { if (showConfirmation) System.Windows.MessageBox.Show("Общий ключ должен содержать не менее 8 символов."); return; }
        if (!int.TryParse(PortBox.Text, out var port) || port is < 1 or > 65535) { if (showConfirmation) System.Windows.MessageBox.Show("Некорректный порт."); return; }
        if (UnattendedCheck.IsChecked != true)
        {
            if (showConfirmation && System.Windows.MessageBox.Show("Включить постоянный удалённый доступ? После этого подключение с правильным секретом не будет требовать подтверждения на этом ПК. Доступ можно отключить кнопкой «Отключить доступ».", "Разрешение постоянного доступа", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            if (!showConfirmation) return;
            UnattendedCheck.IsChecked = true;
        }
        else if (showConfirmation && System.Windows.MessageBox.Show("Подтвердить включение постоянного доступа? Подключения с правильным секретом будут приниматься без диалога на удалённом ПК.", "Постоянный удалённый доступ", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            if (!EnsureAgentFirewallRule(port))
            {
                if (showConfirmation)
                    System.Windows.MessageBox.Show(
                        "Не удалось настроить правило брандмауэра. Разрешите запрос UAC и повторите запуск агента. " +
                        "Приложение не отключает брандмауэр и не меняет другие правила.",
                        "Настройка сетевого доступа", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SaveConfig();
            _certificate = LoadOrCreateCertificate();
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _agentStartedUtc = DateTime.UtcNow;
            WriteAgentLog($"Агент запущен на TCP {port}.");
            _ = AcceptLoopAsync(_cts.Token);
            StatusText.Text = $"● ПОСТОЯННЫЙ ДОСТУП АКТИВЕН · TCP {port}";
            StatusText.Foreground = System.Windows.Media.Brushes.LightGreen;
            StartButton.IsEnabled = false; StopButton.IsEnabled = true;
            TokenBox.IsEnabled = false; UnattendedCheck.IsEnabled = false; AutoStartCheck.IsEnabled = false;
        }
        catch (Exception ex) { System.Windows.MessageBox.Show("Не удалось запустить агент: " + ex.Message); }
    }

    private static bool EnsureAgentFirewallRule(int port)
    {
        // Add only an inbound TCP rule for this agent port on Private/Domain profiles.
        // The application never disables Windows Firewall or changes unrelated rules.
        var ruleName = $"ParisCommuneAgent-TCP-{port}";
        try
        {
            using var check = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = $"advfirewall firewall show rule name=\"{ruleName}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            check.Start();
            var output = check.StandardOutput.ReadToEnd();
            check.WaitForExit(5000);
            if (check.ExitCode == 0 && !output.Contains("No rules match", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch { }

        try
        {
            using var elevated = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = $"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=TCP localport={port} profile=private,domain",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (elevated is null || !elevated.WaitForExit(15000))
                return false;
            return elevated.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false;
        }
        catch { return false; }
    }

    private X509Certificate2 LoadOrCreateCertificate()
    {
        const string subject = "CN=ParisCommuneDesktopAgent";
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        var existing = store.Certificates.Find(X509FindType.FindBySubjectDistinguishedName, subject, false)
            .OfType<X509Certificate2>().FirstOrDefault(c => c.HasPrivateKey && c.NotAfter > DateTime.Now);
        if (existing != null)
            return new X509Certificate2(existing.Export(X509ContentType.Pfx),
                (string?)null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        using var generated = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(2));
        var persisted = new X509Certificate2(generated.Export(X509ContentType.Pfx),
            (string?)null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
        store.Add(persisted);
        return persisted;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = ServeViewerAsync(client, ct);
        }
    }

    private async Task ServeViewerAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var tls = new SslStream(client.GetStream(), false))
        {
            try
            {
                // Use TLS 1.2 only for compatibility with Windows Schannel providers.
                // TLS 1.3 ephemeral key negotiation can fail on some platform/provider combinations.
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = SslProtocols.Tls12
                }, ct);
                var header = new byte[4];
                await ReadExactAsync(tls, header, ct);
                var length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header));
                if (length is < 1 or > 4096) return;
                var suppliedBytes = new byte[length];
                await ReadExactAsync(tls, suppliedBytes, ct);
                var supplied = Encoding.UTF8.GetString(suppliedBytes);
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(_token))) return;

                var modeBuffer = new byte[1];
                await ReadExactAsync(tls, modeBuffer, ct);
                if (modeBuffer[0] == 1)
                {
                    await HandleRemoteConfigurationAsync(tls, ct);
                    return;
                }
                if (modeBuffer[0] == 2)
                {
                    await HandleAgentUpdateAsync(tls, ct);
                    return;
                }
                if (modeBuffer[0] != 0) return;

                Interlocked.Increment(ref _activeSessions);
                _lastConnectionUtc = DateTime.UtcNow;
                WriteAgentLog("Успешное подключение к удалённому рабочему столу.");
                try
                {
                using var commandReader = new StreamReader(tls, new UTF8Encoding(false), false, 4096, true);
                var commandTask = ProcessInputCommandsAsync(commandReader, ct);
                while (!ct.IsCancellationRequested && client.Connected)
                {
                    byte[] frame = await Task.Run(CaptureJpeg, ct);
                    var frameHeader = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(frame.Length));
                    await tls.WriteAsync(frameHeader, ct);
                    await tls.WriteAsync(frame, ct);
                    await tls.FlushAsync(ct);
                    await Task.Delay(350, ct);
                }
                await commandTask;
                }
                finally { Interlocked.Decrement(ref _activeSessions); }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (Exception ex) { await Dispatcher.InvokeAsync(() => StatusText.Text = "Ошибка сеанса: " + ex.Message); }
        }
    }

    private async Task HandleAgentUpdateAsync(SslStream tls, CancellationToken ct)
    {
        var updateAllowed = await Dispatcher.InvokeAsync(() => AllowRemoteConfigCheck.IsChecked == true);
        if (!updateAllowed)
        {
            var denied = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Владелец ПК не разрешил удалённое обновление агента.\"}\n");
            await tls.WriteAsync(denied, ct);
            return;
        }
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            var unsupported = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Этот пакет обновления предназначен для Windows x64.\"}\n");
            await tls.WriteAsync(unsupported, ct);
            return;
        }
        const long maxPackageSize = 300L * 1024 * 1024;
        string? packagePath = null;
        try
        {
            var sizeBuffer = new byte[8];
            await ReadExactAsync(tls, sizeBuffer, ct);
            var packageSize = IPAddress.NetworkToHostOrder(BitConverter.ToInt64(sizeBuffer));
            if (packageSize is < 1 or > maxPackageSize) throw new InvalidDataException("Недопустимый размер пакета обновления.");
            var expectedHash = new byte[32];
            await ReadExactAsync(tls, expectedHash, ct);
            packagePath = Path.Combine(Path.GetTempPath(), $"ParisCommune-Agent-Update-{Guid.NewGuid():N}.exe");
            await using (var output = new FileStream(packagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long remaining = packageSize;
                while (remaining > 0)
                {
                    var read = await tls.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
                    if (read == 0) throw new EndOfStreamException("Передача пакета прервалась.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    sha.AppendData(buffer, 0, read);
                    remaining -= read;
                }
                var actualHash = sha.GetHashAndReset();
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    throw new InvalidDataException("Контрольная сумма пакета обновления не совпала.");
            }
            var processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
                throw new InvalidOperationException("Не удалось определить путь установленного агента.");
            var scriptPath = Path.Combine(Path.GetTempPath(), $"ParisCommune-Agent-Update-{Guid.NewGuid():N}.ps1");
            var script = """
            param([int]$OldPid, [string]$Installer, [string]$AgentExe)
            try {
                Wait-Process -Id $OldPid -ErrorAction SilentlyContinue
                $p = Start-Process -FilePath $Installer -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
                if ($p.ExitCode -ne 0) { exit $p.ExitCode }
                Start-Process -FilePath $AgentExe
                exit 0
            } finally {
                Remove-Item -LiteralPath $Installer -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
            }
            """;
            await File.WriteAllTextAsync(scriptPath, script, Encoding.UTF8, ct);
            var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -OldPid {Environment.ProcessId} -Installer \"{packagePath}\" -AgentExe \"{processPath}\"";
            using var updater = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (updater is null) throw new InvalidOperationException("Не удалось запустить установщик обновления.");
            var ok = Encoding.UTF8.GetBytes("{\"ok\":true,\"message\":\"Пакет проверен и передан установщику.\"}\n");
            await tls.WriteAsync(ok, ct);
            await tls.FlushAsync(ct);
            WriteAgentLog("Получен проверенный пакет обновления агента; запрошено подтверждение UAC.");
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            if (packagePath != null) try { File.Delete(packagePath); } catch { }
            var json = JsonSerializer.Serialize(new { ok = false, error = ex.Message }) + "\n";
            await tls.WriteAsync(Encoding.UTF8.GetBytes(json), CancellationToken.None);
            await tls.FlushAsync(CancellationToken.None);
        }
    }

    private async Task HandleRemoteConfigurationAsync(SslStream tls, CancellationToken ct)
    {
        using var reader = new StreamReader(tls, new UTF8Encoding(false), false, 4096, true);
        using var writer = new StreamWriter(tls, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        try
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line) || line.Length > 4096)
                throw new InvalidDataException("Некорректный запрос настройки.");
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var action = root.TryGetProperty("action", out var a) ? a.GetString() : "";
            if (action == "setInternetPolicy")
            {
                if (AllowRemoteConfigCheck.IsChecked != true)
                    throw new InvalidOperationException("Владелец ПК не разрешил удалённое применение сетевых политик.");
                var restrict = root.TryGetProperty("restrictInternet", out var restrictElement) && restrictElement.GetBoolean();
                var applied = await ApplyInternetFirewallPolicyAsync(restrict, ct);
                await writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    ok = applied,
                    message = restrict
                        ? "Внешний интернет ограничен. Локальная сеть и локальный канал управления сохранены."
                        : "Ограничение внешнего интернета снято.",
                    error = applied ? null : "Windows не подтвердила применение правила брандмауэра."
                }));
                return;
            }
            if (action == "getDiagnostics")
            {
                var diagnostics = await CollectDiagnosticsAsync(ct);
                await writer.WriteLineAsync(JsonSerializer.Serialize(diagnostics));
                return;
            }
            if (AllowRemoteConfigCheck.IsChecked != true)
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = "Удалённая настройка отключена владельцем ПК." }));
                return;
            }

            if (action == "getSettings")
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    ok = true,
                    port = int.TryParse(PortBox.Text, out var currentPort) ? currentPort : 47833,
                    autoStart = AutoStartCheck.IsChecked == true,
                    remoteConfigurationEnabled = true
                }));
                return;
            }

            if (action != "setSettings")
                throw new InvalidDataException("Неизвестная операция настройки.");

            var newPort = root.TryGetProperty("port", out var portElement) ? portElement.GetInt32() : 47833;
            var newAutoStart = root.TryGetProperty("autoStart", out var autoElement) && autoElement.GetBoolean();
            if (newPort is < 1 or > 65535)
                throw new InvalidDataException("Порт должен быть от 1 до 65535.");

            var oldPort = int.TryParse(PortBox.Text, out var previousPort) ? previousPort : 47833;
            await Dispatcher.InvokeAsync(() =>
            {
                PortBox.Text = newPort.ToString();
                AutoStartCheck.IsChecked = newAutoStart;
                SaveConfig();
            });

            await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = true, port = newPort, autoStart = newAutoStart }));
            if (newPort != oldPort)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500, ct).ContinueWith(_ => { });
                    await Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            _listener?.Stop();
                            _listener = new TcpListener(IPAddress.Any, newPort);
                            _listener.Start();
                            _ = AcceptLoopAsync(_cts?.Token ?? CancellationToken.None);
                            StatusText.Text = $"● УДАЛЁННО НАСТРОЕН · TCP {newPort}";
                        }
                        catch (Exception ex) { StatusText.Text = "Не удалось применить новый порт: " + ex.Message; }
                    });
                });
            }
        }
        catch (Exception ex)
        {
            try { await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = ex.Message })); } catch { }
        }
    }

    private static async Task<bool> ApplyInternetFirewallPolicyAsync(bool restrict, CancellationToken ct)
    {
        // A named outbound block for the Windows Firewall Internet address set.
        // LocalSubnet traffic, including the management PC on the same LAN, is not targeted.
        const string ruleName = "ParisCommune-Block-Internet";
        var arguments = restrict
            ? $"advfirewall firewall add rule name=\"{ruleName}\" dir=out action=block remoteip=Internet profile=any enable=yes"
            : $"advfirewall firewall delete rule name=\"{ruleName}\"";
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (process is null) return false;
            await process.WaitForExitAsync(ct);
            var success = process.ExitCode == 0 || (!restrict && process.ExitCode != 0);
            if (success)
                WriteAgentLog(restrict
                    ? "Применена политика: блокировка внешнего интернета (LocalSubnet сохранён)."
                    : "Политика блокировки внешнего интернета снята.");
            return success;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            WriteAgentLog("Владелец ПК отклонил запрос UAC для сетевой политики.");
            throw new InvalidOperationException("Операция отменена пользователем в запросе Windows UAC.");
        }
    }

    private async Task<object> CollectDiagnosticsAsync(CancellationToken ct)
    {
        double cpuPercent = 0;
        using (var process = Process.GetCurrentProcess())
        {
            var cpuBefore = process.TotalProcessorTime;
            var wallBefore = Stopwatch.GetTimestamp();
            await Task.Delay(350, ct);
            process.Refresh();
            var elapsed = Stopwatch.GetElapsedTime(wallBefore).TotalMilliseconds;
            var cpuMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;
            cpuPercent = elapsed > 0 ? Math.Clamp(cpuMs / (elapsed * Environment.ProcessorCount) * 100, 0, 100) : 0;
        }

        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        var memoryAvailable = GlobalMemoryStatusEx(ref memory);
        var logTail = ReadRecentAgentLog(12);
        return new
        {
            ok = true,
            computerName = Environment.MachineName,
            userName = Environment.UserName,
            os = Environment.OSVersion.VersionString,
            agentVersion = typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "unknown",
            uptimeSeconds = (long)(DateTime.UtcNow - _agentStartedUtc).TotalSeconds,
            cpuProcessPercent = Math.Round(cpuPercent, 1),
            memoryTotalMb = memoryAvailable ? Math.Round(memory.TotalPhys / 1048576d, 0) : (double?)null,
            memoryAvailableMb = memoryAvailable ? Math.Round(memory.AvailPhys / 1048576d, 0) : (double?)null,
            activeSessions = Volatile.Read(ref _activeSessions),
            lastConnectionUtc = _lastConnectionUtc,
            accessEnabled = _listener != null,
            port = int.TryParse(PortBox.Text, out var port) ? port : 47833,
            log = logTail
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    private static void WriteAgentLog(string message)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.AppendAllText(Path.Combine(ConfigDir, "agent.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    private static string[] ReadRecentAgentLog(int count)
    {
        try
        {
            var path = Path.Combine(ConfigDir, "agent.log");
            return File.Exists(path) ? File.ReadLines(path).TakeLast(count).ToArray() : Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }

    private async Task ProcessInputCommandsAsync(StreamReader reader, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line == null) return;
            if (line.Length > 2048) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var kind = root.GetProperty("kind").GetString();
                if (kind == "move")
                {
                    var x = Math.Clamp(root.GetProperty("x").GetInt32(), 0, 65535);
                    var y = Math.Clamp(root.GetProperty("y").GetInt32(), 0, 65535);
                    SendMouse(0x8000 | 0x0001 | 0x4000, x, y);
                }
                else if (kind == "click")
                {
                    var button = root.GetProperty("button").GetString();
                    SendMouse((uint)(button == "right" ? 0x0008 : 0x0002), 0, 0);
                    SendMouse((uint)(button == "right" ? 0x0010 : 0x0004), 0, 0);
                }
                else if (kind == "key")
                {
                    var vk = root.GetProperty("vk").GetInt32();
                    if (vk is >= 1 and <= 254) SendKey((ushort)vk);
                }
            }
            catch { }
        }
    }

    private static void SendMouse(uint flags, int dx, int dy)
    {
        var input = new INPUT { type = 0, U = new INPUTUNION { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = flags } } };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private static void SendKey(ushort vk)
    {
        var down = new INPUT { type = 1, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk } } };
        var up = new INPUT { type = 1, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = 0x0002 } } };
        SendInput(1, new[] { down }, Marshal.SizeOf<INPUT>());
        SendInput(1, new[] { up }, Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public INPUTUNION U; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private sealed record AgentConfig(bool Unattended = false, bool AutoStart = false, int Port = 47833, string ProtectedToken = "", bool AllowRemoteConfiguration = false);

    private static byte[] CaptureJpeg()
    {
        var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? throw new InvalidOperationException("Экран недоступен.");
        using var bitmap = new Bitmap(bounds.Width, bounds.Height);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bitmap.Size);
        using var output = new MemoryStream();
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 65L);
        bitmap.Save(output, codec, parameters);
        return output.ToArray();
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => StopAgent();

    private void StartSettingsMonitor()
    {
        _settingsMonitor?.Dispose();
        _settingsMonitor = new SettingsChangeMonitor(SettingsAuditPath);
        _settingsMonitor.ChangeDetected += SettingsMonitor_ChangeDetected;
        StatusText.Text = "Контроль выбранных системных настроек включён";
    }

    private void SettingsMonitor_ChangeDetected(object? sender, SettingsChangeDetectedEventArgs e)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            StatusText.Text = $"ВНИМАНИЕ: {e.Area} — {e.Change} ({e.DetectedAt:HH:mm:ss})";
            StatusText.Foreground = System.Windows.Media.Brushes.OrangeRed;
            System.Windows.MessageBox.Show(
                $"Алекс обнаружил изменение контролируемых настроек Windows.\n\nРаздел: {e.Area}\nСобытие: {e.Change}\nВремя: {e.DetectedAt:dd.MM.yyyy HH:mm:ss}\n\nПроверьте, кто и зачем изменил настройку. Это уведомление не означает, что изменение было вредоносным.",
                "Алекс — контроль изменений", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        });
    }

    private void StopAgent()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _certificate?.Dispose();
        _certificate = null;
        StartButton.IsEnabled = true; StopButton.IsEnabled = false;
        TokenBox.IsEnabled = true; UnattendedCheck.IsEnabled = true; AutoStartCheck.IsEnabled = true;
        UnattendedCheck.IsChecked = false; AutoStartCheck.IsChecked = false;
        try { SaveConfig(); } catch { }
        WriteAgentLog("Удалённый доступ отключён локально.");
        StatusText.Text = "Доступ отключён и постоянное разрешение отозвано";
        StatusText.Foreground = System.Windows.Media.Brushes.Orange;
    }

    protected override void OnClosed(EventArgs e) { _trayIcon?.Dispose(); _trayIcon = null; _settingsMonitor?.Dispose(); _settingsMonitor = null; StopAgent(); base.OnClosed(e); }
}

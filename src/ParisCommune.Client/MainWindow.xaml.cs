using System.Net;
using System.Net.Http;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.IO;
using System.Text.Json;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows.Threading;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.IO.Compression;
using Microsoft.Win32;
using ParisCommune.Client.Models;
using ParisCommune.Client.Services;
using ParisCommune.Protocol;

namespace ParisCommune.Client;

public partial class MainWindow : Window
{
    private readonly NetworkScanner _scanner = new();
    private readonly ObservableCollection<IpScanResult> _scanResults = new();
    private readonly ObservableCollection<DeviceRow> _devices = new();
    private CancellationTokenSource? _scanCts;
    private readonly ObservableCollection<AdminPolicyProfile> _profiles = new();
    private bool _loadingProfile;
    private readonly ObservableCollection<RemoteMessage> _messages = new();
    private readonly DispatcherTimer _messagePollTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _pollInProgress;
    private string _lastPollError = "";
    private string? _backupFolder;
    private string? _installerPath;
    private bool _isLightTheme;
    private int _remoteSessionNumber = 1;
    private readonly Dictionary<TabItem, CancellationTokenSource> _desktopSessions = new();
    private static readonly HttpClient TelegramHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly string MessagesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ParisCommuneRemote", "messages.json");
    private static readonly string ProfilesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ParisCommuneRemote", "policy-profiles.json");
    private static readonly string AppSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ParisCommuneRemote", "client-settings.json");
    private static readonly string ServerTelemetryHistoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParisCommuneRemote", "server-health-history.json");
    private static readonly string RemoteTrustPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ParisCommuneRemote", "remote-desktop-trust.json");
    private ClientSettings _appSettings = new();

    public MainWindow()
    {
        InitializeComponent();
        ScanGrid.ItemsSource = _scanResults;
        DevicesGrid.ItemsSource = _devices;
        IpMap.ItemsSource = Array.Empty<IpTile>();
        ProfilesList.ItemsSource = _profiles;
        MessageHistoryList.ItemsSource = _messages;
        LoadMessages();
        LoadAppSettings();
        foreach (var device in _appSettings.Devices)
        {
            _devices.Add(device);
            BulkDevicesList.Items.Add($"{device.Ip} — {device.Name}");
        }
        _messagePollTimer.Tick += async (_, _) => await PollSelectedMessagesAsync();
        _serverTelemetryTimer.Tick += (_, _) => PollServerTelemetry_Click(this, new RoutedEventArgs());
        Loaded += (_, _) =>
        {
            RefreshSubnets();
            if (!string.IsNullOrWhiteSpace(_appSettings.Subnet)) SubnetBox.Text = _appSettings.Subnet;
            LoadProfiles();
            FilePathBox.Text = Directory.Exists(_appSettings.LastFolder) ? _appSettings.LastFolder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            LoadLocalFiles();
            ApplyTheme(_appSettings.LightTheme);
            if (_appSettings.SelectedTab >= 0 && _appSettings.SelectedTab < MainTabs.Items.Count)
                MainTabs.SelectedIndex = _appSettings.SelectedTab;
            TotalDevices.Text = _devices.Count.ToString();
            OnlineDevices.Text = _devices.Count(d => d.State == "Сетевой ответ").ToString();
        };
        Closing += (_, _) =>
        {
            SaveAppSettings();
            _messagePollTimer.Stop();
            _serverTelemetryTimer.Stop();
            foreach (var session in _desktopSessions.Values) session.Cancel();
        };
    }


    private void UseSelectedDeviceForTelemetry_Click(object sender, RoutedEventArgs e)
    {
        if (DevicesGrid.SelectedItem is not DeviceRow device)
        {
            MessageBox.Show("Сначала выберите сервер во вкладке «Обзор» или «Компьютеры».");
            return;
        }
        ServerTelemetryHostBox.Text = device.Ip;
        if (string.IsNullOrWhiteSpace(ServerTelemetryTokenBox.Password) && !string.IsNullOrWhiteSpace(DesktopTokenBox.Password))
            ServerTelemetryTokenBox.Password = DesktopTokenBox.Password;
    }

    private async void PollServerTelemetry_Click(object sender, RoutedEventArgs e)
    {
        var host = ServerTelemetryHostBox.Text.Trim();
        var token = ServerTelemetryTokenBox.Password;
        if (string.IsNullOrWhiteSpace(host) || token.Length < 8 ||
            !int.TryParse(ServerTelemetryPortBox.Text, out var port) || port < 1 || port > 65535)
        {
            ServerTelemetryStatus.Text = "Укажите адрес, порт и общий ключ агента (не менее 8 символов).";
            return;
        }

        if (_serverTelemetryPollInProgress) return;
        _serverTelemetryPollInProgress = true;
        try
        {
            ServerTelemetryStatus.Text = "Запрашиваю телеметрию по TLS…";
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await tcp.ConnectAsync(host, port, timeout.Token);
            using var ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
                TrustRemoteDesktopCertificate(host, port, certificate));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, timeout.Token);

            var secret = Encoding.UTF8.GetBytes(token);
            var length = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(secret.Length));
            await ssl.WriteAsync(length, timeout.Token);
            await ssl.WriteAsync(secret, timeout.Token);
            await ssl.WriteAsync(new byte[] { 3 }, timeout.Token);
            await ssl.FlushAsync(timeout.Token);

            using var reader = new StreamReader(ssl, new UTF8Encoding(false), false, 8192, true);
            var line = await reader.ReadLineAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(line)) throw new IOException("Агент не вернул данные телеметрии.");
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            var computer = root.TryGetProperty("computerName", out var cn) ? cn.GetString() ?? host : host;
            var os = root.TryGetProperty("operatingSystem", out var osel) ? osel.GetString() ?? "—" : "—";
            var cpu = root.TryGetProperty("cpuLoadPercent", out var cpuel) && cpuel.ValueKind == JsonValueKind.Number ? cpuel.GetDouble().ToString("N1") + "%" : "нет данных";
            var memory = "нет данных";
            if (root.TryGetProperty("memory", out var mem) && mem.ValueKind == JsonValueKind.Object &&
                mem.TryGetProperty("usedPercent", out var used) && used.ValueKind == JsonValueKind.Number)
                memory = used.GetDouble().ToString("N1") + "% занято";
            PassportComputer.Text = computer;
            PassportOs.Text = os;
            PassportCpu.Text = cpu + " · " + (root.TryGetProperty("logicalProcessors", out var lp) ? lp.ToString() : "?") + " потоков";
            PassportMemory.Text = memory;

            ServerTelemetryVolumesGrid.ItemsSource = ReadTelemetryRows(root, "volumes");
            ServerTelemetryRaidGrid.ItemsSource = ReadTelemetryRows(root, "raidArrays");
            ServerTelemetryDisksGrid.ItemsSource = ReadTelemetryRows(root, "physicalDisks");

            var collected = root.TryGetProperty("collectedUtc", out var time) && DateTimeOffset.TryParse(time.GetString(), out var dto)
                ? dto.ToLocalTime() : DateTimeOffset.Now;
            var historyLine = $"{collected:dd.MM.yyyy HH:mm:ss} · {computer} · CPU {cpu} · RAM {memory}";
            var history = new List<string>();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ServerTelemetryHistoryPath)!);
                if (File.Exists(ServerTelemetryHistoryPath))
                    history = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ServerTelemetryHistoryPath)) ?? new();
            }
            catch { history = new(); }
            history.Add(historyLine);
            if (history.Count > 500) history = history.Skip(history.Count - 500).ToList();
            File.WriteAllText(ServerTelemetryHistoryPath, JsonSerializer.Serialize(history, new JsonSerializerOptions { WriteIndented = true }));
            ServerTelemetryHistoryList.ItemsSource = history.AsEnumerable().Reverse().Take(8).ToList();

            var raidRows = ReadTelemetryRows(root, "raidArrays");
            var raidWarning = raidRows.Any(row => row.Values.Any(value =>
                value.IndexOf("не определ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("unknown", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("degrad", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0));
            ServerTelemetryStatus.Text = $"Получено {collected:dd.MM.yyyy HH:mm:ss}. CPU {cpu}, RAM {memory}. История сохранена локально. " +
                (raidWarning ? "ВНИМАНИЕ: состояние RAID требует проверки." : "Данные RAID получены; аппаратный контроллер может требовать фирменный поставщик.");
            PassportStatus.Text = $"Удалённая телеметрия · {collected:dd.MM.yyyy HH:mm:ss}";
            if (!_serverTelemetryTimer.IsEnabled) _serverTelemetryTimer.Start();
        }
        catch (Exception ex)
        {
            ServerTelemetryStatus.Text = "Ошибка получения телеметрии: " + ex.Message;
        }
        finally { _serverTelemetryPollInProgress = false; }
    }

    private static List<Dictionary<string, string>> ReadTelemetryRows(JsonElement root, string property)
    {
        var rows = new List<Dictionary<string, string>>();
        if (!root.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array) return rows;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var row = new Dictionary<string, string>();
            foreach (var field in item.EnumerateObject())
                row[field.Name] = field.Value.ValueKind == JsonValueKind.Null ? "—" :
                    field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() ?? "—" : field.Value.ToString();
            rows.Add(row);
        }
        return rows;
    }

    private void CollectPassport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var passport = new ServerPassportCollector().CollectLocal();
            PassportComputer.Text = $"{passport.ComputerName} ({passport.DomainOrWorkgroup})";
            PassportOs.Text = $"{passport.OperatingSystem} {passport.OsVersion}";
            PassportCpu.Text = $"{passport.Processor} · {passport.LogicalProcessors} логических ядер";
            PassportMemory.Text = passport.TotalMemory;
            PassportDrivesGrid.ItemsSource = passport.Drives;
            PassportStatus.Text = $"Собрано {passport.Drives.Count} томов · {passport.CollectionMode} · {passport.CollectedAt:dd.MM.yyyy HH:mm:ss}";
        }
        catch (Exception ex)
        {
            PassportStatus.Text = "Ошибка инвентаризации: " + ex.Message;
            MessageBox.Show(ex.Message, "Паспорт сервера", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshSubnets()
    {
        var current = SubnetBox.Text;
        var cidrs = NetworkScanner.GetLocalCidrs();
        SubnetBox.ItemsSource = cidrs;
        if (!string.IsNullOrWhiteSpace(current) && cidrs.Contains(current))
            SubnetBox.Text = current;
        else if (cidrs.Count > 0)
            SubnetBox.Text = cidrs[0];
        else
            SubnetBox.Text = "192.168.1.0/24";
    }

    private void RefreshSubnets_Click(object sender, RoutedEventArgs e) => RefreshSubnets();

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SubnetBox.Text))
        {
            MessageBox.Show("Выберите или введите подсеть, например 192.168.1.0/24.");
            return;
        }

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        _scanResults.Clear();
        IpMap.ItemsSource = Array.Empty<IpTile>();
        ScanProgress.Value = 0;
        CheckedCount.Text = "0";
        AliveCount.Text = "0";
        NoReplyCount.Text = "0";
        ScanStatus.Text = "Сканирование выполняется…";
        SetBusy(true);

        var progress = new Progress<int>(value =>
        {
            ScanProgress.Value = value;
            ScanStatus.Text = $"Сканирование: {value}%";
        });

        try
        {
            var results = await _scanner.ScanAsync(SubnetBox.Text.Trim(), progress, _scanCts.Token);
            foreach (var result in results) _scanResults.Add(result);
            CheckedCount.Text = results.Count.ToString();
            AliveCount.Text = results.Count(x => x.IsReachable).ToString();
            NoReplyCount.Text = results.Count(x => !x.IsReachable).ToString();
            IpMap.ItemsSource = results.Select(ToTile).ToArray();
            LastScan.Text = DateTime.Now.ToString("HH:mm:ss");
            ScanStatus.Text = $"Готово. Проверено адресов: {results.Count}. Ответили: {results.Count(x => x.IsReachable)}.";
        }
        catch (OperationCanceledException)
        {
            ScanStatus.Text = "Сканирование отменено.";
        }
        catch (Exception ex)
        {
            ScanStatus.Text = "Ошибка сканирования.";
            MessageBox.Show(ex.Message, "Сканер сети", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static IpTile ToTile(IpScanResult result)
    {
        var last = result.IpAddress.Split('.').LastOrDefault() ?? "?";
        var color = result.HasAgent ? "#8056D6" : result.IsReachable ? "#249B72" : "#48566A";
        return new IpTile
        {
            LastOctet = last,
            TileColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            ToolTip = $"{(result.HasAgent ? "🖥 " : "")}{result.IpAddress} — {result.Status}; {result.HostName}"
        };
    }

    private void SetBusy(bool busy)
    {
        SubnetBox.IsEnabled = !busy;
        ScanProgress.IsIndeterminate = false;
    }

    private void CancelScan_Click(object sender, RoutedEventArgs e) => _scanCts?.Cancel();

    private void DeviceRow_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow row)
        {
            row.IsSelected = true;
            DevicesGrid.SelectedItem = row.Item;
        }
    }

    private DeviceRow? GetContextDevice()
    {
        if (DevicesGrid.SelectedItem is DeviceRow device) return device;
        MessageBox.Show("Сначала выберите компьютер в списке.", "Компьютеры в сети", MessageBoxButton.OK, MessageBoxImage.Information);
        return null;
    }

    private void PrepareRemoteDevice(DeviceRow device)
    {
        DesktopHostBox.Text = device.Ip;
        if (string.IsNullOrWhiteSpace(DesktopPortBox.Text)) DesktopPortBox.Text = "47833";
        MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Удалённый доступ");
    }

    private void DeviceContext_Connect(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        PrepareRemoteDevice(device);
        if (DesktopTokenBox.Password.Length < 8)
        {
            MessageBox.Show("Введите общий ключ агента в разделе «Удалённый доступ», затем повторите подключение.", "Подключение", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ConnectRemote_Click(sender, e);
    }

    private void DeviceContext_Diagnostics(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        PrepareRemoteDevice(device);
        if (DesktopTokenBox.Password.Length < 8) { MessageBox.Show("Введите общий ключ агента в разделе «Удалённый доступ»."); return; }
        RemoteAgentDiagnostics_Click(sender, e);
    }

    private void DeviceContext_Configure(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        PrepareRemoteDevice(device);
        if (DesktopTokenBox.Password.Length < 8) { MessageBox.Show("Введите общий ключ агента в разделе «Удалённый доступ»."); return; }
        ConfigureRemoteAgent_Click(sender, e);
    }

    private void DeviceContext_Update(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        PrepareRemoteDevice(device);
        if (DesktopTokenBox.Password.Length < 8) { MessageBox.Show("Введите общий ключ агента в разделе «Удалённый доступ»."); return; }
        UpdateRemoteAgent_Click(sender, e);
    }

    private void DeviceContext_Message(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        MessageHostBox.Text = device.Ip;
        MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Сообщения");
        MessageDeviceCombo.SelectedIndex = -1;
        ConversationTitle.Text = device.Name + " · " + device.Ip;
        ConversationState.Text = "● Укажите параметры Host";
    }

    private void DeviceContext_Rdp(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        RdpHostBox.Text = device.Ip;
        MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Центр инструментов");
        LaunchRdp_Click(sender, e);
    }

    private void DeviceContext_CopyIp(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        Clipboard.SetText(device.Ip);
    }

    private void DeviceContext_Remove(object sender, RoutedEventArgs e)
    {
        var device = GetContextDevice(); if (device == null) return;
        if (MessageBox.Show("Удалить " + device.Name + " (" + device.Ip + ") из списка компьютеров? Сам компьютер и агент не затрагиваются.",
            "Удаление компьютера", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _devices.Remove(device);
        BulkDevicesList.Items.Clear();
        foreach (var item in _devices) BulkDevicesList.Items.Add(item.Ip + " — " + item.Name);
        SaveAppSettings();
        TotalDevices.Text = _devices.Count.ToString();
        OnlineDevices.Text = _devices.Count(d => d.State == "Сетевой ответ").ToString();
    }

    private void AddDevice_Click(object sender, RoutedEventArgs e)
    {
        if (ScanGrid.SelectedItem is not IpScanResult selected)
        {
            MessageBox.Show("Сначала выберите устройство в результатах сканирования.");
            return;
        }
        if (!selected.IsReachable)
        {
            MessageBox.Show("Устройство не ответило на ICMP. Добавить его можно вручную, но доступность не подтверждена.");
        }
        if (_devices.Any(d => d.Ip == selected.IpAddress)) return;
        _devices.Add(new DeviceRow
        {
            Name = selected.HostName == "—" ? selected.IpAddress : selected.HostName,
            Ip = selected.IpAddress,
            State = selected.IsReachable ? "Сетевой ответ" : "Не проверен",
            Kind = "Неизвестно"
        });
        SaveAppSettings();
        BulkDevicesList.Items.Add($"{selected.IpAddress} — {selected.HostName}");
        TotalDevices.Text = _devices.Count.ToString();
        OnlineDevices.Text = _devices.Count(d => d.State == "Сетевой ответ").ToString();
        MainTabs.SelectedIndex = 0;
    }


    private void PreviewPolicy_Click(object sender, RoutedEventArgs e)
    {
        var selected = BulkDevicesList.SelectedItems.Cast<object>().Select(x => x.ToString()).ToArray();
        if (selected.Length == 0)
        {
            MessageBox.Show("Сначала добавьте компьютеры в список и выберите целевые устройства.",
                "Групповое управление", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var policy = (PolicyCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Не выбрана";
        var mode = DryRunCheck.IsChecked == true ? "ПРЕДВАРИТЕЛЬНЫЙ ПРОСМОТР — изменений не будет" : "Запрос на подтверждение";
        var targets = string.Join(Environment.NewLine, selected);
        MessageBox.Show($"{mode}{Environment.NewLine}{Environment.NewLine}Политика: {policy}{Environment.NewLine}Устройства:{Environment.NewLine}{targets}{Environment.NewLine}{Environment.NewLine}Реальное удалённое выполнение будет добавлено после внедрения защищённого Host-протокола.",
            "План административной операции", MessageBoxButton.OK, MessageBoxImage.Information);
        BulkStatus.Text = $"План сформирован для устройств: {selected.Length}. Удалённое выполнение пока не подключено.";
    }



    private void LoadMessages()
    {
        try
        {
            if (!File.Exists(MessagesPath)) return;
            var saved = JsonSerializer.Deserialize<List<RemoteMessage>>(File.ReadAllText(MessagesPath)) ?? new();
            foreach (var message in saved) _messages.Add(message);
        }
        catch (Exception ex)
        {
            MessageStatus.Text = "Не удалось загрузить историю: " + ex.Message;
        }
    }

    private void SaveMessages()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(MessagesPath)!);
        File.WriteAllText(MessagesPath, JsonSerializer.Serialize(_messages.ToList(),
            new JsonSerializerOptions { WriteIndented = true }));
    }

    private void RefreshMessageDevices_Click(object sender, RoutedEventArgs e)
    {
        var current = MessageDeviceCombo.SelectedItem?.ToString();
        MessageDeviceCombo.Items.Clear();
        foreach (var device in _devices)
            MessageDeviceCombo.Items.Add($"{device.Name} — {device.Ip}");
        if (current != null) MessageDeviceCombo.SelectedItem = current;
        if (MessageDeviceCombo.SelectedIndex < 0 && MessageDeviceCombo.Items.Count > 0)
            MessageDeviceCombo.SelectedIndex = 0;
        MessageStatus.Text = $"В списке компьютеров: {MessageDeviceCombo.Items.Count}.";
    }

    private void MessageDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MessageDeviceCombo.SelectedItem == null) return;
        var value = MessageDeviceCombo.SelectedItem.ToString() ?? "";
        var match = System.Text.RegularExpressions.Regex.Match(value, @"(?:\d{1,3}\.){3}\d{1,3}");
        if (match.Success) MessageHostBox.Text = match.Value;
        ConversationTitle.Text = value;
        ShowConversation();
        if (!_messagePollTimer.IsEnabled) _messagePollTimer.Start();
    }

    private void ShowConversation()
    {
        var ip = MessageHostBox.Text.Trim();
        var selected = _messages.Where(m => m.DeviceIp == ip).ToList();
        MessageHistoryList.ItemsSource = selected;
        if (selected.Count > 0) MessageHistoryList.ScrollIntoView(selected[^1]);
        else MessageHistoryList.ItemsSource = _messages.Where(m => m.DeviceIp == ip).ToList();
    }


    private async void SendMessage_Click(object sender, RoutedEventArgs e)
    {
        var ip = MessageHostBox.Text.Trim();
        var body = MessageComposeBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(body))
        {
            MessageBox.Show("Укажите адрес компьютера и текст сообщения.");
            return;
        }
        if (!int.TryParse(MessagePortBox.Text, out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show("Порт должен быть числом от 1 до 65535.");
            return;
        }
        if (!TryGetMessageCredentials(out var token, out var fingerprint)) return;

        try
        {
            MessageStatus.Text = "Устанавливаю защищённое соединение…";
            if (UseRelayCheck.IsChecked == true)
            {
                var relay = await SendRelayMessageAsync(body);
                if (!relay) throw new InvalidOperationException("Relay не подтвердил постановку сообщения в очередь.");
            }
            else
            {
                var response = await SendHostRequestAsync(ip, port, token, fingerprint, new
                {
                    action = "send", token, sender = Environment.MachineName, text = body
                });
                if (!response.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                    throw new InvalidOperationException("Host отклонил сообщение: " + response.RootElement.GetRawText());
            }

            _messages.Add(new RemoteMessage { DeviceIp = UseRelayCheck.IsChecked == true ? RelayDeviceIdBox.Text.Trim() : ip, Sender = "Вы · отправлено", Body = body, SentAt = DateTime.Now, IsOutgoing = true });
            SaveMessages();
            MessageComposeBox.Clear();
            ShowConversation();
            MessageStatus.Text = UseRelayCheck.IsChecked == true ? "Relay принял зашифрованное сообщение в очередь. Доставка Host произойдёт при следующем опросе." : $"Host {ip} подтвердил приём сообщения.";
            ConversationState.Text = "● Защищённое соединение проверено";
            ConversationState.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#36C98F"));
        }
        catch (Exception ex)
        {
            MessageStatus.Text = "Не удалось отправить сообщение: " + ex.Message;
            ConversationState.Text = "● Ошибка соединения";
            ConversationState.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E7B45B"));
        }
    }


    private async void PollMessages_Click(object sender, RoutedEventArgs e)
    {
        await PollSelectedMessagesAsync();
    }

    private async Task PollSelectedMessagesAsync()
    {
        if (_pollInProgress) return;
        if (UseRelayCheck.IsChecked == true)
        {
            await PollRelayMessagesAsync();
            return;
        }
        var ip = MessageHostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(ip) ||
            !int.TryParse(MessagePortBox.Text, out var port) || port is < 1 or > 65535)
            return;
        if (MessageTokenBox.Password.Trim().Length < 24) return;
        var fingerprint = new string(MessageFingerprintBox.Text.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (fingerprint.Length != 64) return;

        _pollInProgress = true;
        try
        {
            var token = MessageTokenBox.Password.Trim();
            var response = await SendHostRequestAsync(ip, port, token, fingerprint, new { action = "poll", token });
            if (!response.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new InvalidOperationException("Host отклонил запрос: " + response.RootElement.GetRawText());
            var added = 0;
            if (response.RootElement.TryGetProperty("messages", out var messages))
            {
                foreach (var item in messages.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    var sender = item.TryGetProperty("sender", out var se) ? se.GetString() ?? "Удалённый ПК" : "Удалённый ПК";
                    var body = item.TryGetProperty("text", out var te) ? te.GetString() ?? "" : "";
                    var sent = item.TryGetProperty("sentAt", out var dt) && dt.TryGetDateTimeOffset(out var dto) ? dto.LocalDateTime : DateTime.Now;
                    if (string.IsNullOrWhiteSpace(body)) continue;
                    if (_messages.Any(m => m.DeviceIp == ip && m.Body == body && m.Sender == sender && Math.Abs((m.SentAt - sent).TotalSeconds) < 2))
                        continue;
                    _messages.Add(new RemoteMessage { DeviceIp = ip, Sender = sender, Body = body, SentAt = sent, IsOutgoing = false });
                    added++;
                }
            }
            if (added > 0)
            {
                SaveMessages();
                ShowConversation();
                MessageStatus.Text = $"Автоматически получено новых сообщений: {added}.";
            }
            else if (string.IsNullOrEmpty(_lastPollError))
            {
                MessageStatus.Text = "Автосинхронизация активна. Новых сообщений нет.";
            }
            _lastPollError = "";
            ConversationState.Text = "● Автосинхронизация подключена";
            ConversationState.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#36C98F"));
        }
        catch (Exception ex)
        {
            if (_lastPollError != ex.Message)
            {
                MessageStatus.Text = "Автосинхронизация: " + ex.Message;
                _lastPollError = ex.Message;
            }
            ConversationState.Text = "● Нет связи";
            ConversationState.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E7B45B"));
        }
        finally { _pollInProgress = false; }
    }

    private async Task<bool> SendRelayMessageAsync(string body)
    {
        var (host, port, fingerprint, secret, e2eKey, deviceId) = GetRelaySettings();
        var encrypted = RelayMessageCrypto.Encrypt(body, e2eKey);
        using var response = await RelayTransport.RequestAsync(host, port, fingerprint, secret,
            new { action = "send", target = deviceId, sender = Environment.MachineName, text = encrypted });
        return response.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
    }

    private async Task PollRelayMessagesAsync()
    {
        if (_pollInProgress) return;
        _pollInProgress = true;
        try
        {
            var (host, port, fingerprint, secret, e2eKey, deviceId) = GetRelaySettings();
            var operatorId = "operator-" + Environment.MachineName;
            using var response = await RelayTransport.RequestAsync(host, port, fingerprint, secret,
                new { action = "poll", deviceId = operatorId });
            if (!response.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new InvalidOperationException("Relay отклонил опрос: " + response.RootElement.GetRawText());
            var added = 0;
            if (response.RootElement.TryGetProperty("messages", out var messages))
            {
                foreach (var item in messages.EnumerateArray())
                {
                    try
                    {
                        var encrypted = item.TryGetProperty("text", out var te) ? te.GetString() ?? "" : "";
                        var body = RelayMessageCrypto.Decrypt(encrypted, e2eKey);
                        var sender = item.TryGetProperty("sender", out var se) ? se.GetString() ?? "Удалённый ПК" : "Удалённый ПК";
                        var sent = item.TryGetProperty("sentAt", out var dt) && dt.TryGetDateTimeOffset(out var dto) ? dto.LocalDateTime : DateTime.Now;
                        if (_messages.Any(m => m.DeviceIp == deviceId && m.Body == body && m.Sender == sender && m.SentAt == sent)) continue;
                        _messages.Add(new RemoteMessage { DeviceIp = deviceId, Sender = sender, Body = body, SentAt = sent, IsOutgoing = false });
                        added++;
                    }
                    catch (Exception ex) { MessageStatus.Text = "Пропущено сообщение с неверной E2E-подписью: " + ex.Message; }
                }
            }
            if (added > 0) { SaveMessages(); ShowConversation(); }
            MessageStatus.Text = added > 0 ? $"Через Relay получено новых сообщений: {added}." : "Relay подключён. Новых сообщений нет.";
            ConversationState.Text = "● Relay · TLS + E2E";
            ConversationState.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#36C98F"));
        }
        catch (Exception ex)
        {
            MessageStatus.Text = "Relay: " + ex.Message;
            ConversationState.Text = "● Relay недоступен";
            ConversationState.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E7B45B"));
        }
        finally { _pollInProgress = false; }
    }

    private (string Host, int Port, string Fingerprint, string Secret, string E2EKey, string DeviceId) GetRelaySettings()
    {
        var host = RelayHostBox.Text.Trim();
        if (!int.TryParse(RelayPortBox.Text, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException("Укажите корректный порт Relay.");
        var fingerprint = new string(RelayFingerprintBox.Text.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        var secret = RelaySecretBox.Password.Trim();
        var e2eKey = RelayE2EKeyBox.Password;
        var deviceId = RelayDeviceIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host) || fingerprint.Length != 64 || secret.Length < 32 || e2eKey.Length < 32 ||
            deviceId.Length is < 1 or > 128 || deviceId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.'))
            throw new InvalidOperationException("Заполните адрес, порт, SHA-256 отпечаток, секрет Relay, E2E-ключ (оба 32+ символа) и ID Host.");
        return (host, port, fingerprint, secret, e2eKey, deviceId);
    }

    private bool TryGetMessageCredentials(out string token, out string fingerprint)
    {
        token = MessageTokenBox.Password.Trim();
        fingerprint = new string(MessageFingerprintBox.Text.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (token.Length < 24)
        {
            MessageBox.Show("Введите общий секрет Host (не менее 24 символов). Он должен совпадать на обоих компьютерах.");
            return false;
        }
        if (fingerprint.Length != 64)
        {
            MessageBox.Show("Введите SHA-256 отпечаток TLS-сертификата Host (64 шестнадцатеричных символа).");
            return false;
        }
        return true;
    }

    private static async Task<JsonDocument> SendHostRequestAsync(string host, int port, string token, string fingerprint, object request)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, errors) =>
        {
            if (certificate == null) return false;
            var cert = new X509Certificate2(certificate);
            var actual = Convert.ToHexString(SHA256.HashData(cert.RawData));
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(fingerprint));
        });
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        });
        using var writer = new StreamWriter(ssl, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        using var reader = new StreamReader(ssl, new UTF8Encoding(false), false, 4096, true);
        await writer.WriteLineAsync(JsonSerializer.Serialize(request));
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (string.IsNullOrWhiteSpace(line)) throw new IOException("Host закрыл соединение без ответа.");
        return JsonDocument.Parse(line);
    }

    private void LoadProfiles()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ProfilesPath)!);
            if (File.Exists(ProfilesPath))
            {
                var loaded = JsonSerializer.Deserialize<List<AdminPolicyProfile>>(File.ReadAllText(ProfilesPath)) ?? new();
                foreach (var profile in loaded) _profiles.Add(profile);
            }
            if (_profiles.Count == 0)
            {
                _profiles.Add(new AdminPolicyProfile { Name = "Офис — стандарт", Group = "Офис", Description = "Базовый профиль рабочих станций.", ApplyPowerPlan = true, InstallApprovedUpdates = true });
                _profiles.Add(new AdminPolicyProfile { Name = "Серверы — осторожный режим", Group = "Серверы", Description = "Без автоматических перезагрузок; только утверждённые обновления.", InstallApprovedUpdates = true });
                SaveProfilesToDisk();
            }
            ProfilesStatus.Text = $"Загружено профилей: {_profiles.Count}. Хранилище: %LOCALAPPDATA%\\ParisCommuneRemote";
        }
        catch (Exception ex)
        {
            ProfilesStatus.Text = "Не удалось загрузить профили: " + ex.Message;
        }
    }

    private void SaveProfilesToDisk()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ProfilesPath)!);
        var json = JsonSerializer.Serialize(_profiles.ToList(), new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ProfilesPath, json);
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        ProfilesList.SelectedItem = null;
        _loadingProfile = true;
        ProfileNameBox.Text = "";
        ProfileGroupBox.SelectedIndex = 0;
        ProfileDescriptionBox.Text = "";
        ProfilePowerCheck.IsChecked = false;
        ProfileRemoteSupportCheck.IsChecked = false;
        ProfileUpdatesCheck.IsChecked = false;
        ProfileInternetCheck.IsChecked = false;
        _loadingProfile = false;
        ProfileNameBox.Focus();
        ProfilesStatus.Text = "Новый профиль. Заполните параметры и сохраните.";
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not AdminPolicyProfile p) return;
        _loadingProfile = true;
        ProfileNameBox.Text = p.Name;
        ProfileGroupBox.SelectedItem = ProfileGroupBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => x.Content?.ToString() == p.Group);
        ProfileDescriptionBox.Text = p.Description;
        ProfilePowerCheck.IsChecked = p.ApplyPowerPlan;
        ProfileRemoteSupportCheck.IsChecked = p.EnableRemoteSupport;
        ProfileUpdatesCheck.IsChecked = p.InstallApprovedUpdates;
        ProfileInternetCheck.IsChecked = p.RestrictInternet;
        _loadingProfile = false;
        ProfilesStatus.Text = $"Выбран профиль «{p.Name}».";
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = ProfileNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("Введите название профиля.", "Конструктор политик", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var group = (ProfileGroupBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Другое";
        var profile = ProfilesList.SelectedItem as AdminPolicyProfile;
        if (profile == null)
        {
            profile = new AdminPolicyProfile();
            _profiles.Add(profile);
        }
        profile.Name = name;
        profile.Group = group;
        profile.Description = ProfileDescriptionBox.Text.Trim();
        profile.ApplyPowerPlan = ProfilePowerCheck.IsChecked == true;
        profile.EnableRemoteSupport = ProfileRemoteSupportCheck.IsChecked == true;
        profile.InstallApprovedUpdates = ProfileUpdatesCheck.IsChecked == true;
        profile.RestrictInternet = ProfileInternetCheck.IsChecked == true;
        profile.PreserveLan = true;
        profile.PreserveManagementChannel = true;
        profile.RequireLocalAdminApproval = true;
        profile.UpdatedAt = DateTime.Now;
        try
        {
            SaveProfilesToDisk();
            ProfilesList.Items.Refresh();
            ProfilesList.SelectedItem = profile;
            ProfilesStatus.Text = $"Профиль «{name}» сохранён. Удалённые ПК не изменялись.";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось сохранить профиль: " + ex.Message, "Конструктор политик", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not AdminPolicyProfile profile)
        {
            MessageBox.Show("Выберите профиль для удаления.");
            return;
        }
        if (MessageBox.Show($"Удалить профиль «{profile.Name}»?", "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _profiles.Remove(profile);
        SaveProfilesToDisk();
        NewProfile_Click(sender, e);
        ProfilesStatus.Text = "Профиль удалён локально. На компьютерах ничего не менялось.";
    }



    private void LoadLocalFiles()
    {
        LocalFilesList.Items.Clear();
        var path = FilePathBox.Text.Trim();
        if (!Directory.Exists(path))
        {
            FileManagerStatus.Text = "Папка не найдена.";
            return;
        }
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                LocalFilesList.Items.Add("[ПАПКА] " + dir);
            foreach (var file in Directory.EnumerateFiles(path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                LocalFilesList.Items.Add("[ФАЙЛ] " + file);
            FileManagerStatus.Text = $"Элементов: {LocalFilesList.Items.Count}. Локальный компьютер.";
        }
        catch (Exception ex) { FileManagerStatus.Text = "Нет доступа к папке: " + ex.Message; }
    }

    private void NavigateFileFolder_Click(object sender, RoutedEventArgs e)
    {
        LoadLocalFiles();
        SaveAppSettings();
    }

    private void FileFolderUp_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var parent = Directory.GetParent(FilePathBox.Text.Trim());
            if (parent != null) { FilePathBox.Text = parent.FullName; LoadLocalFiles(); SaveAppSettings(); }
        }
        catch (Exception ex) { FileManagerStatus.Text = ex.Message; }
    }

    private void LocalFilesList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (LocalFilesList.SelectedItem is not string selected) return;
        var path = selected.Substring(8);
        try
        {
            if (selected.StartsWith("[ПАПКА] ", StringComparison.Ordinal))
            {
                FilePathBox.Text = path;
                LoadLocalFiles();
                SaveAppSettings();
            }
            else if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { FileManagerStatus.Text = "Не удалось открыть: " + ex.Message; }
    }

    private void CopyLocalFile_Click(object sender, RoutedEventArgs e)
    {
        if (LocalFilesList.SelectedItem is not string selected || !selected.StartsWith("[ФАЙЛ] ", StringComparison.Ordinal))
        {
            MessageBox.Show("Выберите файл в списке.");
            return;
        }
        var source = selected.Substring(7);
        var dialog = new SaveFileDialog { FileName = Path.GetFileName(source), Title = "Копировать файл на этом компьютере" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.Copy(source, dialog.FileName, true);
            FileManagerStatus.Text = "Файл скопирован локально.";
        }
        catch (Exception ex) { FileManagerStatus.Text = "Ошибка копирования: " + ex.Message; }
    }

    private void CollectInventory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Имя компьютера: {Environment.MachineName}");
            sb.AppendLine($"Пользователь: {Environment.UserName}");
            sb.AppendLine($"ОС: {Environment.OSVersion}");
            sb.AppendLine($"64-разрядная ОС: {Environment.Is64BitOperatingSystem}");
            sb.AppendLine($"Архитектура процесса: {(Environment.Is64BitProcess ? "x64" : "x86")}");
            sb.AppendLine($"Логических процессоров: {Environment.ProcessorCount}");
            sb.AppendLine($"Доступная память CLR/ОС: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)} МБ");
            sb.AppendLine();
            sb.AppendLine("Диски:");
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                sb.AppendLine($"  {drive.Name} {drive.DriveFormat}: свободно {drive.AvailableFreeSpace / (1024 * 1024 * 1024)} ГБ из {drive.TotalSize / (1024 * 1024 * 1024)} ГБ");
            sb.AppendLine();
            sb.AppendLine("Сетевые адаптеры:");
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            {
                sb.AppendLine($"  {nic.Name} ({nic.NetworkInterfaceType})");
                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    sb.AppendLine($"    {address.Address}");
            }
            InventoryOutput.Text = sb.ToString();
        }
        catch (Exception ex) { InventoryOutput.Text = "Ошибка инвентаризации: " + ex.Message; }
    }

    private void RefreshMonitor_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var mem = GC.GetGCMemoryInfo();
            var drives = DriveInfo.GetDrives().Where(d => d.IsReady).ToList();
            var free = drives.Sum(d => d.AvailableFreeSpace);
            var total = drives.Sum(d => d.TotalSize);
            MonitorOutput.Text =
                $"Локальный ПК: {Environment.MachineName}\n" +
                $"Процессорные логические ядра: {Environment.ProcessorCount}\n" +
                $"Память процесса приложения: {process.WorkingSet64 / (1024 * 1024)} МБ\n" +
                $"Доступная память системы: {mem.TotalAvailableMemoryBytes / (1024 * 1024)} МБ\n" +
                $"Свободно на готовых дисках: {free / (1024 * 1024 * 1024)} ГБ из {total / (1024 * 1024 * 1024)} ГБ\n" +
                $"Время обновления: {DateTime.Now:HH:mm:ss}\n" +
                "Это локальные показатели управляющего ПК; удалённый мониторинг ещё требует Host-команд.";
        }
        catch (Exception ex) { MonitorOutput.Text = "Ошибка мониторинга: " + ex.Message; }
    }

    private void RefreshNetworkMap_Click(object sender, RoutedEventArgs e)
    {
        NetworkMapList.Items.Clear();
        NetworkMapList.Items.Add($"Управляющий ПК: {Environment.MachineName} (локальный узел)");
        foreach (var device in _devices)
            NetworkMapList.Items.Add($"{device.Ip}  ←→  {device.Name}  [{device.State}]");
        if (_devices.Count == 0)
            NetworkMapList.Items.Add("Пока нет устройств. Сначала выполните сканирование сети и добавьте найденные ПК.");
    }

    private void ChooseBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку для резервного копирования", Multiselect = false };
        if (dialog.ShowDialog() == true)
        {
            _backupFolder = dialog.FolderName;
            BackupFolderLabel.Text = _backupFolder;
            BackupStatus.Text = "Папка выбрана. Архив будет создан отдельно, исходные файлы не изменяются.";
        }
    }

    private void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_backupFolder) || !Directory.Exists(_backupFolder))
        {
            MessageBox.Show("Сначала выберите существующую папку.");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить резервную копию",
            Filter = "ZIP архив (*.zip)|*.zip",
            FileName = $"Backup_{Environment.MachineName}_{DateTime.Now:yyyyMMdd_HHmmss}.zip"
        };
        if (dialog.ShowDialog() != true) return;
        var source = Path.GetFullPath(_backupFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var destination = Path.GetFullPath(dialog.FileName);
        if (destination.StartsWith(source, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Сохраните архив вне исходной папки, чтобы он не попал внутрь самого себя.");
            return;
        }
        try
        {
            BackupStatus.Text = "Создаю архив…";
            ZipFile.CreateFromDirectory(_backupFolder, destination, CompressionLevel.Optimal, true);
            BackupStatus.Text = $"Резервная копия создана: {new FileInfo(destination).Length / (1024 * 1024)} МБ. Исходная папка не изменена.";
        }
        catch (Exception ex) { BackupStatus.Text = "Ошибка резервного копирования: " + ex.Message; }
    }

    private void ChooseInstaller_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Выберите установщик", Filter = "Установщики (*.exe;*.msi)|*.exe;*.msi|Все файлы (*.*)|*.*" };
        if (dialog.ShowDialog() == true)
        {
            _installerPath = dialog.FileName;
            InstallerPathLabel.Text = _installerPath;
        }
    }

    private void RunInstaller_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_installerPath) || !File.Exists(_installerPath))
        {
            MessageBox.Show("Выберите существующий EXE- или MSI-установщик.");
            return;
        }
        if (MessageBox.Show($"Запустить установщик на ЭТОМ компьютере?\n\n{_installerPath}\n\nПриложение не будет запускать его на удалённых ПК.", "Подтверждение установки", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            ProcessStartInfo start;
            if (string.Equals(Path.GetExtension(_installerPath), ".msi", StringComparison.OrdinalIgnoreCase))
                start = new ProcessStartInfo("msiexec.exe", $"/i \"{_installerPath}\"") { UseShellExecute = true, Verb = "runas" };
            else
                start = new ProcessStartInfo(_installerPath) { UseShellExecute = true, Verb = "runas" };
            Process.Start(start);
        }
        catch (Exception ex) { MessageBox.Show("Не удалось запустить установщик: " + ex.Message); }
    }

    private void LaunchRdp_Click(object sender, RoutedEventArgs e)
    {
        var host = RdpHostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace) || host.Contains('"'))
        {
            MessageBox.Show("Укажите IP-адрес или DNS-имя удалённого компьютера.");
            return;
        }
        if (MessageBox.Show($"Открыть штатный клиент Windows RDP для {host}?\n\nНа удалённом ПК должен быть разрешён удалённый рабочий стол, а у вас должны быть права доступа.", "Удалённое подключение", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try { Process.Start(new ProcessStartInfo("mstsc.exe", $"/v:{host}") { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("Не удалось запустить RDP: " + ex.Message); }
    }

    private async void SendTelegram_Click(object sender, RoutedEventArgs e)
    {
        var token = TelegramTokenBox.Password.Trim();
        var chatId = TelegramChatIdBox.Text.Trim();
        var message = TelegramMessageBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(message))
        {
            TelegramStatus.Text = "Заполните токен бота, Chat ID и текст сообщения.";
            return;
        }
        try
        {
            TelegramStatus.Text = "Отправляю уведомление…";
            var payload = JsonSerializer.Serialize(new { chat_id = chatId, text = message });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await TelegramHttp.PostAsync($"https://api.telegram.org/bot{token}/sendMessage", content);
            var responseText = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(responseText);
            var ok = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            TelegramStatus.Text = ok && response.IsSuccessStatusCode
                ? "Уведомление успешно отправлено."
                : "Telegram вернул ошибку: " + (doc.RootElement.TryGetProperty("description", out var desc) ? desc.GetString() : response.StatusCode.ToString());
        }
        catch (Exception ex) { TelegramStatus.Text = "Ошибка отправки Telegram: " + ex.Message; }
    }

    private void Overview_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 0;
    private void RemoteDesktop_Click(object sender, RoutedEventArgs e) =>
        MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Удалённый доступ");
    private async void ApplyInternetPolicy_Click(object sender, RoutedEventArgs e)
    {
        var address = DesktopHostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            MessageBox.Show("Укажите IP-адрес целевого ПК в разделе «Удалённый доступ».");
            return;
        }
        if (!int.TryParse(DesktopPortBox.Text, out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show("Укажите корректный порт агента в разделе «Удалённый доступ».");
            return;
        }
        var token = DesktopTokenBox.Password;
        if (token.Length < 8)
        {
            MessageBox.Show("Укажите общий ключ агента в разделе «Удалённый доступ».");
            return;
        }

        var restrict = InternetBlock.IsChecked == true;
        var actionText = restrict ? "ограничить внешний интернет" : "разрешить интернет";
        if (MessageBox.Show($"На компьютере {address} будет выполнено действие: {actionText}.\n\nЛокальная сеть и соединение с управляющим ПК сохраняются. Продолжить?",
            "Подтверждение сетевой политики", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        ApplyInternetPolicyButton.IsEnabled = false;
        InternetPolicyStatus.Text = $"Подключение к агенту {address}…";
        try
        {
            var result = await SendRemoteAgentConfigAsync(address, port, token,
                new { action = "setInternetPolicy", restrictInternet = restrict });
            if (!result.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new InvalidOperationException(result.TryGetProperty("error", out var error) ? error.GetString() : "Агент отклонил команду.");
            InternetPolicyStatus.Text = result.TryGetProperty("message", out var message)
                ? message.GetString() ?? "Политика применена."
                : "Политика применена.";
            MessageBox.Show(InternetPolicyStatus.Text, "Сетевая политика", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            InternetPolicyStatus.Text = "Не удалось применить: " + ex.Message;
            MessageBox.Show(InternetPolicyStatus.Text, "Сетевая политика", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { ApplyInternetPolicyButton.IsEnabled = true; }
    }

    private void Internet_Click(object sender, RoutedEventArgs e) =>
        MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Интернет-доступ");


    private static bool TrustRemoteDesktopCertificate(string host, int port, X509Certificate? certificate)
    {
        if (certificate == null) return false;
        try
        {
            using var cert = new X509Certificate2(certificate);
            var actual = Convert.ToHexString(SHA256.HashData(cert.RawData));
            var endpoint = $"{host.Trim().ToLowerInvariant()}:{port}";
            Directory.CreateDirectory(Path.GetDirectoryName(RemoteTrustPath)!);
            Dictionary<string, string> trusted;
            try
            {
                trusted = File.Exists(RemoteTrustPath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(RemoteTrustPath)) ?? new()
                    : new();
            }
            catch { trusted = new(); }

            if (trusted.TryGetValue(endpoint, out var saved))
                return CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(saved), Encoding.ASCII.GetBytes(actual));

            var result = MessageBox.Show(
                $"Это первое подключение к компьютеру {host}:{port}.\n\nСохранить его сертификат и доверять ему при следующих подключениях? Если вы не уверены, что подключаетесь к нужному компьютеру, нажмите «Нет».",
                "Подтверждение первого подключения",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return false;

            trusted[endpoint] = actual;
            var temp = RemoteTrustPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(trusted, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, RemoteTrustPath, true);
            return true;
        }
        catch { return false; }
    }

    private async void UpdateRemoteAgent_Click(object sender, RoutedEventArgs e)
    {
        var host = DesktopHostBox.Text.Trim();
        var token = DesktopTokenBox.Password;
        if (string.IsNullOrWhiteSpace(host) || token.Length < 8 ||
            !int.TryParse(DesktopPortBox.Text, out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show("Укажите адрес, порт и общий ключ агента.", "Обновление агента", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var packagePath = Path.Combine(AppContext.BaseDirectory, "Updates", "ParisCommune-Agent-Setup-x64.exe");
        if (!File.Exists(packagePath))
        {
            MessageBox.Show("Пакет агента не найден. Установите актуальную управляющую панель из полного установщика.",
                "Обновление агента", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show($"Будет обновлён агент на компьютере {host}. На удалённом ПК потребуется подтвердить запрос UAC. Настройки и сертификат хранятся отдельно. Продолжить?",
            "Обновление удалённого агента", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var info = new FileInfo(packagePath);
            await using var package = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = await SHA256.HashDataAsync(package);
            package.Position = 0;
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await tcp.ConnectAsync(host, port, timeout.Token);
            using var ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
                TrustRemoteDesktopCertificate(host, port, certificate));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, timeout.Token);
            var secret = Encoding.UTF8.GetBytes(token);
            var length = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(secret.Length));
            await ssl.WriteAsync(length, timeout.Token);
            await ssl.WriteAsync(secret, timeout.Token);
            await ssl.WriteAsync(new byte[] { 2 }, timeout.Token);
            var sizeHeader = BitConverter.GetBytes(IPAddress.HostToNetworkOrder((long)info.Length));
            await ssl.WriteAsync(sizeHeader, timeout.Token);
            await ssl.WriteAsync(hash, timeout.Token);
            await package.CopyToAsync(ssl, 81920, timeout.Token);
            await ssl.FlushAsync(timeout.Token);
            using var reader = new StreamReader(ssl, new UTF8Encoding(false), false, 4096, true);
            var response = await reader.ReadLineAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(response)) throw new IOException("Агент не подтвердил получение пакета.");
            using var result = JsonDocument.Parse(response);
            if (!result.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new InvalidOperationException(result.RootElement.TryGetProperty("error", out var error) ? error.GetString() : "Агент отклонил обновление.");
            MessageBox.Show("Пакет проверен и передан установщику. На удалённом ПК подтвердите запрос UAC; после установки агент запустится автоматически.",
                "Обновление передано", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось обновить агент: " + ex.Message, "Обновление агента", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RemoteAgentDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var host = DesktopHostBox.Text.Trim();
        var token = DesktopTokenBox.Password;
        if (string.IsNullOrWhiteSpace(host) || token.Length < 8 ||
            !int.TryParse(DesktopPortBox.Text, out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show("Укажите адрес, порт и общий ключ (не менее 8 символов).");
            return;
        }

        try
        {
            var d = await SendRemoteAgentConfigAsync(host, port, token, new { action = "getDiagnostics" });
            if (!d.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new InvalidOperationException("Агент не вернул диагностические данные.");

            string Value(string name, string fallback = "нет данных") =>
                d.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
                    ? value.ToString() : fallback;
            var lines = new List<string>
            {
                $"Компьютер: {Value("computerName")}",
                $"Пользователь: {Value("userName")}",
                $"ОС: {Value("os")}",
                $"Версия агента: {Value("agentVersion")}",
                $"Работа агента: {TimeSpan.FromSeconds(Math.Max(0, long.TryParse(Value("uptimeSeconds", "0"), out var seconds) ? seconds : 0)):dd\\:hh\\:mm\\:ss}",
                $"Нагрузка CPU агентом: {Value("cpuProcessPercent")}% ",
                $"ОЗУ всего: {Value("memoryTotalMb")} МБ",
                $"ОЗУ свободно: {Value("memoryAvailableMb")} МБ",
                $"Активных сеансов: {Value("activeSessions")}",
                $"Последнее подключение (UTC): {Value("lastConnectionUtc")}",
                $"Удалённый доступ: {(Value("accessEnabled") == "True" ? "включён" : "отключён")}",
                $"Порт: {Value("port")}"
            };
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock { Text = $"Диагностика: {host}", FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
            foreach (var line in lines)
                panel.Children.Add(new TextBlock { Text = line, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = "Последние события агента", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) });
            var log = new ListBox { Height = 150, ItemsSource = d.TryGetProperty("log", out var logElement) && logElement.ValueKind == JsonValueKind.Array
                ? logElement.EnumerateArray().Select(x => x.GetString() ?? "").ToArray()
                : Array.Empty<string>() };
            panel.Children.Add(log);
            var close = new Button { Content = "Закрыть", Padding = new Thickness(14, 7, 14, 7), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            panel.Children.Add(close);
            var dialog = new Window { Title = "Диагностика удалённого агента", Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Width = 540, Height = 590, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)FindResource("PanelBg"), Foreground = (Brush)FindResource("TextMain") };
            close.Click += (_, _) => dialog.Close();
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось получить диагностику агента: " + ex.Message, "Диагностика", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ConfigureRemoteAgent_Click(object sender, RoutedEventArgs e)
    {
        var host = DesktopHostBox.Text.Trim();
        var token = DesktopTokenBox.Password;
        if (string.IsNullOrWhiteSpace(host) || token.Length < 8 ||
            !int.TryParse(DesktopPortBox.Text, out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show("Сначала укажите адрес, порт и общий ключ (не менее 8 символов).");
            return;
        }

        try
        {
            var current = await SendRemoteAgentConfigAsync(host, port, token, new { action = "getSettings" });
            if (!current.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new InvalidOperationException(current.TryGetProperty("error", out var error) ? error.GetString() : "Агент отклонил запрос.");
            var portBox = new TextBox { Text = current.GetProperty("port").GetInt32().ToString(), Width = 110, Margin = new Thickness(0, 5, 0, 12) };
            var autoStart = new CheckBox { Content = "Запускать агент при входе в Windows", IsChecked = current.GetProperty("autoStart").GetBoolean(), Margin = new Thickness(0, 4, 0, 12) };
            var info = new TextBlock { Text = "Изменения применяются на удалённом компьютере. Удалённая настройка должна быть заранее разрешена в окне агента.", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 12) };
            var save = new Button { Content = "Сохранить настройки", Padding = new Thickness(14, 8, 14, 8), HorizontalAlignment = HorizontalAlignment.Right };
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock { Text = $"Настройка агента: {host}", FontSize = 18, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(new TextBlock { Text = "Порт агента", Margin = new Thickness(0, 12, 0, 0) });
            panel.Children.Add(portBox);
            panel.Children.Add(autoStart);
            panel.Children.Add(info);
            panel.Children.Add(save);
            var dialog = new Window { Title = "Удалённая настройка агента", Content = panel, Width = 430, Height = 280, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = (Brush)FindResource("PanelBg"), Foreground = (Brush)FindResource("TextMain") };
            save.Click += async (_, _) =>
            {
                if (!int.TryParse(portBox.Text, out var newPort) || newPort is < 1 or > 65535)
                {
                    MessageBox.Show(dialog, "Порт должен быть числом от 1 до 65535.", "Настройка агента", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                save.IsEnabled = false;
                try
                {
                    var result = await SendRemoteAgentConfigAsync(host, port, token, new { action = "setSettings", port = newPort, autoStart = autoStart.IsChecked == true });
                    if (!result.TryGetProperty("ok", out var saved) || !saved.GetBoolean())
                        throw new InvalidOperationException(result.TryGetProperty("error", out var error) ? error.GetString() : "Не удалось сохранить настройки.");
                    MessageBox.Show(dialog, "Настройки сохранены. Если порт изменён, переподключайтесь по новому порту.", "Агент настроен", MessageBoxButton.OK, MessageBoxImage.Information);
                    dialog.DialogResult = true;
                    dialog.Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(dialog, "Ошибка настройки: " + ex.Message, "Агент", MessageBoxButton.OK, MessageBoxImage.Warning);
                    save.IsEnabled = true;
                }
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось получить настройки агента: " + ex.Message, "Удалённая настройка", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task<JsonElement> SendRemoteAgentConfigAsync(string host, int port, string token, object request)
    {
        using var tcp = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await tcp.ConnectAsync(host, port, timeout.Token);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
            TrustRemoteDesktopCertificate(host, port, certificate));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        }, timeout.Token);
        var secret = Encoding.UTF8.GetBytes(token);
        var length = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(secret.Length));
        await ssl.WriteAsync(length, timeout.Token);
        await ssl.WriteAsync(secret, timeout.Token);
        await ssl.WriteAsync(new byte[] { 1 }, timeout.Token);
        using var writer = new StreamWriter(ssl, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        using var reader = new StreamReader(ssl, new UTF8Encoding(false), false, 4096, true);
        await writer.WriteLineAsync(JsonSerializer.Serialize(request));
        var line = await reader.ReadLineAsync(timeout.Token);
        if (string.IsNullOrWhiteSpace(line)) throw new IOException("Агент не вернул ответ.");
        using var doc = JsonDocument.Parse(line);
        return doc.RootElement.Clone();
    }

    private void AddRemoteSession_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteSessionsTabs == null) return;
        var title = $"Рабочее пространство {_remoteSessionNumber++}";
        var panel = new Border
        {
            Background = (Brush)FindResource("PanelBg"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18),
            Child = new TextBlock
            {
                Text = "Укажите адрес, порт и общий ключ (минимум 8 символов), затем нажмите «Подключить просмотр». При первом соединении потребуется подтвердить доверие к этому компьютеру.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        var tab = new TabItem { Header = title, Content = panel };
        RemoteSessionsTabs.Items.Add(tab);
        RemoteSessionsTabs.SelectedItem = tab;
    }

    private async void ConnectRemote_Click(object sender, RoutedEventArgs e)
    {
        var host = DesktopHostBox.Text.Trim();
        var token = DesktopTokenBox.Password;
        if (string.IsNullOrWhiteSpace(host) || token.Length < 8 ||
            !int.TryParse(DesktopPortBox.Text, out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show("Укажите адрес, корректный порт и общий ключ не короче 8 символов.");
            return;
        }

        var image = new System.Windows.Controls.Image { Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
        var status = new TextBlock { Text = "Подключение…", Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0,0,0,8) };
        var stop = new Button { Content = "Отключить просмотр", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,8,0,0) };
        var layout = new DockPanel();
        DockPanel.SetDock(status, Dock.Top); layout.Children.Add(status);
        DockPanel.SetDock(stop, Dock.Bottom); layout.Children.Add(stop);
        layout.Children.Add(new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var tab = new TabItem { Header = host, Content = layout };
        RemoteSessionsTabs.Items.Add(tab); RemoteSessionsTabs.SelectedItem = tab;
        var cts = new CancellationTokenSource();
        _desktopSessions[tab] = cts;
        stop.Click += (_, _) => cts.Cancel();

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, cts.Token);
            using var ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
                TrustRemoteDesktopCertificate(host, port, certificate));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, cts.Token);

            var commandWriter = new StreamWriter(ssl, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            var commandLock = new SemaphoreSlim(1, 1);
            async Task SendInputAsync(object command)
            {
                if (cts.IsCancellationRequested) return;
                var json = JsonSerializer.Serialize(command);
                await commandLock.WaitAsync(cts.Token);
                try { await commandWriter.WriteLineAsync(json.AsMemory(), cts.Token); }
                finally { commandLock.Release(); }
            }
            image.Focusable = true;
            image.MouseMove += async (_, ev) =>
            {
                if (image.ActualWidth <= 0 || image.ActualHeight <= 0) return;
                var pos = ev.GetPosition(image);
                var nx = (int)Math.Clamp(pos.X / image.ActualWidth * 65535, 0, 65535);
                var ny = (int)Math.Clamp(pos.Y / image.ActualHeight * 65535, 0, 65535);
                try { await SendInputAsync(new { kind = "move", x = nx, y = ny }); } catch { }
            };
            image.MouseDown += async (_, ev) =>
            {
                image.Focus();
                var button = ev.ChangedButton == MouseButton.Right ? "right" : "left";
                try { await SendInputAsync(new { kind = "click", button }); } catch { }
            };
            image.KeyDown += async (_, ev) =>
            {
                var vk = KeyInterop.VirtualKeyFromKey(ev.Key == Key.System ? ev.SystemKey : ev.Key);
                if (vk > 0 && vk < 255) { try { await SendInputAsync(new { kind = "key", vk }); } catch { } ev.Handled = true; }
            };
            var secret = Encoding.UTF8.GetBytes(token);
            var length = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(secret.Length));
            await ssl.WriteAsync(length, cts.Token);
            await ssl.WriteAsync(secret, cts.Token);
            await ssl.WriteAsync(new byte[] { 0 }, cts.Token);
            await ssl.FlushAsync(cts.Token);
            status.Text = "● Удалённое управление активно · TLS · локальный ввод на удалённом ПК не блокируется";
            status.Foreground = new SolidColorBrush(Color.FromRgb(54, 201, 143));

            var header = new byte[4];
            while (!cts.IsCancellationRequested)
            {
                await ReadExactAsync(ssl, header, cts.Token);
                var frameLength = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header));
                if (frameLength is < 1 or > 12_000_000) throw new IOException("Некорректный размер видеокадра.");
                var frame = new byte[frameLength];
                await ReadExactAsync(ssl, frame, cts.Token);
                var bitmap = new BitmapImage();
                using (var ms = new MemoryStream(frame))
                {
                    bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = ms; bitmap.EndInit(); bitmap.Freeze();
                }
                await Dispatcher.InvokeAsync(() => image.Source = bitmap);
            }
        }
        catch (OperationCanceledException) { status.Text = "Просмотр остановлен."; }
        catch (Exception ex) { status.Text = "Подключение завершилось: " + ex.Message; status.Foreground = new SolidColorBrush(Color.FromRgb(231, 180, 91)); }
        finally
        {
            _desktopSessions.Remove(tab);
            cts.Dispose();
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (read == 0) throw new EndOfStreamException("Удалённый агент завершил передачу.");
            offset += read;
        }
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _isLightTheme = !_isLightTheme;
        ApplyTheme(_isLightTheme);
        SaveAppSettings();
    }

    private void ApplyTheme(bool light)
    {
        _isLightTheme = light;
        SetBrush("WindowBg", _isLightTheme ? "#EEF2F7" : "#10151F");
        SetBrush("SidebarBg", _isLightTheme ? "#FFFFFF" : "#151E2B");
        SetBrush("PanelBg", _isLightTheme ? "#FFFFFF" : "#192231");
        SetBrush("PanelAlt", _isLightTheme ? "#E5EBF3" : "#202C3D");
        SetBrush("TextMain", _isLightTheme ? "#172235" : "#EDF2F8");
        SetBrush("TextMuted", _isLightTheme ? "#617086" : "#9AA9BC");
        SetBrush("Accent", _isLightTheme ? "#1769D2" : "#4F8CFF");
        SetBrush("AccentPanel", _isLightTheme ? "#1769D2" : "#294B83");
        Background = (Brush)FindResource("WindowBg");
    }


    private void LoadAppSettings()
    {
        try
        {
            if (File.Exists(AppSettingsPath))
                _appSettings = JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(AppSettingsPath)) ?? new ClientSettings();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось загрузить настройки клиента: " + ex.Message,
                "Настройки", MessageBoxButton.OK, MessageBoxImage.Warning);
            _appSettings = new ClientSettings();
        }
    }

    private void SaveAppSettings()
    {
        try
        {
            _appSettings.Devices = _devices.ToList();
            _appSettings.LightTheme = _isLightTheme;
            _appSettings.Subnet = SubnetBox?.Text?.Trim() ?? _appSettings.Subnet;
            _appSettings.LastFolder = FilePathBox?.Text?.Trim() ?? _appSettings.LastFolder;
            _appSettings.SelectedTab = MainTabs?.SelectedIndex ?? _appSettings.SelectedTab;
            Directory.CreateDirectory(Path.GetDirectoryName(AppSettingsPath)!);
            var tempPath = AppSettingsPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(_appSettings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tempPath, AppSettingsPath, true);
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(AppSettingsPath)!, "settings-errors.log"),
                $"[{DateTime.Now:O}] {ex}{Environment.NewLine}"); } catch { }
        }
    }

    private sealed class ClientSettings
    {
        public List<DeviceRow> Devices { get; set; } = new();
        public bool LightTheme { get; set; }
        public string Subnet { get; set; } = "";
        public string LastFolder { get; set; } = "";
        public int SelectedTab { get; set; }
    }

    private void SetBrush(string key, string hex)
    {
        // Не изменяем существующий ресурс: WPF может заморозить SolidColorBrush,
        // созданный через StaticResource. Заменяем его новым изменяемым объектом.
        var color = (Color)ColorConverter.ConvertFromString(hex);
        Application.Current.Resources[key] = new SolidColorBrush(color);
    }
    private void Computers_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 0;
    private void Scanner_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Сканер сети");
    private void Messages_Click(object sender, RoutedEventArgs e)
    {
        MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Сообщения");
        RefreshMessageDevices_Click(sender, e);
        _messagePollTimer.Start();
        MessageStatus.Text = "Автосинхронизация включена: проверка новых сообщений каждые 5 секунд.";
    }
    private void Files_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Передача файлов");
    private void Logs_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Журнал");
    private void Tools_Click(object sender, RoutedEventArgs e)
    {
        MainTabs.SelectedItem = MainTabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header?.ToString() == "Центр инструментов");
        RefreshMonitor_Click(sender, e);
        RefreshNetworkMap_Click(sender, e);
    }

    private sealed class IpTile
    {
        public string LastOctet { get; init; } = "";
        public Brush TileColor { get; init; } = Brushes.Gray;
        public string ToolTip { get; init; } = "";
    }

    private sealed class DeviceRow
    {
        public string Name { get; init; } = "";
        public string Ip { get; init; } = "";
        public string State { get; init; } = "";
        public string Kind { get; init; } = "";
    }
}

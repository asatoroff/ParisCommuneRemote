using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.Serialization.Json;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace ParisCommune.ServerAgent
{
    public sealed class AgentForm : Form
    {
        private readonly TextBox _secret = new TextBox { Width = 300, UseSystemPasswordChar = true };
        private readonly NumericUpDown _port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 47833, Width = 90 };
        private readonly Button _start = new Button { Text = "Запустить доступ", AutoSize = true };
        private readonly Button _stop = new Button { Text = "Отключить", AutoSize = true, Enabled = false };
        private readonly Label _status = new Label { Text = "Ожидание запуска", AutoSize = true };
        private TcpListener _listener;
        private CancellationTokenSource _cancel;
        private X509Certificate2 _certificate;
        private string _token = "";

        public AgentForm()
        {
            Text = "Парижская коммуна — Агент Windows Server 2008 R2";
            Width = 570; Height = 230; StartPosition = FormStartPosition.CenterScreen;
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), FlowDirection = FlowDirection.TopDown, WrapContents = false };
            panel.Controls.Add(new Label { Text = "Совместимый агент для Windows Server 2008 R2 SP1 · .NET Framework 4.8", AutoSize = true });
            panel.Controls.Add(new Label { Text = "Общий ключ (минимум 8 символов):", AutoSize = true });
            panel.Controls.Add(_secret);
            var row = new FlowLayoutPanel { AutoSize = true };
            row.Controls.Add(new Label { Text = "TCP-порт:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) });
            row.Controls.Add(_port); row.Controls.Add(_start); row.Controls.Add(_stop);
            panel.Controls.Add(row); panel.Controls.Add(_status);
            panel.Controls.Add(new Label { Text = "Агент видим пользователю и работает в текущем интерактивном сеансе. Для доступа из Интернета требуется VPN или настроенная защищённая сеть.", AutoSize = true, MaximumSize = new Size(510, 0) });
            Controls.Add(panel);
            _start.Click += async (s, e) => await StartAgentAsync();
            _stop.Click += (s, e) => StopAgent();
            FormClosing += (s, e) => StopAgent();
        }

        private async Task StartAgentAsync()
        {
            if (_secret.Text.Length < 8) { MessageBox.Show("Общий ключ должен содержать не менее 8 символов."); return; }
            try
            {
                _token = _secret.Text;
                _certificate = LoadOrCreateCertificate();
                _cancel = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, (int)_port.Value);
                _listener.Start();
                _start.Enabled = false; _stop.Enabled = true; _secret.Enabled = false; _port.Enabled = false;
                _status.Text = "Доступ активен · TCP " + _port.Value + " · TLS 1.2";
                await Task.Run(() => AcceptLoopAsync(_cancel.Token));
            }
            catch (Exception ex) { _status.Text = "Ошибка запуска: " + ex.Message; StopAgent(); }
        }

        private void StopAgent()
        {
            try { if (_cancel != null) _cancel.Cancel(); } catch { }
            try { if (_listener != null) _listener.Stop(); } catch { }
            if (_certificate != null) _certificate.Dispose();
            _listener = null; _certificate = null;
            if (!IsDisposed) { _start.Enabled = true; _stop.Enabled = false; _secret.Enabled = true; _port.Enabled = true; _status.Text = "Удалённый доступ отключён"; }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); }
                catch { if (ct.IsCancellationRequested) break; throw; }
                Task.Run(() => ServeClientAsync(client, ct));
            }
        }

        private async Task ServeClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            using (var tls = new SslStream(client.GetStream(), false))
            {
                try
                {
                    tls.AuthenticateAsServer(_certificate, false, SslProtocols.Tls12, false);
                    byte[] header = new byte[4]; await ReadExactAsync(tls, header, ct);
                    int length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header, 0));
                    if (length < 1 || length > 4096) return;
                    byte[] supplied = new byte[length]; await ReadExactAsync(tls, supplied, ct);
                    byte[] expected = Encoding.UTF8.GetBytes(_token);
                    if (!FixedTimeEquals(expected, supplied)) return;
                    byte[] mode = new byte[1]; await ReadExactAsync(tls, mode, ct);
                    if (mode[0] == 3)
                    {
                        var telemetry = ServerTelemetryCollector.Collect();
                        var json = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(telemetry);
                        var bytes = Encoding.UTF8.GetBytes(json + "\\n");
                        await tls.WriteAsync(bytes, 0, bytes.Length, ct);
                        await tls.FlushAsync(ct);
                        return;
                    }
                    if (mode[0] != 0) return;
                    var inputTask = ProcessInputAsync(tls, ct);
                    while (!ct.IsCancellationRequested && client.Connected)
                    {
                        byte[] frame = CaptureJpeg();
                        byte[] size = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(frame.Length));
                        await tls.WriteAsync(size, 0, size.Length, ct);
                        await tls.WriteAsync(frame, 0, frame.Length, ct);
                        await tls.FlushAsync(ct);
                        await Task.Delay(450, ct);
                    }
                    await inputTask;
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (Exception ex) { SetStatus("Сеанс: " + ex.Message); }
            }
        }

        private async Task ProcessInputAsync(SslStream tls, CancellationToken ct)
        {
            using (var reader = new StreamReader(tls, new UTF8Encoding(false), false, 4096, true))
            {
                while (!ct.IsCancellationRequested)
                {
                    string line = await reader.ReadLineAsync();
                    if (line == null) return;
                    if (line.Length > 2048) continue;
                    try
                    {
                        var serializer = new DataContractJsonSerializer(typeof(Dictionary<string, object>));
                        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(line)))
                        {
                            var data = (Dictionary<string, object>)serializer.ReadObject(ms);
                            object kindValue;
                            if (!data.TryGetValue("kind", out kindValue)) continue;
                            string kind = Convert.ToString(kindValue);
                            if (kind == "move")
                            {
                                int x = Math.Max(0, Math.Min(65535, Convert.ToInt32(data["x"])));
                                int y = Math.Max(0, Math.Min(65535, Convert.ToInt32(data["y"])));
                                SendMouse(0x8000 | 0x0001 | 0x4000, x, y);
                            }
                            else if (kind == "click")
                            {
                                bool right = Convert.ToString(data["button"]) == "right";
                                SendMouse(right ? 0x0008u : 0x0002u, 0, 0);
                                SendMouse(right ? 0x0010u : 0x0004u, 0, 0);
                            }
                            else if (kind == "key")
                            {
                                int vk = Convert.ToInt32(data["vk"]);
                                if (vk > 0 && vk < 255) SendKey((ushort)vk);
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        private X509Certificate2 LoadOrCreateCertificate()
        {
            const string subject = "CN=ParisCommuneServerAgent";
            using (var store = new X509Store(StoreName.My, StoreLocation.CurrentUser))
            {
                store.Open(OpenFlags.ReadWrite);
                var found = store.Certificates.Find(X509FindType.FindBySubjectDistinguishedName, subject, false)
                    .OfType<X509Certificate2>().FirstOrDefault(c => c.HasPrivateKey && c.NotAfter > DateTime.Now);
                if (found != null) return new X509Certificate2(found);
                using (var rsa = RSA.Create(2048))
                {
                    var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                    var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(2));
                    store.Add(cert);
                    return new X509Certificate2(cert);
                }
            }
        }

        private static byte[] CaptureJpeg()
        {
            var bounds = Screen.PrimaryScreen.Bounds;
            using (var bitmap = new Bitmap(bounds.Width, bounds.Height))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var output = new MemoryStream())
            {
                graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bitmap.Size);
                var codec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
                using (var parameters = new EncoderParameters(1))
                {
                    parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 60L);
                    bitmap.Save(output, codec, parameters);
                }
                return output.ToArray();
            }
        }

        private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer, offset, buffer.Length - offset, ct);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0; for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private void SetStatus(string message)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(new Action<string>(SetStatus), message);
            else _status.Text = message;
        }

        [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public INPUTUNION U; }
        [StructLayout(LayoutKind.Explicit)] private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        private static void SendMouse(uint flags, int x, int y) { var input = new INPUT { type = 0, U = new INPUTUNION { mi = new MOUSEINPUT { dx = x, dy = y, dwFlags = flags } } }; SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT))); }
        private static void SendKey(ushort vk)
        {
            var down = new INPUT { type = 1, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk } } };
            var up = new INPUT { type = 1, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = 2 } } };
            SendInput(1, new[] { down }, Marshal.SizeOf(typeof(INPUT))); SendInput(1, new[] { up }, Marshal.SizeOf(typeof(INPUT)));
        }
    }
}
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public class ObdAdapterInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsLikelyObd { get; set; }
    }

    public class ObdTelemetrySnapshot
    {
        public bool IsLiveObd { get; set; }
        public string ModeLabel { get; set; }
        public double SpeedKmh { get; set; }
        public int Rpm { get; set; }
        public int CoolantC { get; set; }
        public double FuelPercent { get; set; }
        public double ThrottlePercent { get; set; }
        public double BatteryVolts { get; set; }
        public double EstimatedRangeKm { get; set; }
        public DateTime UpdatedUtc { get; set; }
    }

    public static class Obd2Elm327Service
    {
        private static StreamSocket _socket;
        private static DataWriter _writer;
        private static DataReader _reader;
        private static readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);

        public static bool IsConnected { get; private set; }
        public static string ConnectedDeviceName { get; private set; }
        public static string ConnectedDeviceId { get; private set; }
        public static string LastInitSummary { get; private set; }

        public static event Action<string> Disconnected;

        public static async Task<List<ObdAdapterInfo>> ScanPairedSerialAdaptersAsync()
        {
            var results = new List<ObdAdapterInfo>();
            try
            {
                string selector = RfcommDeviceService.GetDeviceSelector(RfcommServiceId.SerialPort);
                DiagLog.Info("OBD2", "Scanning paired Bluetooth Classic SPP adapters...");
                DeviceInformationCollection services = await DeviceInformation.FindAllAsync(selector);
                if (services != null)
                {
                    foreach (DeviceInformation dev in services)
                    {
                        string name = string.IsNullOrWhiteSpace(dev.Name) ? "Bluetooth SPP Device" : dev.Name.Trim();
                        string upper = name.ToUpperInvariant();
                        bool likely = upper.Contains("OBD") || upper.Contains("ELM") || upper.Contains("VLINK")
                            || upper.Contains("KONNWEI") || upper.Contains("BAFX") || upper.Contains("CAR")
                            || upper.Contains("VGATE") || upper.Contains("SCAN");
                        results.Add(new ObdAdapterInfo
                        {
                            Id = dev.Id,
                            Name = name,
                            IsLikelyObd = likely
                        });
                    }
                }
                results.Sort((a, b) =>
                {
                    int cmp = b.IsLikelyObd.CompareTo(a.IsLikelyObd);
                    return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });
                DiagLog.Info("OBD2", "Scan complete: found " + results.Count + " paired SPP adapter(s).");
            }
            catch (Exception ex)
            {
                DiagLog.Error("OBD2", "ScanPairedSerialAdaptersAsync failed: " + ex.Message);
            }
            return results;
        }

        public static async Task<string> ConnectAsync(string deviceId, string deviceName)
        {
            Disconnect("Reconnect requested");
            try
            {
                DiagLog.Info("OBD2", "Connecting RFCOMM SPP to " + (deviceName ?? deviceId));
                RfcommDeviceService rfcomm = await RfcommDeviceService.FromIdAsync(deviceId);
                if (rfcomm == null)
                {
                    DiagLog.Warn("OBD2", "RfcommDeviceService.FromIdAsync returned null (permission denied or adapter busy).");
                    return "Permission denied or adapter busy. Check Windows Bluetooth settings.";
                }

                _socket = new StreamSocket();
                await _socket.ConnectAsync(
                    rfcomm.ConnectionHostName,
                    rfcomm.ConnectionServiceName,
                    SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);

                _writer = new DataWriter(_socket.OutputStream);
                _reader = new DataReader(_socket.InputStream);
                _reader.InputStreamOptions = InputStreamOptions.Partial;

                IsConnected = true;
                ConnectedDeviceId = deviceId;
                ConnectedDeviceName = string.IsNullOrWhiteSpace(deviceName) ? "ELM327 OBD-II" : deviceName;

                // Standard ELM327 AT initialization sequence
                string rReset = await SendCommandInternalAsync("ATZ", 2200);
                await SendCommandInternalAsync("ATE0", 800);
                await SendCommandInternalAsync("ATL0", 800);
                await SendCommandInternalAsync("ATS0", 800);
                await SendCommandInternalAsync("ATH0", 800);
                string rProto = await SendCommandInternalAsync("ATSP0", 1200);

                LastInitSummary = (string.IsNullOrWhiteSpace(rReset) ? "ELM327 Ready" : rReset.Trim())
                    + " | Proto=" + (string.IsNullOrWhiteSpace(rProto) ? "AUTO" : rProto.Trim());
                DiagLog.Info("OBD2", "ELM327 initialized on " + ConnectedDeviceName + ": " + LastInitSummary);
                return "Connected to " + ConnectedDeviceName + " (" + LastInitSummary + ")";
            }
            catch (Exception ex)
            {
                DiagLog.Error("OBD2", "ConnectAsync failed: " + ex.Message);
                Disconnect("Connect error: " + ex.Message);
                return "OBD-II connect failed: " + ex.Message;
            }
        }

        public static void Disconnect(string reason)
        {
            bool wasConnected = IsConnected;
            string prevName = ConnectedDeviceName;
            IsConnected = false;
            ConnectedDeviceName = null;
            ConnectedDeviceId = null;

            try { if (_writer != null) _writer.Dispose(); }
            catch (Exception ex) { DiagLog.Warn("OBD2", "Writer dispose: " + ex.Message); }
            try { if (_reader != null) _reader.Dispose(); }
            catch (Exception ex) { DiagLog.Warn("OBD2", "Reader dispose: " + ex.Message); }
            try { if (_socket != null) _socket.Dispose(); }
            catch (Exception ex) { DiagLog.Warn("OBD2", "Socket dispose: " + ex.Message); }

            _writer = null;
            _reader = null;
            _socket = null;

            if (wasConnected)
            {
                DiagLog.Info("OBD2", "Disconnected from " + (prevName ?? "OBD-II") + " (" + (reason ?? "manual") + ").");
                Action<string> handler = Disconnected;
                if (handler != null) handler(reason ?? "Disconnected");
            }
        }

        public static async Task<ObdTelemetrySnapshot> PollTelemetryOnceAsync(double fallbackSpeedKmh)
        {
            var snap = new ObdTelemetrySnapshot
            {
                IsLiveObd = true,
                ModeLabel = "OBD-II LIVE",
                SpeedKmh = fallbackSpeedKmh,
                Rpm = 0,
                CoolantC = 0,
                FuelPercent = -1,
                ThrottlePercent = 0,
                BatteryVolts = 0,
                EstimatedRangeKm = 0,
                UpdatedUtc = DateTime.UtcNow
            };

            if (!IsConnected)
            {
                snap.IsLiveObd = false;
                snap.ModeLabel = "DISCONNECTED";
                return snap;
            }

            try
            {
                string rRpm = await SendCommandInternalAsync("010C", 900);
                byte[] bRpm = ExtractMode01Payload(rRpm, 0x0C);
                if (bRpm != null && bRpm.Length >= 2)
                {
                    snap.Rpm = ((bRpm[0] * 256) + bRpm[1]) / 4;
                }

                string rSpd = await SendCommandInternalAsync("010D", 900);
                byte[] bSpd = ExtractMode01Payload(rSpd, 0x0D);
                if (bSpd != null && bSpd.Length >= 1)
                {
                    snap.SpeedKmh = bSpd[0];
                }

                string rCool = await SendCommandInternalAsync("0105", 900);
                byte[] bCool = ExtractMode01Payload(rCool, 0x05);
                if (bCool != null && bCool.Length >= 1)
                {
                    snap.CoolantC = bCool[0] - 40;
                }

                string rFuel = await SendCommandInternalAsync("012F", 900);
                byte[] bFuel = ExtractMode01Payload(rFuel, 0x2F);
                if (bFuel != null && bFuel.Length >= 1)
                {
                    snap.FuelPercent = Math.Round((bFuel[0] * 100.0) / 255.0, 1);
                    snap.EstimatedRangeKm = Math.Round((snap.FuelPercent / 100.0) * 520.0, 0);
                }

                string rThr = await SendCommandInternalAsync("0111", 900);
                byte[] bThr = ExtractMode01Payload(rThr, 0x11);
                if (bThr != null && bThr.Length >= 1)
                {
                    snap.ThrottlePercent = Math.Round((bThr[0] * 100.0) / 255.0, 1);
                }

                string rVolt = await SendCommandInternalAsync("ATRV", 900);
                snap.BatteryVolts = ParseVoltage(rVolt);
            }
            catch (Exception ex)
            {
                DiagLog.Error("OBD2", "Telemetry poll failed (disconnecting): " + ex.Message);
                Disconnect("Link lost during poll: " + ex.Message);
                snap.IsLiveObd = false;
                snap.ModeLabel = "DISCONNECTED";
            }

            return snap;
        }

        public static async Task<List<string>> ReadDtcCodesAsync()
        {
            var codes = new List<string>();
            if (!IsConnected)
            {
                codes.Add("Not connected to an ELM327 adapter.");
                return codes;
            }

            try
            {
                string raw = await SendCommandInternalAsync("03", 1800);
                DiagLog.Info("OBD2", "Mode 03 DTC raw response: " + (raw ?? "<empty>"));
                string hex = StripToHex(raw);
                int idx = hex.IndexOf("43", StringComparison.OrdinalIgnoreCase);
                if (idx < 0 || hex.Length < idx + 6)
                {
                    return codes;
                }

                string payload = hex.Substring(idx + 2);
                for (int i = 0; i + 3 < payload.Length; i += 4)
                {
                    string chunk = payload.Substring(i, 4);
                    if (chunk == "0000") continue;
                    string decoded = DecodeDtc4Hex(chunk);
                    if (!string.IsNullOrEmpty(decoded) && !codes.Contains(decoded))
                    {
                        codes.Add(decoded);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Error("OBD2", "ReadDtcCodesAsync failed: " + ex.Message);
                codes.Add("DTC read error: " + ex.Message);
            }
            return codes;
        }

        public static ObdTelemetrySnapshot ComputeVirtualGpsTelemetry(double speedKmh, double tripKm, bool hasGpsFix)
        {
            double clampedSpeed = Math.Max(0.0, speedKmh);
            int estRpm;
            if (clampedSpeed < 2.0) estRpm = 780;
            else if (clampedSpeed < 25.0) estRpm = (int)(1100 + clampedSpeed * 58.0);
            else if (clampedSpeed < 55.0) estRpm = (int)(1350 + (clampedSpeed - 20.0) * 38.0);
            else if (clampedSpeed < 90.0) estRpm = (int)(1750 + (clampedSpeed - 50.0) * 32.0);
            else estRpm = (int)Math.Min(5800, 2400 + (clampedSpeed - 85.0) * 28.0);

            double estThrottle = clampedSpeed < 2.0 ? 4.5 : Math.Min(92.0, 12.0 + clampedSpeed * 0.45);
            double estFuelPct = Math.Max(8.0, Math.Round(78.0 - (tripKm * 0.16), 1));
            double estRangeKm = Math.Round((estFuelPct / 100.0) * 520.0, 0);

            return new ObdTelemetrySnapshot
            {
                IsLiveObd = false,
                ModeLabel = hasGpsFix ? "GPS TELEMETRY" : "GPS STANDBY",
                SpeedKmh = Math.Round(clampedSpeed, 1),
                Rpm = estRpm,
                CoolantC = clampedSpeed > 2.0 ? 89 : 82,
                FuelPercent = estFuelPct,
                ThrottlePercent = Math.Round(estThrottle, 1),
                BatteryVolts = clampedSpeed > 2.0 ? 14.1 : 12.6,
                EstimatedRangeKm = estRangeKm,
                UpdatedUtc = DateTime.UtcNow
            };
        }

        private static async Task<string> SendCommandInternalAsync(string cmd, int timeoutMs)
        {
            if (!IsConnected || _writer == null || _reader == null) return "";
            await _ioLock.WaitAsync();
            try
            {
                _writer.WriteString(cmd + "\r");
                await _writer.StoreAsync();

                var sb = new StringBuilder();
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < deadline)
                {
                    int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                    if (remaining <= 0) break;

                    Task<uint> loadTask = _reader.LoadAsync(256).AsTask();
                    Task delayTask = Task.Delay(Math.Min(remaining, 350));
                    Task done = await Task.WhenAny(loadTask, delayTask);
                    if (done == loadTask)
                    {
                        uint count = await loadTask;
                        if (count == 0)
                        {
                            throw new Exception("Remote OBD-II stream closed");
                        }
                        string part = _reader.ReadString(count);
                        sb.Append(part);
                        if (part.Contains(">")) break;
                    }
                }
                return sb.ToString().Replace(">", "").Replace("\r", " ").Replace("\n", " ").Trim();
            }
            finally
            {
                _ioLock.Release();
            }
        }

        private static byte[] ExtractMode01Payload(string raw, byte pid)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string hex = StripToHex(raw);
            string marker = "41" + pid.ToString("X2", CultureInfo.InvariantCulture);
            int idx = hex.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            string dataHex = hex.Substring(idx + 4);
            int byteCount = dataHex.Length / 2;
            if (byteCount <= 0) return null;
            byte[] bytes = new byte[byteCount];
            for (int i = 0; i < byteCount; i++)
            {
                byte.TryParse(dataHex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]);
            }
            return bytes;
        }

        private static double ParseVoltage(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0.0;
            var sb = new StringBuilder();
            foreach (char c in raw)
            {
                if ((c >= '0' && c <= '9') || c == '.') sb.Append(c);
            }
            double v;
            return double.TryParse(sb.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0.0;
        }

        private static string StripToHex(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f'))
                {
                    sb.Append(char.ToUpperInvariant(c));
                }
            }
            return sb.ToString();
        }

        private static string DecodeDtc4Hex(string hex4)
        {
            if (string.IsNullOrEmpty(hex4) || hex4.Length != 4) return "";
            byte first;
            if (!byte.TryParse(hex4.Substring(0, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out first))
                return hex4;
            char[] sys = new char[] { 'P', 'C', 'B', 'U' };
            char prefix = sys[(first >> 2) & 0x03];
            int secondDigit = first & 0x03;
            string code = prefix.ToString() + secondDigit.ToString(CultureInfo.InvariantCulture) + hex4.Substring(1);
            string desc = LookupCommonDtc(code);
            return string.IsNullOrEmpty(desc) ? code : (code + " — " + desc);
        }

        private static string LookupCommonDtc(string code)
        {
            if (code == "P0300") return "Random/Multiple Cylinder Misfire";
            if (code == "P0171") return "System Too Lean (Bank 1)";
            if (code == "P0172") return "System Too Rich (Bank 1)";
            if (code == "P0420") return "Catalyst System Efficiency Below Threshold";
            if (code == "P0115") return "Engine Coolant Temp Sensor Circuit";
            if (code == "P0128") return "Coolant Thermostat Below Regulating Temp";
            if (code == "P0500") return "Vehicle Speed Sensor Malfunction";
            if (code == "P0562") return "System Voltage Low";
            return "";
        }
    }
}

using System;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public static class BluetoothBridgeService
    {
        public static readonly Guid BridgeServiceUuid = new Guid("8f6e1c40-5b2a-4d9f-9a11-7e3b2c4d5e6f");
        private static StreamSocket _socket;
        private static DataWriter _writer;
        private static DataReader _reader;

        public static bool IsConnected { get; private set; }
        public static string ConnectedDeviceName { get; private set; }

        public static async Task<string> ConnectAsync()
        {
            Disconnect();
            try
            {
                string selector = RfcommDeviceService.GetDeviceSelector(RfcommServiceId.FromUuid(BridgeServiceUuid));
                DeviceInformationCollection services = await DeviceInformation.FindAllAsync(selector);
                if (services == null || services.Count == 0)
                {
                    DiagLog.Warn("BT-BRIDGE", "No paired Bluetooth Bridge companion found (UUID " + BridgeServiceUuid + ").");
                    return "No paired Bluetooth Bridge device found. Pair your companion phone in Windows Bluetooth Settings first.";
                }

                RfcommDeviceService rfcomm = await RfcommDeviceService.FromIdAsync(services[0].Id);
                if (rfcomm == null)
                {
                    return "Bluetooth Bridge permission denied or device busy.";
                }

                _socket = new StreamSocket();
                await _socket.ConnectAsync(rfcomm.ConnectionHostName, rfcomm.ConnectionServiceName,
                    SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);
                _writer = new DataWriter(_socket.OutputStream);
                _reader = new DataReader(_socket.InputStream);
                _reader.InputStreamOptions = InputStreamOptions.Partial;

                IsConnected = true;
                ConnectedDeviceName = services[0].Name;
                DiagLog.Info("BT-BRIDGE", "Connected to Bluetooth Bridge: " + ConnectedDeviceName);
                return "Connected to " + ConnectedDeviceName;
            }
            catch (Exception ex)
            {
                Disconnect();
                DiagLog.Error("BT-BRIDGE", "Connect failed: " + ex.Message);
                return "Bluetooth Bridge error: " + ex.Message;
            }
        }

        public static int PacketCount { get; private set; }
        public static string LastRelayStatus { get; private set; }

        public static async Task<string> SendBridgePingAsync()
        {
            if (!IsConnected || _writer == null || _reader == null)
            {
                if (AppSettings.BtBridgeAutoReconnect)
                {
                    string rc = await ConnectAsync();
                    if (!IsConnected) return rc;
                }
                else
                {
                    return "Bluetooth Bridge not connected.";
                }
            }
            try
            {
                _writer.WriteString("PING\n");
                await _writer.StoreAsync();
                PacketCount++;
                Task<uint> loadTask = _reader.LoadAsync(128).AsTask();
                Task done = await Task.WhenAny(loadTask, Task.Delay(1500));
                if (done == loadTask)
                {
                    uint n = await loadTask;
                    string reply = n > 0 ? _reader.ReadString(n).Trim() : "OK";
                    LastRelayStatus = "Bridge OK (" + PacketCount + " pkts • " + reply + ")";
                    DiagLog.Info("BT-BRIDGE", LastRelayStatus);
                    return LastRelayStatus;
                }
                LastRelayStatus = "Ping sent (" + PacketCount + " pkts • awaiting companion reply)";
                DiagLog.Warn("BT-BRIDGE", LastRelayStatus);
                return LastRelayStatus;
            }
            catch (Exception ex)
            {
                DiagLog.Error("BT-BRIDGE", "Bridge ping failed: " + ex.Message);
                Disconnect();
                return "Bridge link lost: " + ex.Message;
            }
        }

        public static void Disconnect()
        {
            IsConnected = false;
            ConnectedDeviceName = null;
            try { if (_writer != null) _writer.Dispose(); } catch { }
            try { if (_reader != null) _reader.Dispose(); } catch { }
            try { if (_socket != null) _socket.Dispose(); } catch { }
            _writer = null;
            _reader = null;
            _socket = null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Plugin.BLE;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.EventArgs;
using System.Security.Cryptography;
using System.IO;

namespace Phone
{
    internal class BLEServer
    {
        private IBluetoothLE ble;
        private IAdapter adapter;
        private IService service;
        private ICharacteristic keyStateCharacteristic;
        private ICharacteristic authCharacteristic;
        private List<IDevice> subscribedDevices = new List<IDevice>();

        public static readonly Guid SERVICE_UUID = new Guid("12345678-1234-1234-1234-123456789ABC");
        public static readonly Guid KEYSTATE_CHARACTERISTIC_UUID = new Guid("12345678-1234-1234-1234-123456789ABD");
        public static readonly Guid AUTH_CHARACTERISTIC_UUID = new Guid("12345678-1234-1234-1234-123456789ABE");

        private byte[] AESKey;
        private byte[] AESIV;
        private bool isAdvertising = false;
        private int connectionStage = 0;
        private Dictionary<string, ClientSession> clientSessions = new Dictionary<string, ClientSession>();

        public bool IsAdvertising => isAdvertising;

        public BLEServer()
        {
            ble = CrossBluetoothLE.Current;
            adapter = ble.Adapter;
        }

        public async Task<bool> StartAdvertisingAsync(string deviceName = "CustomRemoteKey")
        {
            try
            {
                if (ble.State != BluetoothState.On)
                {
                    System.Diagnostics.Debug.WriteLine("Bluetooth is not turned on");
                    return false;
                }

                service = await adapter.CreateServiceAsync(SERVICE_UUID, true);
                if (service == null)
                {
                    System.Diagnostics.Debug.WriteLine("Failed to create service");
                    return false;
                }

                keyStateCharacteristic = await service.CreateCharacteristicAsync(
                    KEYSTATE_CHARACTERISTIC_UUID,
                    CharacteristicPropertyType.Notify | CharacteristicPropertyType.Read,
                    CharacteristicPermissionType.Read);

                authCharacteristic = await service.CreateCharacteristicAsync(
                    AUTH_CHARACTERISTIC_UUID,
                    CharacteristicPropertyType.Write | CharacteristicPropertyType.Read,
                    CharacteristicPermissionType.Write | CharacteristicPermissionType.Read);

                if (keyStateCharacteristic == null || authCharacteristic == null)
                {
                    System.Diagnostics.Debug.WriteLine("Failed to create characteristics");
                    return false;
                }

                keyStateCharacteristic.SubscribedCentrals += OnCentralSubscribed;
                keyStateCharacteristic.UnsubscribedCentrals += OnCentralUnsubscribed;
                authCharacteristic.WriteRequested += OnAuthWriteRequested;

                await adapter.StartAdvertisingServiceAsync(service, deviceName);
                isAdvertising = true;
                System.Diagnostics.Debug.WriteLine("BLE server started advertising");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error starting BLE server: {ex.Message}");
                return false;
            }
        }

        private void OnCentralSubscribed(object sender, CharacteristicSubscribedEventArgs e)
        {
            System.Diagnostics.Debug.WriteLine($"Central subscribed: {e.Central.Uuid}");
            if (!subscribedDevices.Any(d => d.Uuid == e.Central.Uuid))
            {
                subscribedDevices.Add(e.Central);
            }
        }

        private void OnCentralUnsubscribed(object sender, CharacteristicSubscribedEventArgs e)
        {
            System.Diagnostics.Debug.WriteLine($"Central unsubscribed: {e.Central.Uuid}");
            subscribedDevices.RemoveAll(d => d.Uuid == e.Central.Uuid);
            clientSessions.Remove(e.Central.Uuid.ToString());
        }

        private async void OnAuthWriteRequested(object sender, CharacteristicWriteRequestEventArgs e)
        {
            try
            {
                var data = e.Value;
                var deviceId = e.Central.Uuid.ToString();
                string decodedText = Encoding.UTF8.GetString(data);
                
                if (decodedText.StartsWith("PUBKEY:"))
                {
                    string publicKey = decodedText.Substring(7);
                    
                    GenerateAESKeys();
                    
                    byte[] combinedKey = new byte[AESKey.Length + AESIV.Length];
                    Array.Copy(AESKey, 0, combinedKey, 0, AESKey.Length);
                    Array.Copy(AESIV, 0, combinedKey, AESKey.Length, AESIV.Length);
                    
                    RSACryptoServiceProvider provider = new RSACryptoServiceProvider();
                    provider.FromXmlString(publicKey);
                    byte[] encryptedKey = provider.Encrypt(combinedKey, false);
                    
                    var session = new ClientSession
                    {
                        AESKey = AESKey,
                        AESIV = AESIV,
                        ConnectionStage = 1
                    };
                    clientSessions[deviceId] = session;
                    
                    e.RespondWithValue(encryptedKey);
                    System.Diagnostics.Debug.WriteLine("Authentication successful for device: " + deviceId);
                }
                else
                {
                    e.RespondWithValue(Encoding.UTF8.GetBytes("ERROR"));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error processing auth request: {ex.Message}");
                e.RespondWithValue(Encoding.UTF8.GetBytes("ERROR"));
            }
        }

        public async Task<bool> NotifyKeyStateAsync(bool pressed)
        {
            try
            {
                if (!IsAdvertising || subscribedDevices.Count == 0)
                    return false;

                var message = pressed ? "1" : "0";
                byte[] data = await EncryptDataAsync(message);
                
                await keyStateCharacteristic.NotifyValueAsync(data);
                System.Diagnostics.Debug.WriteLine($"Notified key state: {pressed}");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error notifying key state: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> NotifyDeviceNameAsync(string deviceName)
        {
            try
            {
                if (!IsAdvertising || subscribedDevices.Count == 0)
                    return false;

                var message = $"DENAME{deviceName}<EOM>";
                byte[] data = await EncryptDataAsync(message);
                
                await keyStateCharacteristic.NotifyValueAsync(data);
                System.Diagnostics.Debug.WriteLine($"Notified device name: {deviceName}");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error notifying device name: {ex.Message}");
                return false;
            }
        }

        private async Task<byte[]> EncryptDataAsync(string message)
        {
            if (clientSessions.Count > 0 && clientSessions.Values.First().ConnectionStage > 0)
            {
                var session = clientSessions.Values.First();
                using (Aes aes = Aes.Create())
                {
                    aes.Key = session.AESKey;
                    aes.IV = session.AESIV;
                    aes.KeySize = 256;
                    aes.BlockSize = 128;

                    ICryptoTransform encryptor = aes.CreateEncryptor();

                    using (MemoryStream ms = new MemoryStream())
                    {
                        using (CryptoStream csEncrypt = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
                        {
                            using (StreamWriter sw = new StreamWriter(csEncrypt))
                            {
                                sw.Write(message);
                            }
                        }
                        return ms.ToArray();
                    }
                }
            }
            else
            {
                return Encoding.UTF8.GetBytes(message);
            }
        }

        private void GenerateAESKeys()
        {
            using (Aes aes = Aes.Create())
            {
                aes.GenerateKey();
                aes.GenerateIV();
                AESKey = aes.Key;
                AESIV = aes.IV;
            }
        }

        public async Task StopAdvertisingAsync()
        {
            try
            {
                if (isAdvertising)
                {
                    await adapter.StopAdvertisingAsync();
                }

                subscribedDevices.Clear();
                clientSessions.Clear();
                service = null;
                keyStateCharacteristic = null;
                authCharacteristic = null;
                isAdvertising = false;
                connectionStage = 0;
                AESKey = null;
                AESIV = null;

                System.Diagnostics.Debug.WriteLine("BLE server stopped");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error stopping BLE server: {ex.Message}");
            }
        }

        private class ClientSession
        {
            public int ConnectionStage { get; set; } = 0;
            public byte[] AESKey { get; set; }
            public byte[] AESIV { get; set; }
            public Guid DeviceGUID { get; set; }
            public string DeviceName { get; set; }
        }
    }
}
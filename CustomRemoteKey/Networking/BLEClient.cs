using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using InTheHand.Bluetooth;
using InTheHand.Bluetooth.GenericAttributeProfile;
using System.Diagnostics;
using CustomRemoteKey.Event.Args;
using System.Security.Cryptography;
using System.IO;

namespace CustomRemoteKey.Networking
{
    internal class BLEClient
    {
        private BluetoothDevice connectedDevice;
        private GattDeviceService service;
        private GattCharacteristic keyStateCharacteristic;
        private GattCharacteristic authCharacteristic;
        
        public static readonly Guid SERVICE_UUID = new Guid("12345678-1234-1234-1234-123456789ABC");
        public static readonly Guid KEYSTATE_CHARACTERISTIC_UUID = new Guid("12345678-1234-1234-1234-123456789ABD");
        public static readonly Guid AUTH_CHARACTERISTIC_UUID = new Guid("12345678-1234-1234-1234-123456789ABE");

        private byte[] AESKey;
        private byte[] AESIV;
        private bool isConnected = false;
        private int connectionStage = 0;
        private string RSAPrivateKey;
        private string RSAPubKey;

        public event EventHandler<DeviceAddedEventArgs> OnDeviceAdded;
        public bool AcceptingNewConnection = false;

        public bool IsConnected => isConnected && connectedDevice != null;

        public void setPublicEncryptionData(string RSAPubKey, string RSAPrivateKey)
        {
            this.RSAPubKey = RSAPubKey;
            this.RSAPrivateKey = RSAPrivateKey;
        }

        public async Task<bool> ScanAndConnectAsync(string deviceName = "CustomRemoteKey")
        {
            try
            {
                var devices = await BluetoothDevice.ScanForDevicesAsync();
                
                var targetDevice = devices.FirstOrDefault(d => 
                    !string.IsNullOrEmpty(d.Name) && d.Name.Contains(deviceName));
                
                if (targetDevice == null)
                {
                    Debug.WriteLine("Target device not found");
                    return false;
                }

                connectedDevice = targetDevice;
                
                service = await connectedDevice.GetGattServiceAsync(SERVICE_UUID);
                if (service == null)
                {
                    Debug.WriteLine("Service not found");
                    return false;
                }

                keyStateCharacteristic = await service.GetCharacteristicAsync(KEYSTATE_CHARACTERISTIC_UUID);
                authCharacteristic = await service.GetCharacteristicAsync(AUTH_CHARACTERISTIC_UUID);

                if (keyStateCharacteristic == null || authCharacteristic == null)
                {
                    Debug.WriteLine("Characteristics not found");
                    return false;
                }

                keyStateCharacteristic.ValueChanged += OnKeyStateNotificationReceived;
                await keyStateCharacteristic.StartNotificationsAsync();

                isConnected = true;
                Debug.WriteLine("BLE client connected successfully");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error connecting to BLE device: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> AuthenticateAsync()
        {
            try
            {
                if (!IsConnected || connectionStage > 0)
                    return false;

                var publicKeyMessage = $"PUBKEY:{RSAPubKey}";
                await authCharacteristic.WriteValueAsync(Encoding.UTF8.GetBytes(publicKeyMessage));

                var response = await authCharacteristic.ReadValueAsync();
                if (response != null && response.Length > 0)
                {
                    try
                    {
                        RSACryptoServiceProvider provider = new RSACryptoServiceProvider();
                        provider.FromXmlString(RSAPrivateKey);
                        byte[] decryptedKey = provider.Decrypt(response, false);

                        AESKey = new byte[32];
                        AESIV = new byte[16];
                        Array.Copy(decryptedKey, 0, AESKey, 0, 32);
                        Array.Copy(decryptedKey, 32, AESIV, 0, 16);

                        connectionStage = 1;
                        Debug.WriteLine("BLE authentication successful");
                        return true;
                    }
                    catch (CryptographicException ex)
                    {
                        Debug.WriteLine($"Decryption failed: {ex.Message}");
                        return false;
                    }
                }

                Debug.WriteLine("BLE authentication failed");
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error during BLE authentication: {ex.Message}");
                return false;
            }
        }

        private void OnKeyStateNotificationReceived(object sender, GattCharacteristicValueChangedEventArgs e)
        {
            try
            {
                var data = e.Value;
                string decodedText = string.Empty;

                if (connectionStage > 0 && AESKey != null && AESIV != null)
                {
                    using (Aes aes = Aes.Create())
                    {
                        aes.Key = AESKey;
                        aes.IV = AESIV;
                        aes.BlockSize = 128;
                        aes.KeySize = 256;

                        ICryptoTransform decryptor = aes.CreateDecryptor(aes.Key, aes.IV);

                        using (MemoryStream msDecrypt = new MemoryStream(data))
                        {
                            using (CryptoStream csDecrypt = new CryptoStream(msDecrypt, decryptor, CryptoStreamMode.Read))
                            {
                                using (StreamReader reader = new StreamReader(csDecrypt))
                                {
                                    decodedText = reader.ReadToEnd();
                                }
                            }
                        }
                    }
                }
                else
                {
                    decodedText = Encoding.UTF8.GetString(data);
                }

                ProcessReceivedData(decodedText);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error processing notification: {ex.Message}");
            }
        }

        private void ProcessReceivedData(string decodedText)
        {
            try
            {
                if (decodedText.StartsWith("DENAME"))
                {
                    string deviceName = decodedText.Replace("DENAME", "").Replace("<EOM>", "");
                    Guid guid = Guid.NewGuid();
                    OnDeviceAdded?.Invoke(this, new DeviceAddedEventArgs(deviceName, guid));
                    Debug.WriteLine($"Device added: {deviceName}");
                }
                else if (decodedText == "1")
                {
                    MainWindow.Instance.HandleButtonPressed();
                    Debug.WriteLine("Button pressed");
                }
                else if (decodedText == "0")
                {
                    MainWindow.Instance.HandleButtonReleased();
                    Debug.WriteLine("Button released");
                }
                else
                {
                    Debug.WriteLine($"Received unknown data: {decodedText}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error processing received data: {ex.Message}");
            }
        }


        public async Task DisconnectAsync()
        {
            try
            {
                if (keyStateCharacteristic != null)
                {
                    await keyStateCharacteristic.StopNotificationsAsync();
                }

                connectedDevice = null;
                service = null;
                keyStateCharacteristic = null;
                authCharacteristic = null;
                isConnected = false;
                connectionStage = 0;
                AESKey = null;
                AESIV = null;

                Debug.WriteLine("BLE client disconnected");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error disconnecting BLE client: {ex.Message}");
            }
        }

    }
}
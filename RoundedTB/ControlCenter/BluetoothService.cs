using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace RoundedTB.ControlCenter
{
    public enum BluetoothDeviceKind
    {
        Other,
        Audio,
        Input,
        Gamepad,
        Phone,
        Computer
    }

    public class PairedBluetoothDevice
    {
        public string Id;
        public string Name;
        public string Address; // lowercase, 12 hex digits, no separators
        public bool IsConnected;
        public bool IsLowEnergy;
        public BluetoothDeviceKind Kind;
        public bool CanToggleAudio; // Connect/disconnect is possible through the Bluetooth audio driver
        public int LeAppearance; // GAP appearance value for LE devices (961 keyboard, 962 mouse, 964 gamepad...)

        /// <summary>
        /// Segoe Fluent Icons glyph for the device.
        /// </summary>
        public string Glyph
        {
            get
            {
                string lower = (Name ?? string.Empty).ToLowerInvariant();
                if (Kind == BluetoothDeviceKind.Audio)
                {
                    return "\uE7F6"; // Headphones
                }
                if (Kind == BluetoothDeviceKind.Phone)
                {
                    return "\uE8EA";
                }
                if (Kind == BluetoothDeviceKind.Computer)
                {
                    return "\uE7F8";
                }
                if (LeAppearance == 964 || LeAppearance == 963 || lower.Contains("controller") || lower.Contains("gamepad") || lower.Contains("dualsense") || lower.Contains("xbox"))
                {
                    return "\uE7FC"; // Game
                }
                if (LeAppearance == 962 || lower.Contains("mouse") || System.Text.RegularExpressions.Regex.IsMatch(lower, @"\b(m\d{3}|mx )"))
                {
                    return "\uE962"; // Mouse
                }
                if (LeAppearance == 961 || lower.Contains("keyboard") || lower.Contains("keys") || System.Text.RegularExpressions.Regex.IsMatch(lower, @"\b(k\d{2,3}|ek\d{2,3})"))
                {
                    return "\uE765"; // Keyboard
                }
                return "\uE702"; // Bluetooth
            }
        }
    }

    /// <summary>
    /// Paired Bluetooth devices and the Bluetooth radio, through the public Windows Runtime APIs.
    /// </summary>
    public static class BluetoothService
    {
        private const string IsConnectedProperty = "System.Devices.Aep.IsConnected";
        private const string AddressProperty = "System.Devices.Aep.DeviceAddress";
        private const string MajorClassProperty = "System.Devices.Aep.Bluetooth.Cod.Major";
        private const string LeCategoryProperty = "System.Devices.Aep.Bluetooth.Le.Appearance.Category";
        private const string LeAppearanceProperty = "System.Devices.Aep.Bluetooth.Le.Appearance";

        public static async Task<List<PairedBluetoothDevice>> GetPairedDevicesAsync()
        {
            List<PairedBluetoothDevice> devices = new List<PairedBluetoothDevice>();
            HashSet<string> audioKeys = new HashSet<string>();
            try
            {
                audioKeys = await Task.Run(CoreAudio.GetBluetoothAudioKeys);
            }
            catch (Exception) { }

            await AddAsync(devices, BluetoothDevice.GetDeviceSelectorFromPairingState(true), false,
                new[] { IsConnectedProperty, AddressProperty, MajorClassProperty });
            await AddAsync(devices, BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), true,
                new[] { IsConnectedProperty, AddressProperty, LeCategoryProperty, LeAppearanceProperty });

            foreach (PairedBluetoothDevice device in devices)
            {
                device.CanToggleAudio = audioKeys.Contains(device.Address) || audioKeys.Contains(CoreAudio.NameKey(device.Name));
                if (device.CanToggleAudio)
                {
                    device.Kind = BluetoothDeviceKind.Audio;
                }
            }

            // A device paired over both classic and LE shows up twice; keep the classic entry
            return devices
                .GroupBy(d => string.IsNullOrEmpty(d.Address) ? d.Id : d.Address)
                .Select(g => g.OrderBy(d => d.IsLowEnergy).First())
                .OrderByDescending(d => d.IsConnected)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static async Task AddAsync(List<PairedBluetoothDevice> devices, string selector, bool lowEnergy, string[] properties)
        {
            try
            {
                DeviceInformationCollection found = await DeviceInformation.FindAllAsync(selector, properties, DeviceInformationKind.AssociationEndpoint);
                foreach (DeviceInformation info in found)
                {
                    devices.Add(new PairedBluetoothDevice
                    {
                        Id = info.Id,
                        Name = string.IsNullOrWhiteSpace(info.Name) ? "Unknown device" : info.Name,
                        Address = CoreAudio.NormaliseAddress(Get<string>(info, AddressProperty)),
                        IsConnected = Get<bool?>(info, IsConnectedProperty) == true,
                        IsLowEnergy = lowEnergy,
                        Kind = lowEnergy ? KindFromLeCategory(Get<object>(info, LeCategoryProperty)) : KindFromMajorClass(Get<object>(info, MajorClassProperty)),
                        LeAppearance = lowEnergy ? ToInt(Get<object>(info, LeAppearanceProperty)) : 0
                    });
                }
            }
            catch (Exception) { }
        }

        private static T Get<T>(DeviceInformation info, string key)
        {
            if (info.Properties.TryGetValue(key, out object value) && value is T typed)
            {
                return typed;
            }
            return default;
        }

        private static int ToInt(object value)
        {
            try
            {
                return value == null ? 0 : Convert.ToInt32(value);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static BluetoothDeviceKind KindFromMajorClass(object value)
        {
            // Bluetooth Class of Device major classes
            switch (Convert.ToInt32(value ?? 0))
            {
                case 1: return BluetoothDeviceKind.Computer;
                case 2: return BluetoothDeviceKind.Phone;
                case 4: return BluetoothDeviceKind.Audio;
                case 5: return BluetoothDeviceKind.Input; // Peripheral: keyboards, mice, gamepads
                default: return BluetoothDeviceKind.Other;
            }
        }

        private static BluetoothDeviceKind KindFromLeCategory(object value)
        {
            // GAP appearance categories
            switch (Convert.ToInt32(value ?? 0))
            {
                case 1: return BluetoothDeviceKind.Phone;
                case 2: return BluetoothDeviceKind.Computer;
                case 15: return BluetoothDeviceKind.Input; // HID
                case 37: case 33: case 34: return BluetoothDeviceKind.Audio;
                default: return BluetoothDeviceKind.Other;
            }
        }

        // ------------------------------------------------------------------ radio

        public static async Task<Radio> GetRadioAsync()
        {
            try
            {
                IReadOnlyList<Radio> radios = await Radio.GetRadiosAsync();
                return radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <returns>true if the radio ended up in the requested state.</returns>
        public static async Task<bool> SetRadioAsync(bool on)
        {
            try
            {
                RadioAccessStatus access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed)
                {
                    return false;
                }
                Radio radio = await GetRadioAsync();
                if (radio == null)
                {
                    return false;
                }
                RadioAccessStatus result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
                return result == RadioAccessStatus.Allowed;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

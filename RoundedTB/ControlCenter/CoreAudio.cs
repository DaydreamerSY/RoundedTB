using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RoundedTB.ControlCenter
{
    /// <summary>
    /// A sound output (render endpoint).
    /// </summary>
    public class AudioOutput
    {
        public string Id;
        public string Name;
        public bool IsDefault;
    }

    /// <summary>
    /// Minimal Core Audio wrapper: list outputs, switch the default output, master volume and mute,
    /// and the Bluetooth audio "one-shot" connect/disconnect used by the Bluetooth flyout.
    /// All calls are synchronous COM calls; use them from an MTA/background thread or the UI thread.
    /// </summary>
    public static class CoreAudio
    {
        // ------------------------------------------------------------------ outputs

        public static List<AudioOutput> GetOutputs()
        {
            List<AudioOutput> outputs = new List<AudioOutput>();
            IMMDeviceEnumerator enumerator = CreateEnumerator();
            string defaultId = GetDefaultOutputId(enumerator);

            Check(enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out IMMDeviceCollection collection));
            Check(collection.GetCount(out uint count));
            for (uint i = 0; i < count; i++)
            {
                Check(collection.Item(i, out IMMDevice device));
                Check(device.GetId(out string id));
                outputs.Add(new AudioOutput { Id = id, Name = GetFriendlyName(device), IsDefault = id == defaultId });
            }
            outputs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return outputs;
        }

        /// <summary>
        /// Makes the output the default for every role (console, multimedia, communications), like the
        /// Windows sound flyout does. Uses the long-standing but undocumented IPolicyConfig interface.
        /// </summary>
        public static void SetDefaultOutput(string deviceId)
        {
            IPolicyConfig policy = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")));
            Check(policy.SetDefaultEndpoint(deviceId, ERole.eConsole));
            Check(policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia));
            Check(policy.SetDefaultEndpoint(deviceId, ERole.eCommunications));
        }

        public static string GetDefaultOutputName()
        {
            try
            {
                IMMDeviceEnumerator enumerator = CreateEnumerator();
                Check(enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out IMMDevice device));
                return GetFriendlyName(device);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ volume

        public static float GetVolume()
        {
            IAudioEndpointVolume volume = GetDefaultVolume();
            if (volume == null)
            {
                return 0;
            }
            Check(volume.GetMasterVolumeLevelScalar(out float level));
            return level;
        }

        public static void SetVolume(float level)
        {
            IAudioEndpointVolume volume = GetDefaultVolume();
            if (volume == null)
            {
                return;
            }
            Guid context = Guid.Empty;
            Check(volume.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context));
        }

        public static bool GetMute()
        {
            IAudioEndpointVolume volume = GetDefaultVolume();
            if (volume == null)
            {
                return false;
            }
            Check(volume.GetMute(out bool muted));
            return muted;
        }

        public static void SetMute(bool muted)
        {
            IAudioEndpointVolume volume = GetDefaultVolume();
            if (volume == null)
            {
                return;
            }
            Guid context = Guid.Empty;
            Check(volume.SetMute(muted, ref context));
        }

        private static IAudioEndpointVolume GetDefaultVolume()
        {
            try
            {
                IMMDeviceEnumerator enumerator = CreateEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out IMMDevice device) != 0)
                {
                    return null;
                }
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                Check(device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object volume));
                return (IAudioEndpointVolume)volume;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ Bluetooth audio connect/disconnect

        /// <summary>
        /// Keys of every device that has a Bluetooth audio endpoint (connected or not), so the Bluetooth flyout
        /// knows which devices it can connect/disconnect: the lowercase 12-digit address when the driver exposes
        /// it, and "name:" + the lowercase device name (a disconnected headset only keeps its hands-free endpoint,
        /// whose id has no address but whose name is "Headset (Device name)").
        /// </summary>
        public static HashSet<string> GetBluetoothAudioKeys()
        {
            HashSet<string> keys = new HashSet<string>();
            foreach ((string address, string name, IKsControl _) in EnumerateBluetoothAudioControls())
            {
                if (address != null)
                {
                    keys.Add(address);
                }
                if (name != null)
                {
                    keys.Add(NameKey(name));
                }
            }
            return keys;
        }

        public static string NameKey(string deviceName)
        {
            return "name:" + (deviceName ?? string.Empty).Trim().ToLowerInvariant();
        }

        /// <summary>
        /// Asks the Bluetooth audio driver to connect (reconnect) or disconnect the device's audio profiles.
        /// This is the same "one-shot" request the Windows sound settings use for "Connect"/"Disconnect".
        /// </summary>
        /// <returns>true if at least one audio endpoint of the device accepted the request.</returns>
        public static bool SetBluetoothAudioConnected(string address, string deviceName, bool connect)
        {
            address = NormaliseAddress(address);
            string nameKey = NameKey(deviceName);
            bool any = false;
            foreach ((string endpointAddress, string endpointName, IKsControl control) in EnumerateBluetoothAudioControls())
            {
                bool sameDevice = (endpointAddress != null && endpointAddress == address)
                    || (endpointName != null && NameKey(endpointName) == nameKey);
                if (!sameDevice)
                {
                    continue;
                }
                KSIDENTIFIER property = new KSIDENTIFIER
                {
                    Set = KSPROPSETID_BtAudio,
                    Id = connect ? KSPROPERTY_ONESHOT_RECONNECT : KSPROPERTY_ONESHOT_DISCONNECT,
                    Flags = KSPROPERTY_TYPE_GET
                };
                int hr = control.KsProperty(ref property, (uint)Marshal.SizeOf<KSIDENTIFIER>(), IntPtr.Zero, 0, out _);
                // The driver answers with ERROR_NOT_FOUND / ERROR_SET_NOT_FOUND when the profile is already in that state
                if (hr == 0 || hr == unchecked((int)0x80070490) || hr == unchecked((int)0x80070492))
                {
                    any = true;
                }
            }
            return any;
        }

        /// <summary>
        /// Every endpoint with its state and the KS filter it's connected to (for the log, to diagnose devices).
        /// </summary>
        public static List<string> DescribeEndpoints()
        {
            List<string> lines = new List<string>();
            IMMDeviceEnumerator enumerator = CreateEnumerator();
            if (enumerator.EnumAudioEndpoints(EDataFlow.eAll, DEVICE_STATEMASK_ALL, out IMMDeviceCollection collection) != 0)
            {
                return lines;
            }
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                try
                {
                    collection.Item(i, out IMMDevice device);
                    device.GetState(out uint state);
                    string filterId = "?";
                    Guid topologyIid = typeof(IDeviceTopology).GUID;
                    if (device.Activate(ref topologyIid, CLSCTX_ALL, IntPtr.Zero, out object topologyObject) == 0
                        && ((IDeviceTopology)topologyObject).GetConnector(0, out IConnector connector) == 0)
                    {
                        connector.GetDeviceIdConnectedTo(out filterId);
                    }
                    lines.Add($"{GetFriendlyName(device)} | state={state} | {filterId}");
                }
                catch (Exception ex)
                {
                    lines.Add($"#{i}: {ex.Message}");
                }
            }
            return lines;
        }

        public static string NormaliseAddress(string address)
        {
            return (address ?? string.Empty).Replace(":", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
        }

        /// <summary>
        /// Walks every render/capture endpoint (including unplugged ones, which is what a disconnected Bluetooth
        /// headset looks like) to the KS filter it's connected to. Bluetooth audio filters live under BTHENUM /
        /// BTHHFENUM and carry the device's address in their id; their IKsControl accepts the one-shot requests.
        /// </summary>
        /// <summary>
        /// Step-by-step trace of the Bluetooth audio lookup (written to rtb.log when connecting fails).
        /// </summary>
        public static List<string> Diagnostics { get; } = new List<string>();

        private static void Trace(string message)
        {
            lock (Diagnostics)
            {
                Diagnostics.Add(message);
                if (Diagnostics.Count > 200)
                {
                    Diagnostics.RemoveAt(0);
                }
            }
        }

        private static IEnumerable<(string address, string name, IKsControl control)> EnumerateBluetoothAudioControls()
        {
            List<(string, string, IKsControl)> result = new List<(string, string, IKsControl)>();
            IMMDeviceEnumerator enumerator;
            try
            {
                enumerator = CreateEnumerator();
            }
            catch (Exception)
            {
                return result;
            }

            if (enumerator.EnumAudioEndpoints(EDataFlow.eAll, DEVICE_STATE_ACTIVE | DEVICE_STATE_UNPLUGGED, out IMMDeviceCollection collection) != 0)
            {
                return result;
            }
            collection.GetCount(out uint count);
            HashSet<string> seenFilters = new HashSet<string>();

            for (uint i = 0; i < count; i++)
            {
                try
                {
                    if (collection.Item(i, out IMMDevice device) != 0)
                    {
                        continue;
                    }
                    Guid topologyIid = typeof(IDeviceTopology).GUID;
                    if (device.Activate(ref topologyIid, CLSCTX_ALL, IntPtr.Zero, out object topologyObject) != 0)
                    {
                        continue;
                    }
                    IDeviceTopology topology = (IDeviceTopology)topologyObject;
                    if (topology.GetConnector(0, out IConnector connector) != 0)
                    {
                        continue;
                    }
                    if (connector.GetDeviceIdConnectedTo(out string filterId) != 0 || filterId == null)
                    {
                        continue;
                    }
                    string lower = filterId.ToLowerInvariant();
                    if (!lower.Contains("bthenum") && !lower.Contains("bthhfenum"))
                    {
                        continue;
                    }
                    string address = ExtractAddress(lower);
                    string name = ExtractDeviceName(GetFriendlyName(device));
                    if ((address == null && name == null) || !seenFilters.Add(lower))
                    {
                        continue;
                    }
                    // The KS filter itself is reachable as a device; IKsControl is activated on it
                    int hrFilter = enumerator.GetDevice(filterId, out IMMDevice filter);
                    if (hrFilter != 0)
                    {
                        Trace($"{name ?? address}: GetDevice(filter) failed 0x{hrFilter:X8}");
                        continue;
                    }
                    Guid ksIid = typeof(IKsControl).GUID;
                    int hrActivate = filter.Activate(ref ksIid, CLSCTX_ALL, IntPtr.Zero, out object ks);
                    if (hrActivate != 0)
                    {
                        Trace($"{name ?? address}: Activate(IKsControl) failed 0x{hrActivate:X8}");
                        continue;
                    }
                    result.Add((address, name, (IKsControl)ks));
                    Trace($"{name ?? address}: ok ({lower})");
                }
                catch (Exception ex)
                {
                    // One odd endpoint shouldn't stop the rest
                    Trace($"endpoint {i}: {ex.GetType().Name} {ex.Message}");
                }
            }
            return result;
        }

        /// <summary>
        /// Pulls the 12 hex digit Bluetooth address out of a KS filter id such as
        /// "{2}.\\?\bthenum#{0000110b-...}_vid&amp;0001004c_pid&amp;200a#8&amp;135e220&amp;0&amp;00e138129492_c00000000#{...}\...".
        /// </summary>
        private static string ExtractAddress(string filterId)
        {
            System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(filterId, @"[&#_]([0-9a-f]{12})(?:_c[0-9a-f]+)?#");
            return match.Success ? match.Groups[1].Value : null;
        }

        /// <summary>
        /// "Headset (2- EDIFIER W820NB Plus)" -> "EDIFIER W820NB Plus".
        /// </summary>
        private static string ExtractDeviceName(string endpointName)
        {
            if (string.IsNullOrEmpty(endpointName))
            {
                return null;
            }
            int open = endpointName.LastIndexOf('('), close = endpointName.LastIndexOf(')');
            if (open < 0 || close <= open)
            {
                return null;
            }
            string inner = endpointName.Substring(open + 1, close - open - 1).Trim();
            System.Text.RegularExpressions.Match numbered = System.Text.RegularExpressions.Regex.Match(inner, @"^\d+-\s*(.+)$");
            return numbered.Success ? numbered.Groups[1].Value : inner;
        }

        // ------------------------------------------------------------------ helpers

        private static IMMDeviceEnumerator CreateEnumerator()
        {
            return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
        }

        private static string GetDefaultOutputId(IMMDeviceEnumerator enumerator)
        {
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out IMMDevice device) != 0)
            {
                return null;
            }
            device.GetId(out string id);
            return id;
        }

        private static string GetFriendlyName(IMMDevice device)
        {
            if (device.OpenPropertyStore(STGM_READ, out IPropertyStore store) != 0)
            {
                return "Unknown device";
            }
            PROPERTYKEY key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            PROPVARIANT value = default;
            try
            {
                if (store.GetValue(ref key, out value) == 0 && value.vt == VT_LPWSTR && value.pointer != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(value.pointer);
                }
                return "Unknown device";
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }

        private static void Check(int hr)
        {
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
        }

        // ------------------------------------------------------------------ interop

        private const uint DEVICE_STATE_ACTIVE = 0x1, DEVICE_STATE_NOTPRESENT = 0x4, DEVICE_STATE_UNPLUGGED = 0x8, DEVICE_STATEMASK_ALL = 0xF;
        private const uint CLSCTX_INPROC_SERVER = 0x1, CLSCTX_ALL = 0x17;
        private const uint STGM_READ = 0;
        private const short VT_LPWSTR = 31;
        private const uint KSPROPERTY_ONESHOT_RECONNECT = 0, KSPROPERTY_ONESHOT_DISCONNECT = 1, KSPROPERTY_TYPE_GET = 1;
        private static readonly Guid KSPROPSETID_BtAudio = new Guid("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");

        private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
        private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public short vt;
            [FieldOffset(8)] public IntPtr pointer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KSIDENTIFIER { public Guid Set; public uint Id; public uint Flags; }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT value);

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int Commit();
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
            [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
            [PreserveSig] int ResetDeviceFormat(IntPtr a);
            [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
            [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
            [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
            [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
            [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ERole role);
            [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
        }

        [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceTopology
        {
            [PreserveSig] int GetConnectorCount(out uint count);
            [PreserveSig] int GetConnector(uint index, out IConnector connector);
            [PreserveSig] int GetSubunitCount(out uint count);
            [PreserveSig] int GetSubunit(uint index, out IntPtr subunit);
            [PreserveSig] int GetPartById(uint id, out IntPtr part);
            [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSignalPath(IntPtr from, IntPtr to, [MarshalAs(UnmanagedType.Bool)] bool rejectMixedPaths, out IntPtr parts);
        }

        [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IConnector
        {
            [PreserveSig] int GetConnectorType(out int type);
            [PreserveSig] int GetDataFlow(out int flow);
            [PreserveSig] int ConnectTo(IConnector other);
            [PreserveSig] int Disconnect();
            [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
            [PreserveSig] int GetConnectedTo(out IConnector other);
            [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPart
        {
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int GetLocalId(out uint id);
            [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetPartType(out int type);
            [PreserveSig] int GetSubType(out Guid subType);
            [PreserveSig] int GetControlInterfaceCount(out uint count);
            [PreserveSig] int GetControlInterface(uint index, out IntPtr controlInterface);
            [PreserveSig] int EnumPartsIncoming(out IntPtr parts);
            [PreserveSig] int EnumPartsOutgoing(out IntPtr parts);
            [PreserveSig] int GetTopologyObject(out IntPtr topology);
            [PreserveSig] int Activate(uint clsContext, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            [PreserveSig] int RegisterControlChangeCallback(ref Guid iid, IntPtr notify);
            [PreserveSig] int UnregisterControlChangeCallback(IntPtr notify);
        }

        [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IKsControl
        {
            [PreserveSig] int KsProperty(ref KSIDENTIFIER property, uint propertyLength, IntPtr data, uint dataLength, out uint bytesReturned);
            [PreserveSig] int KsMethod(ref KSIDENTIFIER method, uint methodLength, IntPtr data, uint dataLength, out uint bytesReturned);
            [PreserveSig] int KsEvent(IntPtr eventId, uint eventLength, IntPtr data, uint dataLength, out uint bytesReturned);
        }
    }
}

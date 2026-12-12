using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Canario
{
    // Windows switches a Bluetooth headset to "call mode" (Hands-Free, mono, low quality)
    // as soon as any program opens its microphone. Disabling the Hands-Free audio
    // endpoints leaves programs nothing to open. Per machine, but needs no elevation,
    // and it is undone the same way.
    public static class CallMode
    {
        public class Endpoint
        {
            public string Id;
            public string Name;
            public bool Capture;
            public bool Disabled;
        }

        const int Render = 0, Capture = 1;
        const int Active = 1, DisabledState = 2, Unplugged = 8;

        // Every Hands-Free endpoint of the headset that currently exists.
        public static List<Endpoint> Find(string headset)
        {
            List<Endpoint> found = new List<Endpoint>();
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                for (int flow = Render; flow <= Capture; flow++)
                {
                    IMMDeviceCollection devices;
                    Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(flow, Active | DisabledState | Unplugged, out devices));
                    int count;
                    devices.GetCount(out count);
                    for (int i = 0; i < count; i++)
                    {
                        IMMDevice device;
                        devices.Item(i, out device);
                        IPropertyStore store;
                        device.OpenPropertyStore(0, out store);
                        // The adapter the endpoint belongs to, e.g. "QCY H3" or "QCY H3 Hands-Free".
                        string adapter = Read(store, new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);
                        string name = Read(store, new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
                        bool ours = adapter.StartsWith(headset, StringComparison.OrdinalIgnoreCase)
                            || name.IndexOf("(" + headset, StringComparison.OrdinalIgnoreCase) >= 0;
                        // A2DP (music) has no microphone, so every capture endpoint is Hands-Free.
                        bool handsFree = flow == Capture
                            || (adapter + " " + name).IndexOf("Hands-Free", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (ours && handsFree)
                        {
                            Endpoint e = new Endpoint();
                            device.GetId(out e.Id);
                            int state;
                            device.GetState(out state);
                            e.Disabled = state == DisabledState;
                            e.Capture = flow == Capture;
                            e.Name = name;
                            found.Add(e);
                        }
                        Marshal.ReleaseComObject(store);
                        Marshal.ReleaseComObject(device);
                    }
                    Marshal.ReleaseComObject(devices);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
            return found;
        }

        // Makes the endpoints match the wish; returns how many are now blocked.
        public static int Apply(string headset, bool block)
        {
            int blocked = 0;
            foreach (Endpoint e in Find(headset))
            {
                if (e.Disabled != block)
                {
                    IPolicyConfig policy = (IPolicyConfig)new PolicyConfigClient();
                    try { Marshal.ThrowExceptionForHR(policy.SetEndpointVisibility(e.Id, block ? 0 : 1)); }
                    finally { Marshal.ReleaseComObject(policy); }
                }
                if (block) blocked++;
            }
            return blocked;
        }

        static string Read(IPropertyStore store, Guid format, int id)
        {
            PropertyKey key = new PropertyKey { Format = format, Id = id };
            PropVariant value;
            if (store.GetValue(ref key, out value) != 0) return "";
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "" : ""; }
            finally { PropVariantClear(ref value); }
        }

        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PropVariant value);

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey { public Guid Format; public int Id; }

        [StructLayout(LayoutKind.Sequential)]
        struct PropVariant
        {
            public ushort Type, R1, R2, R3;
            public IntPtr Pointer;
            public IntPtr More;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, out IntPtr result);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        class PolicyConfigClient { }

        // Undocumented but stable since Windows 7; the Sound control panel uses it.
        // Only the last method is called, the others hold its place in the table.
        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat();
            [PreserveSig] int GetDeviceFormat();
            [PreserveSig] int ResetDeviceFormat();
            [PreserveSig] int SetDeviceFormat();
            [PreserveSig] int GetProcessingPeriod();
            [PreserveSig] int SetProcessingPeriod();
            [PreserveSig] int GetShareMode();
            [PreserveSig] int SetShareMode();
            [PreserveSig] int GetPropertyValue();
            [PreserveSig] int SetPropertyValue();
            [PreserveSig] int SetDefaultEndpoint();
            [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
        }
    }
}

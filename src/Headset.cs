using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Ports;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Canario
{
    public class EqBand
    {
        public int Freq;
        public short Gain;   // 1/100 dB
        public int Q;        // x100
        public byte Type;
    }

    public class Equalizer
    {
        public byte Index;
        public short Master; // 1/100 dB
        public List<EqBand> Bands = new List<EqBand>();

        // value = [index][master][freq gain q type] x bands
        public static Equalizer Parse(byte[] value)
        {
            if (value == null || value.Length < 10 || (value.Length - 3) % 7 != 0) return null;
            Equalizer eq = new Equalizer { Index = value[0], Master = BitConverter.ToInt16(value, 1) };
            for (int i = 3; i < value.Length; i += 7)
                eq.Bands.Add(new EqBand
                {
                    Freq = BitConverter.ToUInt16(value, i),
                    Gain = BitConverter.ToInt16(value, i + 2),
                    Q = BitConverter.ToUInt16(value, i + 4),
                    Type = value[i + 6]
                });
            return eq;
        }

        public byte[] Value()
        {
            List<byte> b = new List<byte>();
            b.Add(Index);
            b.AddRange(BitConverter.GetBytes(Master));
            foreach (EqBand band in Bands)
            {
                b.AddRange(BitConverter.GetBytes((ushort)band.Freq));
                b.AddRange(BitConverter.GetBytes(band.Gain));
                b.AddRange(BitConverter.GetBytes((ushort)band.Q));
                b.Add(band.Type);
            }
            return b.ToArray();
        }
    }

    // Listening mode: sub 1 = noise cancelling, 2 = off, 3 = transparency.
    public class Noise
    {
        public const byte Cancel = 1, Off = 2, Transparency = 3;
        public byte Mode;
        public byte Profile; // 1 noisy, 2 commute, 3 indoor, 4 wind, 5 adaptive
        public byte Level;   // 0..2 for profiles 1..3

        public static bool HasLevel(int profile) { return profile >= 1 && profile <= 3; }
    }

    public class State
    {
        public bool Connected;
        public Noise Noise;
        public Equalizer Eq;
        public int Battery = -1;
        public string Problem = "";
    }

    // Talks to the QCY H3 over its Bluetooth serial port (JieLi "RCSP" frames):
    // FE DC BA | flags | opcode | length (big endian) | body | EF
    // All traffic happens on one worker thread.
    public class Headset
    {
        const byte Custom = 0xFF, TargetInfo = 0x03, AdvInfo = 0xC1, AdvRequest = 0xC4;
        const byte IdNoise = 0x17, IdEq = 0x22;

        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly List<byte> inbox = new List<byte>();
        SerialPort port;
        byte sequence;
        DateTime nextBattery = DateTime.MinValue;
        volatile bool watching;
        State state = new State();

        public string Name = "QCY H3";
        public event Action<State> Changed;

        public void Start()
        {
            Thread t = new Thread(Run) { IsBackground = true };
            t.Start();
        }

        // While the window is visible the port stays open and the state is polled.
        public void Watch(bool on)
        {
            watching = on;
            if (on) Refresh();
        }

        public void Refresh()
        {
            Post(delegate { nextBattery = DateTime.MinValue; ReadAll(); });
        }

        public void SetNoise(byte mode, byte profile, byte level)
        {
            byte[] value = mode == Noise.Off ? new byte[] { 2, 0, 0 }
                : mode == Noise.Transparency ? new byte[] { 3, 1, 4 }
                : new byte[] { 1, profile, Noise.HasLevel(profile) ? level : (byte)0 };
            Post(delegate
            {
                Open();
                Write(IdNoise, value);
                ReadNoise();
                Publish();
            });
        }

        // Keeps the headset's own band frequencies and widths; only gains change.
        public void SetGains(double[] db)
        {
            Post(delegate
            {
                Open();
                if (state.Eq == null) ReadEq();
                if (state.Eq == null || state.Eq.Bands.Count != db.Length) throw new InvalidOperationException("equalizador não lido");
                Equalizer eq = Equalizer.Parse(state.Eq.Value());
                double highest = 0;
                for (int i = 0; i < db.Length; i++)
                {
                    eq.Bands[i].Gain = (short)Math.Round(db[i] * 100);
                    highest = Math.Max(highest, db[i]);
                }
                eq.Index = 0;
                // Lower the overall volume by the largest boost so nothing distorts.
                eq.Master = (short)(highest > 0 ? -Math.Round((highest + 1.5) * 100) : 0);
                Write(IdEq, eq.Value());
                ReadEq();
                Publish();
            });
        }

        // Puts back an equalizer exactly as it was read earlier.
        public void Restore(byte[] value)
        {
            Post(delegate
            {
                Open();
                Write(IdEq, value);
                ReadEq();
                Publish();
            });
        }

        void Post(Action action) { queue.Add(action); }

        void Run()
        {
            while (true)
            {
                Action action;
                if (queue.TryTake(out action, watching ? 3000 : 5000)) Guard(action);
                else if (watching) Guard(delegate { ReadAll(); });
                else if (DateTime.Now >= nextBattery) Guard(delegate { ReadAll(); });
                else Close(); // idle in the tray: leave the headset alone
            }
        }

        void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                if (state.Connected || state.Problem != ex.Message) Log.Write("fone: " + ex.Message);
                Close();
                state = new State { Problem = ex.Message };
                nextBattery = DateTime.Now.AddMinutes(1);
                Publish();
            }
        }

        void ReadAll()
        {
            Open();
            ReadNoise();
            if (state.Eq == null || watching) ReadEq();
            if (DateTime.Now >= nextBattery)
            {
                ReadBattery();
                nextBattery = DateTime.Now.AddMinutes(5);
            }
            Publish();
        }

        void Publish()
        {
            state.Connected = port != null || state.Connected && state.Problem == "";
            State copy = new State
            {
                Connected = state.Connected,
                Noise = state.Noise,
                Eq = state.Eq,
                Battery = state.Battery,
                Problem = state.Problem
            };
            if (Changed != null) Changed(copy);
        }

        // ---- messages ----

        void ReadNoise()
        {
            byte[] v = Query(IdNoise);
            if (v != null && v.Length >= 3) state.Noise = new Noise { Mode = v[0], Profile = v[1], Level = v[2] };
        }

        void ReadEq()
        {
            Equalizer eq = Equalizer.Parse(Query(IdEq));
            if (eq != null) state.Eq = eq;
        }

        void ReadBattery()
        {
            // reply data: [length][type 0][percent | 0x80 when charging]...
            byte[] data = Transact(AdvInfo, new byte[] { 0, 0, 0, 1 });
            if (data.Length >= 3 && data[1] == 0) state.Battery = Math.Min(100, data[2] & 0x7F);
        }

        byte[] Query(byte id)
        {
            byte[] data = Transact(Custom, new byte[] { 0xFE, 1, id });
            for (int i = 0; i + 1 < data.Length; i += 2 + data[i + 1])
                if (data[i] == id && i + 2 + data[i + 1] <= data.Length)
                {
                    byte[] value = new byte[data[i + 1]];
                    Array.Copy(data, i + 2, value, 0, value.Length);
                    return value;
                }
            return null;
        }

        void Write(byte id, byte[] value)
        {
            List<byte> p = new List<byte> { id, (byte)value.Length };
            p.AddRange(value);
            Transact(Custom, p.ToArray());
        }

        // Sends a command and returns the data of its reply.
        byte[] Transact(byte opcode, byte[] parameters)
        {
            sequence = (byte)(sequence % 255 + 1);
            Send(0xC0, opcode, new byte[] { sequence }, parameters);
            DateTime deadline = DateTime.Now.AddSeconds(3);
            while (DateTime.Now < deadline)
            {
                byte flags, op;
                byte[] body;
                if (!NextFrame(out flags, out op, out body))
                {
                    int n = port.BytesToRead;
                    if (n == 0) { Thread.Sleep(20); continue; }
                    byte[] chunk = new byte[n];
                    n = port.Read(chunk, 0, n);
                    for (int i = 0; i < n; i++) inbox.Add(chunk[i]);
                    continue;
                }
                // Physical button presses ask for an acknowledgement.
                if ((flags & 0x80) != 0 && op == AdvRequest && body.Length > 0)
                    Send(0x00, op, new byte[] { 0, body[0] }, new byte[0]);
                if ((flags & 0x80) == 0 && op == opcode && body.Length >= 2 && body[1] == sequence)
                {
                    if (body[0] != 0) throw new InvalidOperationException("o fone recusou o comando (código " + body[0] + ")");
                    byte[] data = new byte[body.Length - 2];
                    Array.Copy(body, 2, data, 0, data.Length);
                    return data;
                }
            }
            throw new TimeoutException("o fone não respondeu");
        }

        void Send(byte flags, byte opcode, byte[] head, byte[] parameters)
        {
            int length = head.Length + parameters.Length;
            List<byte> f = new List<byte> { 0xFE, 0xDC, 0xBA, flags, opcode, (byte)(length >> 8), (byte)length };
            f.AddRange(head);
            f.AddRange(parameters);
            f.Add(0xEF);
            port.Write(f.ToArray(), 0, f.Count);
        }

        bool NextFrame(out byte flags, out byte opcode, out byte[] body)
        {
            flags = opcode = 0;
            body = null;
            while (inbox.Count >= 8)
            {
                if (inbox[0] != 0xFE || inbox[1] != 0xDC || inbox[2] != 0xBA) { inbox.RemoveAt(0); continue; }
                int length = inbox[5] << 8 | inbox[6];
                if (length > 2048) { inbox.RemoveAt(0); continue; }
                if (inbox.Count < 8 + length) return false;
                if (inbox[7 + length] != 0xEF) { inbox.RemoveAt(0); continue; }
                flags = inbox[3];
                opcode = inbox[4];
                body = inbox.GetRange(7, length).ToArray();
                inbox.RemoveRange(0, 8 + length);
                return true;
            }
            return false;
        }

        // ---- port ----

        void Open()
        {
            if (port != null) return;
            string com = FindPort(Name);
            if (com == null) throw new InvalidOperationException("fone não pareado");
            SerialPort p = new SerialPort(com, 115200);
            p.ReadTimeout = 2000;
            p.WriteTimeout = 3000;
            try { p.Open(); }
            catch (Exception)
            {
                p.Dispose();
                throw new InvalidOperationException("fone desligado ou fora de alcance");
            }
            port = p;
            inbox.Clear();
            state.Problem = "";
            // The headset expects this greeting before it answers status requests.
            Transact(TargetInfo, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x00 });
        }

        void Close()
        {
            if (port == null) return;
            try { port.Close(); }
            catch (Exception ex) { Log.Write("porta: " + ex.Message); }
            port = null;
        }

        // The outgoing COM port Windows created for the paired headset.
        static string FindPort(string name)
        {
            using (RegistryKey devices = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices"))
            using (RegistryKey bus = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHENUM"))
            {
                if (devices == null || bus == null) return null;
                foreach (string address in devices.GetSubKeyNames())
                {
                    using (RegistryKey device = devices.OpenSubKey(address))
                    {
                        byte[] raw = device.GetValue("Name") as byte[];
                        if (raw == null || !Encoding.UTF8.GetString(raw).TrimEnd('\0').StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    foreach (string service in bus.GetSubKeyNames())
                    {
                        if (!service.StartsWith("{00001101-", StringComparison.OrdinalIgnoreCase)) continue;
                        using (RegistryKey instances = bus.OpenSubKey(service))
                            foreach (string instance in instances.GetSubKeyNames())
                            {
                                if (instance.IndexOf("&" + address + "_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                using (RegistryKey parameters = instances.OpenSubKey(instance + @"\Device Parameters"))
                                {
                                    string com = parameters == null ? null : parameters.GetValue("PortName") as string;
                                    if (com != null) return com;
                                }
                            }
                    }
                }
            }
            return null;
        }
    }
}

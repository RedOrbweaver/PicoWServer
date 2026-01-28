using System.Net;
using System.Threading;
using System;
using System.ComponentModel;
using static Packets;
using static DeviceController;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using System.Linq;

[Serializable]
public class WS2811 : BufferedLEDStrip
{   
    public new enum FORMAT : ushort
    {
        ERROR = 0,

        RGB_8=123,
        RBG_8=132,
        GRB_8=213,
        GBR_8=231,
        BRG_8=312,
        BGR_8=321,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WS2811_Settings
    {
        public byte pin;
        [MarshalAs(UnmanagedType.I1)]
        public bool invert_pin;
        public ushort n_leds;
        [MarshalAs(UnmanagedType.I1)]
        public bool enable_buffering;
        [MarshalAs(UnmanagedType.I1)]
        public bool slow;
        public FORMAT format;
    };
    public override ushort SettingsLen => (ushort)Marshal.SizeOf<WS2811_Settings>();

    public override byte[] SettingsBytes {get; set;} = new byte[Marshal.SizeOf<WS2811_Settings>()];
    public WS2811_Settings Settings => DeserializeStruct<WS2811_Settings>(SettingsBytes);
    public override LEDStrip.FORMAT Format => (LEDStrip.FORMAT)(ushort)Settings.format;
    public byte Pin => Settings.pin;
    public bool Buffering => Settings.enable_buffering;
    public bool Slow => Settings.slow;
    public bool InvertPin => Settings.invert_pin;
    public override ushort N_LEDS => Settings.n_leds;

    public WS2811()
    {
        Console.WriteLine("New WS2811 interface created");
    }
    ~WS2811()
    {   
    }
}
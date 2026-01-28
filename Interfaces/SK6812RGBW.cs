[Serializable]
public class SK6812RGBW : BufferedLEDStrip
{   
    public new enum FORMAT : ushort
    {
        ERROR = 0,

        WRGB_8=4123,
        WRBG_8=4132,
        WGRB_8=4213,
        WGBR_8=4231,
        WBRG_8=4312,
        WBGR_8=4321,
        RGBW_8=1234,
        RBGW_8=1324,
        GRBW_8=2134,
        GBRW_8=2314,
        BRGW_8=3124,
        BGRW_8=3214,
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SK6812RGBW_Settings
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
    public override ushort SettingsLen => (ushort)Marshal.SizeOf<SK6812RGBW_Settings>();

    public override byte[] SettingsBytes {get; set;} = new byte[Marshal.SizeOf<SK6812RGBW_Settings>()];
    public SK6812RGBW_Settings Settings => DeserializeStruct<SK6812RGBW_Settings>(SettingsBytes);
    public override LEDStrip.FORMAT Format => (LEDStrip.FORMAT)(ushort)Settings.format;
    public byte Pin => Settings.pin;
    public bool Buffering => Settings.enable_buffering;
    public bool Slow => Settings.slow;
    public bool InvertPin => Settings.invert_pin;
    public override ushort N_LEDS => Settings.n_leds;

    public SK6812RGBW()
    {
        Console.WriteLine("New SK6812RGBW interface created");
    }
    ~SK6812RGBW()
    {   
    }
}
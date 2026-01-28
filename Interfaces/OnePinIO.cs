using System.Xml.Xsl;
using System.ComponentModel;
using static DeviceController;

[Serializable]
public class OnePinIO : Interface
{
    public enum DIRECTION : byte
    {
        ERROR = 0,
        OUT,
        IN,
    }
    public enum PULL : byte
    {
        ERROR = 0,
        NONE,
        UP,
        DOWN,
    };
    public enum WRITE_MODE : byte
    {
        ERROR = 0,
        NONE,
        TRUE_FALSE,
        BITSTREAM,
    };
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct OnePinIO_Settings
    {
        public byte pin;
        public DIRECTION direction;
        public PULL pull;
        public WRITE_MODE write_mode;
        public byte default_value;
        public byte delay_us;
        public byte invert_pin;
    };

    public override byte[] SettingsBytes { get; set; } = new byte[Marshal.SizeOf<OnePinIO_Settings>()];
    public override ushort SettingsLen => (ushort)Marshal.SizeOf<OnePinIO_Settings>();
    public OnePinIO_Settings Settings => DeserializeStruct<OnePinIO_Settings>(SettingsBytes);

    public PULL Pull => Settings.pull;
    public DIRECTION Direction => Settings.direction;
    public WRITE_MODE WriteMode => Settings.write_mode;
    public byte Pin => Settings.pin;

    bool _lastValue = false;
    public override HResponse WriteRaw(byte len, byte[] data)
    {
        _lastValue = data.Last() != 0;
        return base.WriteRaw(len, data);
    }

    public bool Value
    {
        get
        {
            if(Settings.direction == DIRECTION.IN)
                throw new NotImplementedException();
            return _lastValue;
        }
        set
        {
            Assert(Settings.direction == DIRECTION.OUT);
            WriteRaw(1, new byte[]{(byte)(value ? 1 : 0)});
            _lastValue = value;
        }
    }

    public override void FinishInitialization(bool islocal)
    {
        _lastValue = Settings.default_value != 0;
    }
}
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
using System.Drawing;

[Serializable]
public abstract class LEDStrip : Interface
{
    public abstract ushort N_LEDS {get;}
    public enum FORMAT : ushort
    {
        ERROR=0,

        W_8=1,

        FORMAT2_START=12,
        CW_8=12, // cold-warm
        WC_8=21, // warm-cold
        FORMAT2_END = 21,

        FORMAT3_START=123,
        RGB_8=123,
        RBG_8=132,
        GRB_8=213,
        GBR_8=231,
        BRG_8=312,
        BGR_8=321,
        FORMAT3_END = 321,
        
        FORMAT4_START=1234,
        RGBW_8=1234,
        RBGW_8=1324,
        GRBW_8=2134,
        GBRW_8=2314,
        BRGW_8=3124,
        BGRW_8=3214,
        WRGB_8=4123,
        WRBG_8=4132,
        WGRB_8=4213,
        WGBR_8=4231,
        WBRG_8=4312,
        WBGR_8=4321,
        FORMAT4_END=4321,
    };
    public static bool IsFormatValid(FORMAT format)
    {
        return Enum.IsDefined(typeof(FORMAT), format);
    }
    public static int GetFormatChannels(FORMAT format)
    {
        Assert(IsFormatValid(format));
        if(format == FORMAT.W_8)
            return 1;
        else if(format >= FORMAT.FORMAT2_START && format <= FORMAT.FORMAT2_END)
            return 2;
        else if(format >= FORMAT.FORMAT3_START && format <= FORMAT.FORMAT3_END)
            return 3;
        else if(format >= FORMAT.FORMAT4_START && format <= FORMAT.FORMAT4_END)
            return 4;
        throw new Exception("Invalid format");
    }
    public static int GetFormatChannelWidth(FORMAT format)
    {
        Assert(IsFormatValid(format));
        return 1;
    }
    public virtual int Channels => GetFormatChannels(Format);
    public virtual int ChannelWidth => GetFormatChannelWidth(Format);
    public virtual int ColorLength => Channels*ChannelWidth;
    
    public byte[] ColorsToBytes(Color[] colors)
    {
        Assert(ChannelWidth == 1, "ChannelWidth > 1 not implemented");
        byte[] buf = new byte[colors.Length * ColorLength];
        for(int i = 0; i < colors.Length; i += ChannelWidth)
        {
            buf[i*Channels] = (byte)colors[i].R;
            if(Channels > 1)
                buf[i*Channels+1] = (byte)colors[i].G;
            if(Channels > 2)
                buf[i*Channels+2] = (byte)colors[i].B;
            if(Channels > 3)
                buf[i*Channels+3] = (byte)colors[i].A;
        }
        return buf;
    }
    protected abstract void ChangeBufferData(ushort start, ushort end, byte[] data);
    public virtual ushort BufferLength => (ushort)(N_LEDS * 3);
    public abstract FORMAT Format {get;}

    public void SetColors(byte[] data, int led_start_index)
    {
        Assert(data.Length % ColorLength == 0);
        Assert(led_start_index*ColorLength + data.Length <= BufferLength);
        ChangeBufferData((ushort)(led_start_index * ColorLength), (ushort)(led_start_index * ColorLength + data.Length), data);
    }
    public void SetColors(Color[] data, int led_start_index)
    {
        SetColors(ColorsToBytes(data), led_start_index);
    }
    public void SetColors(byte[] data)
    {
        Assert(data.Length == BufferLength);
        SetColors(data, 0);
    }
    
    public void SetColors(Color[] colors)
    {
        Assert(colors.Length == N_LEDS);
        byte[] buf = ColorsToBytes(colors);
        SetColors(buf);
    }

    public void SetColor(Color color, ushort start, ushort end)
    {
        Assert(end > start);
        Assert(end <= N_LEDS);
        Color[] colors = new Color[end-start];
        for(int i = 0; i < end-start; i++)
        {
            colors[i] = color;
        }
        SetColors(colors, start);
    }

    public void SetColor(Color color)
    {
        Color[] colors = new Color[N_LEDS];
        for(int i = 0; i < N_LEDS; i++)
        {
            colors[i] = color;
        }
        SetColors(colors);
    }

}
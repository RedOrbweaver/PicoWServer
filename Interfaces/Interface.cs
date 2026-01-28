using System;
using System.ComponentModel;
using static Packets;
using static DeviceController;
using System.Threading.Tasks;

[Serializable]
public abstract class Interface
{
    //public event PropertyChangedEventHandler PropertyChanged;

    public DeviceController DC;

    [StructLayout(LayoutKind.Sequential)]
    public struct ManifestSTRUCT
    {
        byte n_pins = 0;
        byte n_pwn = 0;
        byte n_spi = 0;
        byte n_i2c = 0;
        byte n_pio = 0;
        byte n_interrupt = 0;
        byte n_timer = 0;
        ushort n_memory = 0;
        uint n_flash = 0;
        public ManifestSTRUCT()
        {
        }
    }

    public string Name{get; set;} = "";
    public bool Initialized {get; protected set;}
    public ulong DeviceID {get; set;}
    public byte ID {get; set;}
    public bool Enabled {get; set;}
    public abstract byte[] SettingsBytes {get; set;}
    public abstract ushort SettingsLen {get;}
    public byte[] ManifestBytes {get; set;}
    public string CustomName {get; set;}
    public virtual string Signature => $"{TypeName}({CustomName}, {DeviceID}, {ID})";

    public ManifestSTRUCT Manifest => DeserializeStruct<ManifestSTRUCT>(ManifestBytes);

    public ushort[] BufferSizes;
    public byte[][] BufferStates;
    public int NBuffers => BufferSizes.Length;
    public virtual bool SyncBuffers {get; protected set;} = true;

    public virtual string TypeName => this.GetType().Name;


    public void RemoteWriteBufferState(byte index, ushort offset, ushort len, byte[] data)
    {
        Assert(index < NBuffers);
        Assert(offset + len <= BufferSizes[index]);
        data.Subset(0, len).CopyTo(BufferStates[index], offset);
    }
    public void SyncBuffer(byte index, ushort offset, ushort len, byte[] data)
    {   
        if(!SyncBuffers)
            return;
        Assert(index < NBuffers);
        Assert(offset + len <= BufferSizes[index]);
        RemoteWriteBufferState(index, offset, len, data);
    }

    public virtual HResponse SendBuffer(byte index, ushort offset, ushort len, bool respond= true)
    {
        return DC.SendBuffer(DeviceID, ID, index, offset, len, respond);
    }
    public virtual HResponse WriteRaw(byte len, byte[] data)
    {
        Assert(data.Length < MAX_RW_LENGTH && len <= data.Length);
        return DC.WriteRaw(DeviceID, ID, data, true);
    }
    public virtual HResponse WriteBuffer(byte index, ushort offset, byte[] data, ushort len=0, bool respond = true)
    {
        if(len == 0)
            len = (ushort)data.Length;
        Assert(index < NBuffers);
        Assert(offset < BufferSizes[index] && offset+len <= BufferSizes[index]);
        Assert(len <= MAX_RW_LENGTH && data.Length >= len);
        data.CopyTo(BufferStates[index], offset);
        SyncBuffer(index, offset, len, data);
        return DC.WriteBuffer(DeviceID, ID, index, offset, data, respond);
    }
    public virtual HResponse ReadBuffer(byte index, ushort offset, ushort len)
    {
        Assert(index < NBuffers);
        Assert(offset < BufferSizes[index] && offset+len <= BufferSizes[index]);
        Assert(len <= MAX_RW_LENGTH);
        var hr = DC.ReadBuffer(DeviceID, ID, index, offset, len);
        hr.OnSuccess((r) => 
        {
            var res = r.AsInterfaceResponse;
            if(res.response.resp == INTERFACE_MESSAGE_RESPONSE.OK)
            {
                res.data.CopyTo(BufferStates[index], offset);
                SyncBuffer(index, offset, len, res.data);
            }
        });
        return hr;
    }
    public abstract void FinishInitialization(bool islocal);
    public async virtual Task Initialize(string name, ulong deviceid, byte[] settings, bool enable)
    {
        //Assert(DC.IsServerSide());
        Assert(name.Length <= 16);
        Assert(settings.Length == SettingsLen);

        this.DeviceID = deviceid;
        SettingsBytes = settings;
        this.CustomName = name;
        this.Enabled = enable;

        HResponse response;

        response = DC.CreateInterface(deviceid, TypeName, name, settings, enable);

        
        await response.Task.Task;

        Assert(response != null);
        Assert(response.Task.Task.IsCompleted);

        var res = response.AsInterfaceResponse;
        if(res.response.resp != INTERFACE_MESSAGE_RESPONSE.OK)
        {
            throw new Exception($"Failed to create interface ${name} of type ${TypeName}, code: {res.response.resp}");
        }

        this.ID = res.data[0];

        FinishInitialization(false);

        Initialized = true;
    }
    
    public virtual void InitializeLocal(string name, ulong deviceid, byte interfaceid, byte[] settings, bool enable)
    {
        this.CustomName = name;
        this.DeviceID = deviceid;
        this.ID = interfaceid;
        this.SettingsBytes = settings;
        this.Enabled = true;

        FinishInitialization(true);

        Initialized = true;
    }
    public virtual void Tick(float delta)
    {

    }

    // public override void _Ready()
    // {
    //     if(this.IsServerSide())
    //         PropertyChanged += AutoRPCOnlyRemote;
    // }

}
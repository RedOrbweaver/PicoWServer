using System.Globalization;
using System.Threading;
using System.Buffers;
using System.Net.NetworkInformation;
using System.Threading.Tasks.Sources;
using System.Runtime.InteropServices;
using System.Net.Cache;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using static Packets;
using Microsoft.VisualBasic;
using System.Threading.Tasks;
using static DeviceServer;
using System.Runtime.CompilerServices;
using System.Dynamic;
using System.Diagnostics.Tracing;
using System.Data.Common;
using System.ComponentModel;
using System.Net.Http.Headers;

public class DeviceController
{
    const int MAX_RESPONSES_KEPT = 8194;
    const int RESPONSE_TIMEOUT = 10000;
    const bool RESPONSE_TIMEOUTS_DISABLED = false;
    //public ServerState ServerState;
    public DeviceServer DeviceServer;
    public List<Interface> Interfaces = new List<Interface>();
    public List<Device> Devices = new List<Device>();
    Dictionary<ulong, Device> DevicesByID = new Dictionary<ulong, Device>();
    public Action<Device> OnDeviceNewCall = (o) => {};
    public Action<Device> OnDeviceReadyCall = (o) => {};
    public Action<Device, DEVICE_DISCONNECT_REASON> OnDeviceDisconnectedCall = (o, oo) => {};
    public Action<Interface> OnInterfaceNewCall = (o) => {};
    public Action<ulong, string, string, string> OnInterfaceFailedCreate = (o, oo, ooo, oooo) => {};

    public class HResponse
    {
        Device _device;
        Action<HResponse> _on_completion;
        Action<HResponse> _on_success;
        Action<HResponse> _on_timed_out;
        public ulong DeviceID {get; private set;}
        public bool IsSuccess {get; private set;}
        public bool IsCompeted {get; private set;}
        public bool IsTimedOut {get; private set;}
        public byte[] Packet {get; private set;}
        public byte[] Response {get; private set;}
        public uint RequestID {get; private set;}
        public int SenderID {get; private set;}
        public uint SenderRequestID {get; private set;}
        public PACKET_TYPE SentType {get; private set;}
        public PACKET_TYPE ResponseType {get; private set;}
        public DateTime SentTime {get; private set;}
        public DateTime ResponseTime {get; private set;}
        public uint Timeout {get; private set;}
        public ManualResetEvent OnCompletionEvent {get; private set;}
        public ManualResetEvent OnTimeoutEvent {get; private set;}
        public TaskCompletionSource<HResponse> Task {get; private set;}
        public object CustomData = null;

        bool _timeoutDisabled = false;
        public bool DisableTimeout
        {
            get => _timeoutDisabled;
            set
            {
                Assert(!IsTimedOut);
                _timeoutDisabled = true;
            }
        }



        public CoreResponsePacket AsCoreResponse 
        {
            get
            {
                Assert(IsSuccess);
                Assert(SentType == PACKET_TYPE.CORE_COMMAND);

                return DeserializeStruct<CoreResponsePacket>(Response);
            }
        }

        public InterfaceResponsePacket AsInterfaceResponse
        {
            get
            {
                Assert(IsSuccess);
                Assert(SentType == PACKET_TYPE.INTERFACE_MESSAGE);

                return DeserializeStruct<InterfaceResponsePacket>(Response);
            }
        }

        public void OnSuccess(Action<HResponse> f)
        {
            if(IsSuccess)
            {
                f(this);
            }
            else
            {
                _on_success += f;
            }
        }
        
        public void OnCompleted(Action<HResponse> f)
        {
            if(IsSuccess || IsTimedOut)
            {
                f(this);
            }
            else
            {
                _on_completion += f;
            }
        }
        public void OnCompleted(Action<uint, Device, PACKET_TYPE, byte[]> f)
        {
            OnSuccess((r) => f(r.RequestID, r._device, r.ResponseType, r.Response));
        }
        public void OnCompleted(Action<uint, Device, InterfaceResponsePacket> f)
        {
            Assert(SentType == PACKET_TYPE.INTERFACE_MESSAGE);
            OnSuccess((r) => 
                f(r.RequestID, r._device, 
                DeserializeStruct<InterfaceResponsePacket>(r.Response.ToList().GetRange(0, Marshal.SizeOf<InterfaceResponsePacket>()).ToArray())));
        }
        public void OnCompleted(Action<uint, Device, CoreResponsePacket> f)
        {
            Assert(SentType == PACKET_TYPE.CORE_COMMAND);
            OnSuccess((r) => 
                f(r.RequestID, r._device, 
                DeserializeStruct<CoreResponsePacket>(r.Response.ToList().GetRange(0, Marshal.SizeOf<InterfaceResponsePacket>()).ToArray())));
        }
        public void OnTimedOut(Action<HResponse> r)
        {
            Assert(!DisableTimeout);
            if(IsTimedOut)
                r(this);
            else
                _on_timed_out += r;
        }
        public void SetCompleted(PACKET_TYPE type, byte[] data)
        {
            Assert(type == PACKET_TYPE.CORE_RESPONSE || type == PACKET_TYPE.INTERFACE_RESPONSE);
            ResponseType = type;
            Response = data;
            ResponseTime = DateTime.UtcNow;
            IsSuccess = true;
            IsCompeted = true;
            if(_on_success != null)
                _on_success(this);
            if(_on_completion != null)
                _on_completion(this);


            OnCompletionEvent.Set();
            Task.SetResult(this);
        }
        public void SetTimedOut()
        {
            IsTimedOut = true;
            IsCompeted = true;
            if(_on_timed_out != null)
                _on_timed_out(this);
            if(_on_completion != null)
                _on_completion(this);

            OnTimeoutEvent.Set();
            OnCompletionEvent.Set();
            Task.TrySetCanceled();
        }
        public HResponse(int senderid, uint sender_request_id, uint requestid, Device device, byte[] packet, PACKET_TYPE packet_type, uint timeout = RESPONSE_TIMEOUT)
        {
            Assert(packet_type == PACKET_TYPE.CORE_COMMAND || packet_type == PACKET_TYPE.INTERFACE_MESSAGE);
            this.SenderID = senderid;
            this.SenderRequestID = sender_request_id;
            this.RequestID = requestid;
            this._device = device;
            this.DeviceID = device.DeviceID;
            this.Packet = packet;
            this.SentType = packet_type;
            this.SentTime = DateTime.UtcNow;
            this.Timeout = timeout;
            this.OnCompletionEvent = new ManualResetEvent(false);
            this.OnTimeoutEvent = new ManualResetEvent(false);
            this.Task = new TaskCompletionSource<HResponse>();
        }
    }

    object _idCounterLock = new object();
    uint _idCounter = 1;
    public uint NextPacketID()
    {
        //Assert(this.IsServerSide());
        lock(_idCounterLock)
        {
            if(_idCounter == 0)
                _idCounter++;
            return (_idCounter++) & 0x7FFFFFFF; // msbit is always 0
        }
    }

    List<HResponse> _responses = new List<HResponse>();
    Dictionary<uint, HResponse> _responses_by_id = new Dictionary<uint, HResponse>();

    public void RemoveResponseHandle(HResponse hr, bool set_timed_out)
    {
        if(set_timed_out)
            hr.SetTimedOut();
        _responses.Remove(hr);
        _responses_by_id.Remove(hr.RequestID);
    }
    void AddResponseHandle(HResponse hr)
    {
        if(_responses_by_id.ContainsKey(hr.RequestID))
            RemoveResponseHandle(_responses_by_id[hr.RequestID], true);
        _responses.Add(hr);
        _responses_by_id.Add(hr.RequestID, hr);
    }

    HResponse CreateHResponse(ulong deviceid, byte[] data, PACKET_TYPE type, uint packet_id, int sender_id, uint sender_packet_id)
    {
        Assert(packet_id != 0);
        HResponse hr = new HResponse(sender_id, sender_packet_id, packet_id, DevicesByID[deviceid], data, type);
        // if(sender_id != CustomMultiplayer.GetNetworkUniqueId())
        // {
        //     hr.OnSuccess((hr) => RpcId(hr.SenderID, 
        //         nameof(SetResponseHandleCompleted), hr.SenderRequestID, hr.ResponseType, hr.Response));
        // }
        AddResponseHandle(hr);
        return hr;
    }

    
    void SetResponseHandleCompleted(uint packet_id, PACKET_TYPE type, byte[] data)
    {
        if(_responses_by_id.ContainsKey(packet_id))
        {
            var hr = _responses_by_id[packet_id];
            hr.SetCompleted(type, data);
            RemoveResponseHandle(hr, false);
        }
        else
        {
            Console.WriteLine($"Cound not complete HResponse {packet_id} to response of type {type}: NOT FOUND");
        }
    }
    HResponse SendPacket(ulong deviceid, PACKET_TYPE type, byte[] data, int sender_id, uint sender_request_id, uint request_id, bool createhresponse)
    {
        //Assert(this.IsServerSide());

        DeviceServer.SendPacket(DeviceServer.GetEndpoint(deviceid), type, data);

        if(!createhresponse)
            return null;

        return CreateHResponse(deviceid, data, type, request_id & 0x7FFFFFFF, sender_id, sender_request_id);
    }
    
    public HResponse SendCorePacket(ulong deviceid, CORE_MESSAGE_TYPE type, byte[] data, int sender_id, uint request_id)
    {
        // if(!this.IsServerSide())
        // {
        //     RpcId(SERVER_ID, nameof(SendCorePacket), deviceid, type, data, sender_id, request_id);
        //     return CreateHResponse(deviceid, data, PACKET_TYPE.CORE_COMMAND, request_id, sender_id, request_id);
        // }
        uint id = (uint)request_id;//(sender_id == CustomMultiplayer.GetNetworkUniqueId()) ? request_id : NextPacketID();

        CorePacket packet = new ();
        packet.type = PACKET_TYPE.CORE_COMMAND;
        packet.mark = PACKET_UNIQUE_MARK;
        packet.messagetype = type;
        packet.request_id = id;
        packet.data = data ?? new byte[MAX_MESSAGE_LENGTH];
        if(packet.data.Length < MAX_MESSAGE_LENGTH)
        {
            packet.data = Enumerable.Concat(packet.data, new byte[MAX_MESSAGE_LENGTH - packet.data.Length]).ToArray();
        }
        return SendPacket(deviceid, PACKET_TYPE.CORE_COMMAND, SerializeStruct(packet), sender_id, request_id, id, true);
    }
    public HResponse SendCorePacket(ulong deviceid, CORE_MESSAGE_TYPE type, byte[] data)
    {
        return SendCorePacket(deviceid, type, data, 1, NextPacketID());
    }
    
    public HResponse SendInterfacePacket(ulong deviceid, byte interfaceid, INTERFACE_MESSAGE_TYPE type, byte[] data, int sender_id, uint request_id, bool respond)
    {


        uint id = request_id;//(sender_id == CustomMultiplayer.GetNetworkUniqueId()) ? request_id : NextPacketID();

        if(!respond)
            id |= 0x80000000; // set msbit to 1

        InterfaceMessagePacket packet = new ();
        packet.packettype = PACKET_TYPE.INTERFACE_MESSAGE;
        packet.messagetype = type;
        packet.request_id = id;
        packet.datalen = (byte)(data?.Length ?? 0);
        packet.data = data ?? new byte[MAX_MESSAGE_LENGTH];
        packet.interface_id = interfaceid;
        if(packet.data.Length < MAX_MESSAGE_LENGTH)
        {
            packet.data = Enumerable.Concat(packet.data, new byte[MAX_MESSAGE_LENGTH - packet.data.Length]).ToArray();
        }


        return SendPacket(deviceid, PACKET_TYPE.INTERFACE_MESSAGE, SerializeStruct(packet), sender_id, request_id, id, respond);
    }
    public HResponse SendInterfacePacket(ulong deviceid, byte interfaceid, INTERFACE_MESSAGE_TYPE type, byte[] data, bool respond)
    {
        return SendInterfacePacket(deviceid, interfaceid, type, data, 1, NextPacketID(), respond);
    }

    public HResponse SendBuffer(ulong deviceid, byte interfaceid, byte index, ushort offset, ushort len, bool respond)
    {
        MSGSendBuffer msg = new();

        msg.buffer_index = index;
        msg.offset = offset;
        msg.len = len;

        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.SEND_BUFFER, SerializeStruct(msg), respond);
    }
    public HResponse WriteRaw(ulong deviceid, byte interfaceid, byte[] data, bool respond)
    {
        Assert(data.Length <= MAX_RW_LENGTH);

        MSGWriteRaw msg = new ();
        msg.len = (byte)data.Length;
        msg.data = data;
        if(msg.data.Length < MAX_RW_LENGTH)
            msg.data = Enumerable.Concat(msg.data, new byte[MAX_RW_LENGTH - msg.data.Length]).ToArray();

        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.WRITE_RAW, 
            SerializeStruct(msg), 1, NextPacketID(), respond);
    }
    public HResponse WriteBuffer(ulong deviceid, byte interfaceid, byte index, ushort offset, byte[] data, bool respond)
    {
        Assert(data.Length <= MAX_RW_LENGTH);

        MSGWriteBuffer msg = new ();
        msg.buffer_index = index;
        msg.len = (ushort)data.Length;
        msg.offset = offset;
        msg.data = data;

        if(msg.data.Length < MAX_RW_LENGTH)
            msg.data = Enumerable.Concat(msg.data, new byte[MAX_RW_LENGTH - msg.data.Length]).ToArray();

        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.WRITE_BUFFER, 
            SerializeStruct(msg), 1, NextPacketID(), respond);
    }
    public HResponse ReadBuffer(ulong deviceid, byte interfaceid, byte index, ushort offset, ushort len)
    {
        Assert(len <= MAX_RW_LENGTH);

        MSGReadBuffer msg = new();
        msg.buffer_index = index;
        msg.len = len;
        msg.offset = offset;

        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.READ_BUFFER, 
            SerializeStruct(msg), 1, NextPacketID(), true);
    }

    public HResponse CreateInterface(ulong deviceid, string type_name, string assigned_name, byte[] settings, bool enable)
    {
        Assert(settings.Length <= MAX_DATA_LENGTH);

        MSGCreateInterface msg = new();

        msg.type_name = type_name;
        msg.settings = settings;
        msg.settingslen = (byte)settings.Length;
        msg.enable = enable;
        msg.assigned_name = assigned_name;

        var ser = SerializeStruct(msg);

        var dsmsg = DeserializeStruct<MSGCreateInterface>(ser);

        var ser2 = SerializeStruct(dsmsg);

        var ser3 = SerializeStruct(dsmsg);

        var ser4 = new byte[ser3.Length];

        for(int i = 0; i < ser4.Length; i++)
        {
            ser4[i] = (byte)(ser[i] - ser2[i] + ser3[i]);
        }

        var dsmsg2 = DeserializeStruct<MSGCreateInterface>(ser2);

        Console.WriteLine(dsmsg2.assigned_name);

        var dsmsg4 = DeserializeStruct<MSGCreateInterface>(ser2);

        Console.WriteLine(dsmsg4.assigned_name);

        CorePacket pack= new();
        pack.data = ser;

        pack.type = PACKET_TYPE.ANNOUNCE;

        var serp = SerializeStruct(pack);

        var dpack = DeserializeStruct<CorePacket>(serp);

        Console.WriteLine(dpack.type);

        dsmsg = DeserializeStruct<MSGCreateInterface>(pack.data);

        Console.WriteLine(dsmsg.type_name);

        return SendInterfacePacket(deviceid, 0, INTERFACE_MESSAGE_TYPE.CREATE_INTERFACE, ser, true);
    }

    public HResponse GetInterfaceInfoByIndex(ulong deviceid, byte index)
    {
        return SendInterfacePacket(deviceid, index, INTERFACE_MESSAGE_TYPE.GET_INTERFACE_INFO_BY_INDEX, null, true);
    }
    public HResponse GetInterfaceInfoByID(ulong deviceid, byte interfaceid)
    {
        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.GET_INTERFACE_INFO, null, true);
    }

    public HResponse GetNInterfaces(ulong deviceid)
    {
        return SendInterfacePacket(deviceid, 0, INTERFACE_MESSAGE_TYPE.GET_N_OF_INTERFACES, null, true);
    }

    public HResponse GetNBuffers(ulong deviceid, byte interfaceid)
    {
        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.GET_N_BUFFERS, null, true);
    }
    public HResponse GetBufferSize(ulong deviceid, byte interfaceid, ushort buffer_index)
    {
        MSGGetBufferInfo msg = new();
        msg.buffer_index = buffer_index;
        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.GET_BUFFER_SIZE, SerializeStruct(msg), true);
    }
    public HResponse EnableInterface(ulong deviceid, byte interfaceid)
    {
        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.ENABLE_INTERFACE, null, true);
    }
    public HResponse DisableInterface(ulong deviceid, byte interfaceid)
    {
        return SendInterfacePacket(deviceid, interfaceid, INTERFACE_MESSAGE_TYPE.DISABLE_INTERFACE, null, true);
    }
    public HResponse GetManifest(ulong deviceid, string type_name, byte[] settings)
    {
        Assert(settings.Length <= MAX_DATA_LENGTH);
        MSGGetManifest msg;
        msg.type_name = type_name;
        msg.settings = settings;
        msg.settingslen = (byte)settings.Length;
        return SendInterfacePacket(deviceid, 0, INTERFACE_MESSAGE_TYPE.DISABLE_INTERFACE, null, true);
    }
    public HResponse GetUniqueID(ulong deviceid)
    {
        return SendCorePacket(deviceid, CORE_MESSAGE_TYPE.GET_UNIQUE_ID, new byte[0]);
    }

    void AddInterface(Interface inter, ulong deviceid, string type_name, string custom_name)
    {
        CreatedInterface(deviceid, inter.ID, type_name, custom_name, inter.Name, inter.SettingsBytes, inter.Enabled);
    }
    public HResponse RestartDevice(ulong deviceid)
    {
        var res = SendCorePacket(deviceid, CORE_MESSAGE_TYPE.RESTART, new byte[0]);
        //if(this.IsServerSide())
            DropDevice(deviceid);
        //else
            //RpcId(SERVER_ID, nameof(DropDevice), deviceid);
        return res;
    }

    
    void QueueCreateInterface(int senderid, ulong deviceid, string type_name, string custom_name, byte[] settings, bool enable)
    {   
        //Assert(this.IsServerSide());
        Task<Interface> task = ConfigureInterfaceInternal(deviceid, type_name, custom_name, settings, enable);
        Action f = null;
        f = () =>
        {
            if(task.IsCompleted)
            {
                if(task.IsFaulted)
                {
                    Console.WriteLine($"Failed to create interface ${type_name} on ${deviceid} (requested by {senderid})");
                    Assert(false);
                    // if(senderid != SERVER_ID)
                    //     RpcId(senderid, nameof(FailedToCreateInterface), deviceid, type_name, custom_name, task.Exception.Message);
                }
                else
                {
                    Interface inter = task.Result;
                    AddInterface(inter, deviceid, type_name, custom_name);
                }
            }
            Defer(f);
        };
        Defer(f);
    }


    
    void CreatedInterface(ulong deviceid, byte id, string type_name, string custom_name, string node_name, byte[] settings, bool enabled)
    {
        var dev = DevicesByID[deviceid];
        if(!dev.Interfaces.Exists(it => it.Name == node_name))
        {
            var _inter = this.InterfaceGenerators[type_name]();
            _inter.Name = node_name;
            _inter.SettingsBytes = settings;
            _inter.ID = id;
            _inter.DeviceID = deviceid;
            dev.Interfaces.Add(_inter);
        }
        Interface inter = dev.Interfaces.Find(it => it.Name == node_name);

        // make sure that the important bits are correct. This should not be necessary, but I am too tired to make sure.
        inter.DC = this;
        inter.DeviceID = deviceid;
        inter.ID = id;
        inter.CustomName = custom_name;
        inter.Name = node_name;

        //if(this.IsClientSide())
        //    inter.InitializeLocal(custom_name, deviceid, id, settings, enabled);

        Assert(!Interfaces.Exists(it => it == inter));
        Interfaces.Add(inter);

        OnInterfaceNewCall(inter);
    }
    
    void FailedToCreateInterface(ulong deviceid, string type_name, string custom_name, string reason)
    {
        var dev = DevicesByID[deviceid];
        OnInterfaceFailedCreate(deviceid, type_name, custom_name, reason);
    }

    async Task<Interface> ConfigureInterfaceInternal(ulong deviceid, string type_name, string custom_name, byte[] settings, bool enable)
    {
        var dev = DevicesByID[deviceid];
        var inter = InterfaceGenerators[type_name]();
        inter.Name = custom_name;
        inter.DeviceID = deviceid;
        inter.DC = this;

        dev.Interfaces.Add(inter);

        await inter.Initialize(custom_name, deviceid, settings, enable);
        return inter;
    }

    public async Task<Interface> ConfigureInterface(ulong deviceid, string type_name, string custom_name, byte[] settings, bool enable)
    {
        if(true)//if(this.IsServerSide())
        {
            Interface inter = await ConfigureInterfaceInternal(deviceid, type_name, custom_name, settings, enable);
            AddInterface(inter, deviceid, type_name, custom_name);
            return inter;
        }
    }
    void HandleCoreResponse(Device device, byte[] packet_raw, CoreResponsePacket packet)
    {
        if(packet.request_id != 0)
            SetResponseHandleCompleted(packet.request_id, PACKET_TYPE.CORE_RESPONSE, packet_raw);
            
    }
    void HandleInterfaceResponse(Device device, byte[] packet_raw, InterfaceResponsePacket packet)
    {
        if(packet.request_id != 0)
            SetResponseHandleCompleted(packet.request_id, PACKET_TYPE.CORE_RESPONSE, packet_raw);

    }
    void HandlePacket(Device device, PACKET_TYPE type, byte[] data)
    {
        if(type == PACKET_TYPE.INTERFACE_RESPONSE)
        {
            HandleInterfaceResponse(device, data, DeserializeStruct<InterfaceResponsePacket>(data));
            return;
        }
        else if(type == PACKET_TYPE.CORE_RESPONSE)
        {
            HandleCoreResponse(device, data, DeserializeStruct<CoreResponsePacket>(data));
            return;
        }
        Assert(false);
    }


    
    void DropDevice(ulong deviceid)
    {
        //Assert(this.IsServerSide());
        DeviceServer.DropDevice(DeviceServer.GetEndpoint(deviceid));
    }

    
    public void DeviceDisconnected(ulong deviceid, DEVICE_DISCONNECT_REASON reason)
    {
        Console.WriteLine($"Disconnecting device {deviceid}; Reason: {reason}");
        if(DevicesByID.ContainsKey(deviceid))
        {
            var dev = DevicesByID[deviceid];
            DevicesByID.Remove(deviceid);
            Devices.Remove(dev);
            OnDeviceDisconnectedCall(dev, reason);
            DestroyNode(dev);
        }
        else
            Console.WriteLine($"Device {deviceid} not found on local machine");
    }

    
    void RemoteSpawnDevice(string nodename, string customname, int configid, ulong id, string notes)
    {
        //Assert(this.IsClientSide());
        var dev = new Device(customname, configid, id, notes);
        dev.Name = nodename;
        Devices.Add(dev);
        DevicesByID.Add(dev.DeviceID, dev);
        OnDeviceNewCall(dev);

        //AddChild(dev);
    }
    void OnDeviceNew(DeviceEndpoint endpoint)
    {
        //Assert(this.IsServerSide());
        var dev = new Device($"Device {Devices.Count}", -1, endpoint.UniqueID, "no notes");
        dev.Name = $"device #{Devices.Count} ({endpoint.UniqueID})";
        Devices.Add(dev);
        DevicesByID.Add(dev.DeviceID, dev);
        OnDeviceNewCall(dev);

        //Rpc(nameof(RemoteSpawnDevice), dev.Name, dev.CustomName, -1, dev.DeviceID, dev.Note);

        //AddChild(dev);

        GetNInterfaces(dev.DeviceID).OnCompleted(r => 
        {
            if(r.IsTimedOut)
            {
                DropDevice(dev.DeviceID);
                return;
            }

            var resp = r.AsInterfaceResponse;
            byte n_interfaces = resp.data[0];

            if(n_interfaces > 0)
            {
                Console.WriteLine("Device has interfaces on connection. Restarting it.");
                RestartDevice(dev.DeviceID);
            }
            else
            {
                Console.WriteLine($"Device {endpoint.UniqueID} seems brand-new, setting Ready = true");
                dev.Ready = true;
                OnDeviceReadyCall(dev);
            }
            
        });

    }
    void OnDeviceDisconnected(DeviceEndpoint endpoint, DEVICE_DISCONNECT_REASON reason)
    {
        DeviceDisconnected(endpoint.UniqueID, reason);
        //Rpc(nameof(DeviceDisconnected), endpoint.UniqueID, reason);
    }


    public void StartServer(string server_name, byte[] ip, ushort port)
    {
        //Assert(this.CustomMultiplayer == Globals.ServerMAPI);
        this.DeviceServer = new DeviceServer(server_name, ip, port);
        DeviceServer.StartServer();
        DeviceServer.OnDeviceNew += OnDeviceNew;
        DeviceServer.OnDeviceDisconnected += OnDeviceDisconnected;
    }
    public void StopServer()
    {
        DeviceServer.StopServer();
        this.DeviceServer = null;
    }
    public bool IsServerRunning()
    {
        //Assert(this.IsServerSide());
        return DeviceServer?.IsRunning() ?? false;
    }

    DateTime _lastResponsePrune = DateTime.UtcNow;

    public readonly Dictionary<string, Func<Interface>> InterfaceGenerators =  new ()
    {
        {nameof(WS2811), () => new WS2811()},
        {nameof(SK6812RGBW), () => new SK6812RGBW()},
        {nameof(OnePinIO), () => new OnePinIO()},
    };
    // public readonly Dictionary<string, Func<DeviceController, string, ulong[], byte[], byte[], ProgramBase>> ProgramGenerators = new ()
    // {
    //     {nameof(LEDStripProgram), (dc, a0, a1, a2, a3) => new LEDStripProgram(dc, a0, a1, a2, a3)},
    // };

    bool tb = false;
    bool progcreated = false;
    Task<Interface> itask;
    Task<Interface> ptask;
    float dd = 0;
    float colstate = 0;
    int indx = 0;
    int pindx = 0;
    public void Tick(float delta)
    {
        foreach(var e in DeviceServer.GetEndpoints())
        {
            if(!DevicesByID.ContainsKey(e.UniqueID))
                continue;
            (PACKET_TYPE type, byte[] data) output;
            while(e.ReceiveQueue.TryDequeue(out output))
            {
                if(!DevicesByID.ContainsKey(e.UniqueID))
                {
                    Console.WriteLine($"Received a packet (type: {output.type}) from a non-existent device ({e.UniqueID}). This is normal if the device was just restarted.");
                }
                else
                    HandlePacket(DevicesByID[e.UniqueID], output.type, output.data);
            }
        }
        if((DateTime.UtcNow - _lastResponsePrune).TotalMilliseconds > RESPONSE_TIMEOUT && !RESPONSE_TIMEOUTS_DISABLED)
        {
            List<HResponse> to_remove = new List<HResponse>(_responses.Count);
            foreach(var hr in _responses)
            {
                if(hr.Timeout == 0 || hr.DisableTimeout)
                    continue;
                if((DateTime.UtcNow - hr.SentTime).TotalMilliseconds > RESPONSE_TIMEOUT)
                {
                    to_remove.Add(hr);
                }
            }
            foreach(var hr in to_remove)
            {
                RemoveResponseHandle(hr, true);
            }
            _lastResponsePrune = DateTime.UtcNow;
        }
        foreach(var it in Interfaces)
        {
            it.Tick(delta);
        }
        // if(this.IsServerSide())
        // {
        //     if(Devices.Count > 0)
        //     {
        //         if(!tb)
        //         {
        //             {
        //                 WS2811.WS2811_Settings settings = new WS2811.WS2811_Settings();
        //                 settings.enable_buffering = true;
        //                 settings.format = WS2811.FORMAT.BRG_8;
        //                 settings.invert_pin = false;
        //                 settings.n_leds = 50;
        //                 settings.slow = false;
        //                 settings.pin = 16;
        //                 itask = ConfigureInterface(Devices[0].DeviceID, nameof(WS2811), "test", SerializeStruct(settings), true);
        //             }
        //             {
        //                 OnePinIO.OnePinIO_Settings settings = new OnePinIO.OnePinIO_Settings();
        //                 settings.default_value = 0;
        //                 settings.direction = OnePinIO.DIRECTION.OUT;
        //                 settings.pull = OnePinIO.PULL.NONE;
        //                 settings.invert_pin = 0;
        //                 settings.delay_us = 0;
        //                 settings.pin = 18;
        //                 settings.write_mode = OnePinIO.WRITE_MODE.TRUE_FALSE;
        //                 ptask = ConfigureInterface(Devices[0].DeviceID, nameof(OnePinIO), "psupower", SerializeStruct(settings), true);
        //             }
        //             tb = true;
        //         }
        //         // else if(itask.IsCompleted)
        //         // {
        //         //     var leds = (WS2811)itask.Result;
        //         //     indx++;
        //         //     if(pindx == indx)
        //         //     {
        //         //         indx++;
        //         //         leds.SetColor(new Color(0,0,0));
        //         //     }
        //         //     else
        //         //     {

        //         //         var cols = new Color[]
        //         //         {
        //         //             new Color(255, 0, 0),
        //         //             new Color(0, 255, 0),
        //         //             new Color(0, 0, 255),
        //         //         };
        //         //         leds.SetColor(new Color(0,0,0), (ushort)pindx, (ushort)(pindx + 1));
        //         //         for(int i = 0; i < cols.Length; i++)
        //         //         {
        //         //             int nindx = (indx + i) % leds.N_LEDS;
        //         //             leds.SetColor(cols[i], (ushort)nindx, (ushort)(nindx+1));
        //         //             nindx = (indx + i + 25) % leds.N_LEDS;
        //         //             leds.SetColor(cols[i], (ushort)nindx, (ushort)(nindx+1));
        //         //         }

        //         //         pindx = indx;
        //         //         indx++;
        //         //         indx %= leds.N_LEDS;
        //         //     }

        //         // }
        //         else if(!progcreated)
        //         {
        //             if(itask.IsCompleted && ptask.IsCompleted)
        //             {
        //                 var leds = (WS2811)itask.Result;
        //                 var power = (OnePinIO)ptask.Result;

        //                 LEDStripProgram.ProgramState state = new LEDStripProgram.ProgramState();
        //                 state.Mode = LEDStripProgram.MODE.OFF;
        //                 state.control_power = true;
        //                 CreateProgram("LEDStripControl", nameof(LEDStripProgram), new ulong[] {leds.DeviceID, power.DeviceID}, new byte[]{leds.ID, power.ID}, SerializeStruct(state));
        //                 progcreated = true;

        //                 // if(pindx == indx)
        //                 // {
        //                 //     indx++;
        //                 //     leds.SetColor(new Color(0,0,0));
        //                 // }
        //                 // else
        //                 // {

        //                 //     var cols = new Color[]
        //                 //     {
        //                 //         new Color(255, 0, 0),
        //                 //         new Color(0, 255, 0),
        //                 //         new Color(0, 0, 255),
        //                 //     };
        //                 //     leds.SetColor(new Color(0,0,0), (ushort)pindx, (ushort)(pindx + 1));
        //                 //     for(int i = 0; i < cols.Length; i++)
        //                 //     {
        //                 //         int nindx = (indx + i) % leds.N_LEDS;
        //                 //         leds.SetColor(cols[i], (ushort)nindx, (ushort)(nindx+1));
        //                 //         nindx = (indx + i + 25) % leds.N_LEDS;
        //                 //         leds.SetColor(cols[i], (ushort)nindx, (ushort)(nindx+1));
        //                 //     }

        //                 //     pindx = indx;
        //                 //     indx++;
        //                 //     indx %= leds.N_LEDS;
        //                 // }
        //             }
        //         }
        //         else if(Programs.Find(it => it.Name == "LEDStripControl") != null)
        //         {
        //             LEDStripProgram prog =  (LEDStripProgram)Programs.Find(it => it.Name == "LEDStripControl");
        //             if(indx % 60 == 0)
        //                 prog.SetColor(new Color(0,255,255));
        //             indx++;
        //             if(pindx == indx)
        //             {
        //                 indx++;
        //                 prog.SetColor(new Color(0,0,0));
        //             }
        //             else
        //             {

        //                 var cols = new Color[]
        //                 {
        //                     new Color(255, 0, 0),
        //                     new Color(0, 255, 0),
        //                     new Color(0, 0, 255),
        //                 };
        //                 prog.SetColor(new Color(0,0,0), (ushort)pindx, (ushort)(pindx + 1));
        //                 for(int i = 0; i < cols.Length; i++)
        //                 {
        //                     int nindx = (indx + i) % prog.N_LEDS;
        //                     prog.SetColor(cols[i], (ushort)nindx, (ushort)(nindx+1));
        //                     nindx = (indx + i + 25) % prog.N_LEDS;
        //                     prog.SetColor(cols[i], (ushort)nindx, (ushort)(nindx+1));
        //                 }

        //                 pindx = indx;
        //                 indx++;
        //                 indx %= prog.N_LEDS;
        //             }
        //         }
        //     }
        // }
    }
    public DeviceController()
    {
        // var crp = new CoreResponsePacket();
        // crp..data_size = 8;
        // crp.request_id = 1;
        // crp.has_data = true;
        // crp.resp = CORE_MESSAGE_RESPONSE.OK;
        // crp.packettype = PACKET_TYPE.CORE_RESPONSE;

        // byte[] dt = SerializeStruct(crp);
        // var ncrp = DeserializeStruct<CoreResponsePacket>(dt);
        // Console.WriteLine(crp.data_size);

        _lastResponsePrune = DateTime.UtcNow;
    }
}
using System.IO;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Xml;
using static Packets;
using static Utils;

public unsafe class DeviceServer
{
    const int INCOMING_QUEUE_MAX_LEN = 2 << 12;
    const int OUTGOING_QUEUE_MAX_LEN = 2 << 12;
    const int BYTES_TO_PARITY_CHECK = 8;
    const int LIGHT_HOUSE_INTERVAL_MS = 1000;
    const int DEVICE_RECONNECT_TIMEOUT_MS = 500;
    public enum DEVICE_DISCONNECT_REASON
    {
        ERROR=0,
        TIMEOUT,
        DEVICE_FAILURE,
        REMOVED,
        DISCONNECTED,
        SERVER_END
    }
    public class DeviceEndpoint : ISelectPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public byte[] ip {get; set;} = new byte[0];
        public int port {get; set;}
        bool Initialized {get; set;}
        public ulong UniqueID {get; set;}
        public byte[] UniqueBeaconID {get; set;} = new byte[0];
        public byte[] LastUniqueBeaconID {get; set;} = new byte[0];
        public byte[] MacAddress {get; set;} = new byte[0];
        public ulong Uptime {get; set;}
        public DateTime LastUpdate {get; set;}
        public AnnouncePacket LastAnnounce {get; set;}
        public ConcurrentQueue<AnnouncePacket> AnnounceLog = new ();
        public event Action OnPacketQueued;// () => {};
        ConcurrentQueue<byte[]> SendQueue = new();
        public ConcurrentQueue<(PACKET_TYPE type, byte[] data)> ReceiveQueue = new();

        public bool TryDequeueSendQueue(out byte[] data)
        {
            return SendQueue.TryDequeue(out data);
        }
        public void QueueSendRaw(byte[] data)
        {
            Assert<Exception>(SendQueue.Count < OUTGOING_QUEUE_MAX_LEN, $"Max outgoing queue len exceeded {OUTGOING_QUEUE_MAX_LEN}");
            SendQueue.Enqueue(data);
            OnPacketQueued();
        }

        public void ClearQueues()
        {
            SendQueue.Clear();
            ReceiveQueue.Clear();
        }

        
        public void SetFromAnnouncement(AnnouncePacket packet)
        {
            if(!ip.SequenceEqual(packet.ip_address))
                ip = packet.ip_address;
            port = packet.port;
            Initialized = true;
            UniqueID = packet.unique_id;
            if(!UniqueBeaconID.SequenceEqual(packet.unique_beacon_id))
                UniqueBeaconID = packet.unique_beacon_id;
            if(!LastUniqueBeaconID.SequenceEqual(packet.last_unique_beacon_id))
                LastUniqueBeaconID = packet.last_unique_beacon_id;
            Uptime = packet.uptime;
            LastUpdate = DateTime.UtcNow;
            if(!MacAddress.SequenceEqual(packet.mac_address))
                MacAddress = packet.mac_address;
            LastAnnounce = packet;
            AnnounceLog.Enqueue(packet);
            if(AnnounceLog.Count > 32)
                AnnounceLog.TryDequeue(out _);
        }
        public DeviceEndpoint(AnnouncePacket packet)
        {
            SetFromAnnouncement(packet);
        }
    }

    object _endPointLock = new object();
    ManualResetEvent _shutdownEvent = new ManualResetEvent(false);
    ManualResetEvent _startupEvent = new ManualResetEvent(false);
    List<DeviceEndpoint> _endpoints = new ();
    Dictionary<ulong, DeviceEndpoint> _endpointsByID = new ();
    Dictionary<ulong, DateTime> _deviceTimeouts = new ();

    byte[] ip_address;
    ushort device_port;
    ushort main_port = 2138;
    ushort announce_port;
    string server_name;

    bool[] ParityLookup;

    bool _running = false;

    Thread _lightHouseThread;
    Thread _announcementReceiveThread;
    Thread _receiveThread;
    List<(DeviceEndpoint, Thread)> _deviceThreads = new ();

    event Action<DeviceEndpoint> OnDeviceRemovedInternal = (o) => {};
    public event Action<DeviceEndpoint> OnDeviceNew = (o) => {}; 
    public event Action<DeviceEndpoint, DEVICE_DISCONNECT_REASON> OnDeviceDisconnected = (o, oo) => {};
    public event Action<DeviceEndpoint> OnDeviceUpdate = (o) => {};
    public event Action<DeviceEndpoint, AnnouncePacket, bool> OnDeviceAnnounce = (o, oo, ooo) => {}; // endpoint, announce, is_new_device
    public event Action<DeviceEndpoint, PACKET_TYPE?, byte[]> OnDevicePacketSent = (o, oo, ooo) => {};
    public event Action<DeviceEndpoint> OnDevicePacketReceived = (o) => {};

    public List<DeviceEndpoint> GetEndpoints()
    {
        lock(_endPointLock)
        {
            return new (_endpoints);
        }
    }
    public DeviceEndpoint GetEndpoint(ulong id)
    {
        lock(_endPointLock)
        {
            Assert(_endpointsByID.ContainsKey(id));
            return _endpointsByID[id];
        }
    }
    public void SendRaw(DeviceEndpoint device, byte[] data)
    {
        device.QueueSendRaw(data);
    }
    public void SendPacket(DeviceEndpoint device, PACKET_TYPE type, byte[] data)
    {
        byte[] dt = (byte[])data.Clone();
        PackPacket(dt);
        SendRaw(device, dt);
    }
    void RemoveDevice(DeviceEndpoint endpoint)
    {
        endpoint.ClearQueues();
        OnDeviceRemovedInternal(endpoint);

        var threads = _deviceThreads.FindAll(v => v.Item1 == endpoint);

        threads.ForEach(v => _deviceThreads.Remove(v));

        threads.ForEach(v => Assert(v.Item2.Join(100)));

        lock(_deviceTimeouts)
        {
            _deviceTimeouts.Add(endpoint.UniqueID, DateTime.UtcNow);
        }
        lock(_endPointLock)
        {
            _endpoints.Remove(endpoint);
            _endpointsByID.Remove(endpoint.UniqueID);
        }
    }
    public void DropDevice(DeviceEndpoint endpoint)
    {
        endpoint.ClearQueues();

        OnDeviceDisconnected(endpoint, DEVICE_DISCONNECT_REASON.REMOVED);

        RemoveDevice(endpoint);
    }


    bool ComputeParity(byte[] data)
    {
        int sum = 0;
        foreach(byte b in data)
        {
            sum += ParityLookup[b] ? 1 : 0;
        }
        return (sum & 0b1) == 0;
    }

    void PackPacket(byte[] data)
    {
        Assert(data.Length > 4);
        bool parity = ComputeParity(data.ToList().GetRange(2, Math.Min(BYTES_TO_PARITY_CHECK, data.Length-2)).ToArray());
        data[0] = (byte)((data[0] << 4) | 0b1010 | (parity ? 1 : 0));
    }
    PACKET_TYPE UnPackPacket(byte[] data)
    {
        Assert<Exception>(data.Length > 4);
        bool parity = ComputeParity(data.ToList().GetRange(2, Math.Min(BYTES_TO_PARITY_CHECK, data.Length-2)).ToArray());
        Assert<Exception>(((data[0] & 0b00000001) == 1) == parity, "Broken parity!");
        Assert<Exception>((data[0] & 0b00001110) == 0b00001010, "Invalid embedded bit pattern");
        data[0] = (byte)(data[0] >> 4);
        return Enum.IsDefined(typeof(PACKET_TYPE), data[0]) ? (PACKET_TYPE)data[0] : PACKET_TYPE.ERROR;
    }

    void LightHouseSendThread()
    {
        UdpClient client = new UdpClient();
        client.EnableBroadcast = true;
        //client.Connect(IPAddress.Broadcast, device_port);
        //client.Connect(new IPEndPoint(IPAddress.Broadcast, device_port));

        Thread.Sleep(10);

        _startupEvent.Set();

        
        while(true)
        {
            Assert(server_name.Length <= 15);
            BeaconPacket bp = new()
            {
                type = PACKET_TYPE.BEACON,
                mark = PACKET_UNIQUE_MARK,
                target_ip = ip_address,
                target_port = main_port,
                announce_target_port = announce_port,
                server_name = server_name,
                server_time = DateTime.UtcNow.Ticks,
                ticks_per_second = TimeSpan.TicksPerSecond,
                unique_beacon_id = new byte[8],
                _unused = 666,
            };
            UniqueId uid = new UniqueId();
            char[] cha = new char[uid.CharArrayLength];
            uid.ToCharArray(cha, 0);
            for(int i = 0; i < 8; i++)
                bp.unique_beacon_id[i] = (byte)cha[i];

            var dt = SerializeStruct(bp);
            PackPacket(dt);
            //var ep = new IPEndPoint(IPAddress.Broadcast, device_port);
            var ep = new IPEndPoint(new IPAddress([192, 168, 0, 255]), device_port);
            client.Send(dt, dt.Length, ep);
            //client.Send(dt, dt.Length);
            //client.Send(dt, dt.Length, "192.168.0.11", device_port);

            //Console.WriteLine($"Sending beacon on {ep}");

            if(_shutdownEvent.WaitOne(LIGHT_HOUSE_INTERVAL_MS))
            {
                Console.WriteLine("Shutting down LightHouseThread");
                client.Close();
                return;
            }
        }
    }
    void UpdateDevice(DeviceEndpoint device, AnnouncePacket packet) // it is assummed that _endPointLock is already locked
    {
        lock(device)
        {
            device.SetFromAnnouncement(packet);
        }

        Defer(() => OnDeviceUpdate(device));
    }
    DeviceEndpoint CreateDevice(AnnouncePacket packet) // it is assummed that _endPointLock is already locked
    {
        DeviceEndpoint device = new DeviceEndpoint(packet);

        var st = new Thread(() => SendThread(device));
        _deviceThreads.Add((device, st));
        st.Start();

        _endpointsByID.Add(device.UniqueID, device);
        _endpoints.Add(device);

        Defer(() => OnDeviceNew(device));

        return device;
    }
    void AnnounceReceiveThread()
    {
        Console.WriteLine("Starting AnnounceReceiveThread");
        UdpClient client = new UdpClient(0);
        announce_port = (ushort)((IPEndPoint)client.Client.LocalEndPoint).Port;
        Assert(announce_port != 0);
        var decodeannouncepacket = (IPEndPoint remote, byte[] data) =>
        {
            if(data.Length < Marshal.SizeOf<AnnouncePacket>())
            {
                Console.WriteLine($"ANNOUNCE: Packet from {remote} is too small to be an AnnouncePacket");
                return;
            }

            try
            {
                UnPackPacket(data);
            }
            catch(WebException ex)
            {
                Console.WriteLine($"ANNOUNCE: Packet from {remote} cannot be unpacked: {ex.Message}");
                return;
            }

            if(!Enum.IsDefined(typeof(PACKET_TYPE), data[0]))
            {
                Console.WriteLine($"ANNOUNCE packet from {remote} does not have a PACKET_TYPE (value: {data[0]})");
                return;
            }
            PACKET_TYPE type = (PACKET_TYPE)data[0];

            if(type != PACKET_TYPE.ANNOUNCE)
            {
                Console.WriteLine($"ANNOUNCE: Packet form {remote} is not of type ANNOUNCE (type: {type})");
                return;
            }

            AnnouncePacket packet = DeserializeStruct<AnnouncePacket>(data.ToList().GetRange(0, Marshal.SizeOf<AnnouncePacket>()).ToArray());

            if(packet.mark != PACKET_UNIQUE_MARK)
            {
                Console.WriteLine($"ANNOUNCE: Packet from {remote} has an invalid mark packet.mark ({packet.mark}) != PACKET_UNIQUE_MARK ({PACKET_UNIQUE_MARK})");
                return;
            }
            lock(_deviceTimeouts)
            {
                if(_deviceTimeouts.ContainsKey(packet.unique_id))
                {
                    var tm = (DateTime.UtcNow - _deviceTimeouts[packet.unique_id]).TotalMilliseconds;
                    if(tm > DEVICE_RECONNECT_TIMEOUT_MS)
                    {
                        Console.WriteLine($"Device {packet.unique_id} was disconnected, but the timeout has passed. Proceeding.");
                        _deviceTimeouts.Remove(packet.unique_id);
                    }
                    else
                    {
                        Console.WriteLine($"Device {packet.unique_id} was disconnected and the timeout hasn't passed yet ({DEVICE_RECONNECT_TIMEOUT_MS-tm}ms remaining)");
                        return;
                    }
                }
            }
            lock(_endPointLock)
            {
                if(!_endpointsByID.ContainsKey(packet.unique_id))
                {
                    var dev = CreateDevice(packet);
                    Defer(() => OnDeviceAnnounce(dev, packet, true));
                }
                else
                {
                    UpdateDevice(_endpointsByID[packet.unique_id], packet);
                    Defer(() => OnDeviceAnnounce(_endpointsByID[packet.unique_id], packet, false));
                }
            }
        };
        AutoResetEvent incoming_packet_event = new AutoResetEvent(false);
        Action<IAsyncResult> callback = null;
        ConcurrentQueue<(IPEndPoint remote, byte[] data)> incoming_queue = new ();
        callback = (IAsyncResult result) => 
        {
            IPEndPoint remote = new IPEndPoint(0,0);
            byte[] data = client.EndReceive(result, ref remote);

            incoming_queue.Enqueue((remote, data));
            incoming_packet_event.Set();

            client.BeginReceive(new AsyncCallback(callback), null);
        };
        _startupEvent.Set();
        client.BeginReceive(new AsyncCallback(callback), null);


        while(true)
        {
            var handles = new WaitHandle[]{_shutdownEvent, incoming_packet_event};
            int hid = EventWaitHandle.WaitAny(handles);
            if(handles[hid] == _shutdownEvent)
                break;
            (IPEndPoint remote, byte[] data) rd;
            while(incoming_queue.TryDequeue(out rd))
            {
                decodeannouncepacket(rd.remote, rd.data);
            }
        }

        Console.WriteLine("AnnounceReceiveThread is running");
        _shutdownEvent.WaitOne();
        Console.WriteLine("AnnounceReceiveThread is shutting down");
        client.Close();
        client.Dispose();
    }
    void ReceiveThread()
    {
        bool deleted = false;
        AutoResetEvent ev = new AutoResetEvent(false);
        UdpClient client = new UdpClient(new IPEndPoint(IPAddress.Any, main_port));

        Action<IAsyncResult> callback = null;
        callback = (IAsyncResult result) => 
        {
            PACKET_TYPE type = PACKET_TYPE.ERROR;
            IPEndPoint remote = new IPEndPoint(0,0);
            var buf = client.EndReceive(result, ref remote);
            DeviceEndpoint endpoint = _endpoints.Find(dev => dev.ip.SequenceEqual(remote.Address.GetAddressBytes()));
            if(endpoint == null)
            {
                //Console.WriteLine($"Received packet from unknown device {remote}. Discarding.");
                return;
            }
            //try
            //{
                type = UnPackPacket(buf);
            // }
            // catch(WebException ex)
            // {
            //     Console.WriteLine($"RECEIVE({endpoint.ip}): Failed to unpack packet: {ex.Message}");
            // }
            if(type != PACKET_TYPE.ERROR)
            {
                //Console.WriteLine($"RECEIVE({endpoint.ip}): Received packet of type {type} and size {buf.Length}");
                Assert<Exception>(endpoint.ReceiveQueue.Count < INCOMING_QUEUE_MAX_LEN, $"Max incoming queue len exceeded {INCOMING_QUEUE_MAX_LEN}");
                endpoint.ReceiveQueue.Enqueue((type, buf));
                Defer(() => OnDevicePacketReceived(endpoint));
            }
            else
            {
                Console.WriteLine($"RECEIVE({endpoint.ip}): Packet type is error");
            }
            ev.Set();
            client.BeginReceive(new AsyncCallback(callback), null);
        };

        _startupEvent.Set();

        client.BeginReceive(new AsyncCallback(callback), null);


        while(true)
        {
            ev.WaitOne();
            if(deleted)
            {
                Console.WriteLine("Shutting down ReceiveThread");
                break;
            }
        }
        _shutdownEvent.WaitOne();
        client.Close();
        client.Dispose();
    }
    void SendThread(DeviceEndpoint endpoint)
    {
        bool deleted = false;
        UdpClient client = new UdpClient();
        AutoResetEvent ev = new AutoResetEvent(false);
        endpoint.OnPacketQueued += () => ev.Set();

        Action<DeviceEndpoint> act = null;
        act = new Action<DeviceEndpoint>((dev) => 
        {
            if(dev == endpoint)
            {
                deleted = true;
                OnDeviceRemovedInternal -= act;
                ev.Set();
            }
        });

        OnDeviceRemovedInternal += act;
        try
        {
            do
            {
                if(deleted)
                {
                    Console.WriteLine("Shutting down ReceiveThread for device ", endpoint.ip);
                    client.Close();
                    client.Dispose();
                    return;
                }
                byte[] data;
                while(endpoint.TryDequeueSendQueue(out data))
                {
                    var ep = new IPEndPoint(new IPAddress(endpoint.ip), endpoint.port);
                    //Console.WriteLine($"Sending data to {ep}");
                    client.Send(data, data.Length, ep);                
                    OnDevicePacketSent(endpoint, Enum.IsDefined(typeof(PACKET_TYPE), data[0]) ? (PACKET_TYPE)data[0] : PACKET_TYPE.ERROR, data);
                }
            } while(ev.WaitOne());
        }
        catch(Exception ex)
        {
            Console.WriteLine(ex.Message);
            throw ex;
        }
        Assert(false);
    }

    public bool IsRunning()
    {
        return _running;
    }

    public void StartServer()
    {
        Console.WriteLine("Starting DeviceServer");

        _startupEvent = new ManualResetEvent(false);
        _shutdownEvent = new ManualResetEvent(false);
        
        _announcementReceiveThread = new System.Threading.Thread(AnnounceReceiveThread);
        _announcementReceiveThread.Start();
        Assert<ThreadStartException>(_startupEvent.WaitOne(250), "Timed out while starting announcement thread");
        _startupEvent.Reset();

        _lightHouseThread = new System.Threading.Thread(LightHouseSendThread);
        _lightHouseThread.Start();
        Assert<ThreadStartException>(_startupEvent.WaitOne(250), "Timed out while starting lighthouse thread");
        _startupEvent.Reset();

        _receiveThread = new Thread(ReceiveThread);
        _receiveThread.Start();
        Assert<ThreadStartException>(_startupEvent.WaitOne(250), "Timed out while starting receivethread");
        _startupEvent.Reset();

        _running = true;
        Console.WriteLine("DeviceServer is running");
    }

    public void StopServer()
    {
        _running = false;

        Console.WriteLine("Shutting down DeviceServer");
        _shutdownEvent.Set();
        if(_announcementReceiveThread.IsAlive && !_announcementReceiveThread.Join(100))
        {
            Console.WriteLine("Forcibly aborting announcement thread");
            _announcementReceiveThread.Abort();
        }
        if(_lightHouseThread.IsAlive && !_lightHouseThread.Join(LIGHT_HOUSE_INTERVAL_MS*2))
        {
            Console.WriteLine("Forcibly aborting lighthouse thread");
            _lightHouseThread.Abort();
        }
        foreach(var it in _deviceThreads)
        {
            if(!it.Item2.IsAlive)
                continue;
            if(!it.Item2.Join(100) && it.Item2.IsAlive)
            {
                Console.WriteLine("Forcibly aborting thread for endpoint ", it.Item1.ip);
                it.Item2.Abort();
            }
        }
        _deviceThreads.Clear();

        lock(_endPointLock)
        {
            foreach(var e in _endpoints)
            {
                OnDeviceDisconnected(e, DEVICE_DISCONNECT_REASON.SERVER_END);
            }
            _endpointsByID.Clear();
            _endpoints.Clear();
        }

    }

    public unsafe DeviceServer(string server_name, byte[] ip_address, ushort device_port)
    {
        Assert(server_name.Length <= 15);
        this.ip_address = (byte[])ip_address.Clone();
        this.device_port = device_port;
        this.server_name = server_name;
        ParityLookup = new bool[256];
        for(uint i = 0; i < 256; i++)
        {
            byte sum = 0;
            for(byte ii = 0; ii < 8; ii++)
            {
                sum += (byte)((((byte)i & (0b1 << ii)) > 0) ? 1 : 0);
            }
            ParityLookup[i] = (sum & 0b1) == 0;
        }
    }

    ~DeviceServer()
    {
        StopServer();
    }

}
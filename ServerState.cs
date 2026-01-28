// using Godot;
// using System;
// using System.Collections.Generic;
// using System.ComponentModel;

// public class ServerState
// {
//     public event PropertyChangedEventHandler PropertyChanged = (o, oo) => {};

//     [Export]
//     
//     public int DevicesConnected {get; set;}
//     
//     public int InterfacesRunning {get; set;}
//     
//     public int DevicesOffline {get; set;}
//     
//     public int DevicesUnconfigured {get; set;}
//     
//     public int DevicesTracked {get; set;}
//     
//     public VDateTime LaunchTime {get; set;}
//     public VDateTime LastUpdate;
    
//     public List<Device> Devices = new List<Device>();
//     public Dictionary<ulong, Device> DevicesByID = new ();
    
//     public event Action OnServerUpdate = () => {};
//     public event Action<string> OnServerUpdateProperty = (o) => {};
//     public event Action<string> OnLogLine = (o) => {};
//     public event Action<ulong, Device> OnDeviceAdded = (o, oo) => {}; // id, new device
//     public event Action<ulong, Device, string, object> OnDeviceChanged = (o, oo, ooo, oooo) => {}; // id, new device, property, value
    
//     public void ServerUpdated()
//     {
//         LastUpdate = DateTime.UtcNow;
//         OnServerUpdate();
//     }
//     public void ServerUpdated(string property)
//     {
//         OnServerUpdateProperty(property);
//         ServerUpdated();
//     }
//     public void _LogLine(string line)
//     {
//         // if(Globals.CSState == null || this.IsClientSide())
//         //     Console.WriteLine("LOGLINE: " + line);
//         Console.WriteLine("LOGLINE: " + line);
//         OnLogLine(line);
//     }
//     public void LogLine(string line)
//     {
//         _LogLine(line);
//     }
//     // public override void _Ready()
//     // {
//     //     if(this.IsServerSide())
//     //         PropertyChanged += (o, e) => 
//     //         {
//     //             AutoRPCOnlyRemote(o, e);
//     //         };
//     //     else
//     //     {
//     //         PropertyChanged += (o, e) => ServerUpdated(e.PropertyName);
//     //     }
//     // }
// }

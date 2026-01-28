using System;
using System.Collections.Generic;
using System.ComponentModel;

[Serializable]
public class Device : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    public DeviceController DC = null;

    public List<Interface> Interfaces {get; set;} = new List<Interface>();
    public int ConfigID {get; set;}
    public ulong DeviceID {get; set;}
    public string CustomName {get; set;}
    public string Note {get; set;}
    public bool Ready {get; set;} = false;
    public string Name { get; set; }

    public Action<Device> OnReady = (o) => { };

    public Device()
    {
        PropertyChanged += (o, e) =>
        {
            if(e.PropertyName == nameof(Ready))
            {
                if(Ready)
                    OnReady(this);
            }
        };
    }

    public Device(string CustomName, int ConfigID, ulong DeviceID, string Note) : this()
    {
        this.CustomName = CustomName;
        this.ConfigID = ConfigID;
        this.DeviceID = DeviceID;
        this.Note = Note;
    }

    // public override void _Ready()
    // {
    //     if(this.IsServerSide())
    //         PropertyChanged += AutoRPCAllVariables;
        
    // }
}
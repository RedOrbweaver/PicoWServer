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

public abstract class BufferedLEDStrip : LEDStrip
{
    public readonly static TimeSpan BUFFER_WRITE_TIMEOUT = TimeSpan.FromMilliseconds(60);
    public bool Sync {get; set;} = false;
    public override ushort BufferLength => (ushort)(N_LEDS * Channels);
    byte[] _sendingBuffer => BufferStates[0];
    byte[] _nextBuffer;
    byte[] _workingBuffer;
    int _handlesLeft = -1;
    List<HResponse> _responses = new List<HResponse>();
    DateTime _lastSendTime;
    public readonly object BufferCopyLock = new ();
    protected override void ChangeBufferData(ushort start, ushort end, byte[] data)
    {
        Assert(start < end);
        Assert(end <= BufferLength);
        Assert(end-start == data.Length);
        
        lock(BufferCopyLock)
        {
            data.ToList().CopyTo(0, _workingBuffer, start, end-start);
        }
    }
    public override void Tick(float delta)
    {
        if(!Initialized)
            return;
        lock(BufferCopyLock)
        {
            _workingBuffer.CopyTo(_nextBuffer, 0);
        }
        if(Sync)
        {
            if(_handlesLeft <= 1 || (DateTime.UtcNow - _lastSendTime) > BUFFER_WRITE_TIMEOUT)
            {
                
                if(_handlesLeft > 1)
                {
                    Console.WriteLine($"{Signature}: WriteBuffer timeout with {_handlesLeft} packets left");
                    int i = 0;
                    foreach(var hr in _responses)
                    {
                        if(!hr.IsCompeted)
                        {
                            Console.WriteLine($"Incomplete handle at index {i} pos {(int)hr.CustomData}");
                        }
                        i++;
                    }
                    _responses.Clear();
                    _handlesLeft = 0;
                    return;
                }
                if(_handlesLeft <= 1)
                {
                    _handlesLeft = -1;
                    DC.SendBuffer(DeviceID, ID, 0, 0, BufferLength, false);
                }
                //if(!_sendingBuffer.SequenceEqual(_nextBuffer))
                {
                    _nextBuffer.CopyTo(_sendingBuffer, 0);
                    _responses = new List<HResponse>((int)(BufferLength /MAX_RW_LENGTH + 1));
                    _handlesLeft = 0;
                    for(int i = 0; i < BufferLength;)
                    {
                        var tosend = _sendingBuffer.Skip(i).Take((int)Math.Min(MAX_RW_LENGTH, BufferLength-i)).ToArray();
                        HResponse hr = DC.WriteBuffer(DeviceID, ID, 0, (ushort)i, tosend, true);
                        hr.CustomData = i;
                        hr.OnCompleted((r) => 
                        {
                            _handlesLeft--;
                        });
                        _responses.Add(hr);
                        _handlesLeft++;
                        i+= tosend.Length;
                    }
                    _lastSendTime = DateTime.UtcNow;
                }
            }
        }
        else
        {
            //if(!_sendingBuffer.SequenceEqual(_nextBuffer))
            {
                _nextBuffer.CopyTo(_sendingBuffer, 0);
                for(int i = 0; i < BufferLength;)
                {
                    var tosend = _sendingBuffer.Skip(i).Take((int)Math.Min(MAX_RW_LENGTH, BufferLength-i)).ToArray();
                    DC.WriteBuffer(DeviceID, ID, 0, (ushort)i, tosend, false);
                    i+= tosend.Length;
                }
                DC.SendBuffer(DeviceID, ID, 0, 0, BufferLength, true);
                _lastSendTime = DateTime.UtcNow;
            }
        }
    }
    public override void FinishInitialization(bool islocal)
    {
        //Assert(N_LEDS * ColorLength <= MAX_RW_LENGTH);

        BufferSizes = [BufferLength];
        BufferStates = [new byte[BufferLength]];
        _workingBuffer = new byte[BufferLength];
        _nextBuffer = new byte[BufferLength];
    }
}
using System.Runtime.InteropServices;
using System;
using System.ComponentModel.DataAnnotations;

public static class Packets
{
    public const ushort PACKET_UNIQUE_MARK = 0x1F09;
    public const uint MAX_MESSAGE_LENGTH = 256;
    public const uint MAX_DATA_LENGTH = MAX_MESSAGE_LENGTH-8;
    public const uint MAX_RESPONSE_LENGTH = MAX_DATA_LENGTH-4;
    public const uint MAX_RW_LENGTH = 128;
    public enum PACKET_TYPE : byte // (type << 4) | 0b1010 | parity_bit
    {
        ERROR = 0,
        BEACON, // S->D(all) server beacon, contains port information
        ANNOUNCE,  // D->S device announces its existence. Repeated periodically.
        CORE_COMMAND, // S->D Command device
        INTERFACE_MESSAGE, // S->D->I Command interface
        CORE_RESPONSE, // D->S Device response
        INTERFACE_RESPONSE, // I->D->S Interface response
    };
    public enum CORE_MESSAGE_TYPE : byte
    {
        ERROR = 0,
        PING,
        GET_UNIQUE_ID,
        RESTART,
    };
    public enum CORE_MESSAGE_RESPONSE : byte
    {
        ERROR=0,
        INVALID_COMMAND,
        NOT_IMPLEMENTED,
        OK,
    };
    public enum INTERFACE_MESSAGE_TYPE : byte
    {
        ERROR=0,

        CREATE_INTERFACE,
        DELETE_INTERFACE,

        _REQUIRES_INTERFACE_START,
        ENABLE_INTERFACE,
        DISABLE_INTERFACE,
        CLEAR_ERROR,

        MESSAGE_INTERFACE,

        WRITE_RAW,

        WRITE_BUFFER,
        READ_BUFFER,
        SEND_BUFFER,
        GET_N_BUFFERS,
        GET_BUFFER_SIZE,

        _REQUIRES_INTERFACE_END,

        GET_N_OF_INTERFACES,
        GET_INTERFACE_INFO_BY_INDEX,
        GET_INTERFACE_INFO,
        GET_MANIFEST,
        
    };
    public enum INTERFACE_MESSAGE_RESPONSE : byte
    {
        ERROR=0,
        HANDLED_ERROR,
        INTERFACE_OFF,
        INTERFACE_OFF_ERRORED,
        INVAID_MESSAGE,
        INVALID_MESSAGE_DATA,
        INTERFACE_TYPE_NOT_FOUND,
        INTERFACE_NOT_FOUND,
        INTERFACE_ALREADY_EXISTS,
        INTERFACE_ERROR,
        INVALID_PARAMETERS,
        OUT_OF_RESOURCES,
        NOT_IMPLEMENTED,
        OK,
    };
    public enum RESTART_REASON : byte
    {
        POWER_CYCLE,
        MANUAL,
        WATCHDOG,
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Manifest
    {
        public byte n_pins;
        public byte n_pwn; 
        public byte n_spi; 
        public byte n_i2c; 
        public byte n_pio; 
        public byte n_interrupt;
        public byte n_timer;
        public ushort n_memory;
        public uint n_flash;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BeaconPacket
    {
        public PACKET_TYPE type;
        public ushort mark;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public byte[] target_ip;
        public ushort target_port;
        public ushort announce_target_port;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
        public string server_name;
        public long server_time;
        public long ticks_per_second;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] unique_beacon_id;
        public ulong _unused;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct AnnouncePacket
    {
        public PACKET_TYPE type;
        public ushort mark;
        public ulong unique_id;
        public ulong uptime;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] unique_beacon_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] last_unique_beacon_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] mac_address;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public byte[] ip_address;
        public ushort port;
        public RESTART_REASON restart_reason;
        public ulong _unused;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct CorePacket
    {
        public PACKET_TYPE type;
        public ushort mark;
        public CORE_MESSAGE_TYPE messagetype;
        public uint request_id;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_DATA_LENGTH)]
        public byte[] data;
    };
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct CoreResponse
    {
        public CORE_MESSAGE_RESPONSE resp;
        public CORE_MESSAGE_TYPE responding_to;
        [MarshalAs(UnmanagedType.I1)]
        public bool has_data;
        public byte data_size;
    };
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    //[StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct CoreResponsePacket
    {
        public PACKET_TYPE packettype;
        public CoreResponse response;
        public uint request_id;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_RESPONSE_LENGTH)]
        public byte[] data;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct InterfaceMessagePacket
    {
        public PACKET_TYPE packettype;
        public INTERFACE_MESSAGE_TYPE messagetype;
        public byte datalen;
        public byte interface_id;
        public uint request_id;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_DATA_LENGTH)]
        public byte[] data;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct InterfaceResponse
    {
        public INTERFACE_MESSAGE_RESPONSE resp;
        public INTERFACE_MESSAGE_TYPE responding_to;
        [MarshalAs(UnmanagedType.I1)]
        public bool has_data;
        public byte data_size;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct InterfaceResponsePacket
    {
        public PACKET_TYPE packettype;
        public InterfaceResponse response;
        public uint request_id;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_RESPONSE_LENGTH)]
        public byte[] data;
    }


    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGCreateInterface
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
        public string assigned_name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
        public string type_name;
        [MarshalAs(UnmanagedType.I1)]
        public bool enable;
        public byte settingslen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_RW_LENGTH)]
        public byte[] settings;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGMessageInterface
    {
        public ushort msg;
        public byte len;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_RW_LENGTH)]
        public byte[] data;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGWriteRaw
    {
        public byte len;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_RW_LENGTH)]
        public byte[] data;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGWriteBuffer
    {
        public ushort buffer_index;
        public ushort offset;
        public ushort len;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_RW_LENGTH)]
        public byte[] data;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGReadBuffer
    {
        public ushort buffer_index;
        public ushort offset;
        public ushort len;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGSendBuffer
    {
        public ushort buffer_index;
        public ushort offset;
        public ushort len;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGGetBufferInfo
    {
        public ushort buffer_index;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MSGGetManifest
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
        public string type_name;
        public byte settingslen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = (int)MAX_RW_LENGTH)]
        public byte[] settings;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct RETInterfaceInfo
    {
        public byte id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
        public string assigned_name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
        public string type_name; 
        public byte n_buffers;
        [MarshalAs(UnmanagedType.I1)]
        public bool enabled;
        [MarshalAs(UnmanagedType.I1)]
        public bool errored;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 28)]
        public string last_exception;
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct RETGetManifest
    {
        [MarshalAs(UnmanagedType.I1)]
        public bool passes_check;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string check_response;
        public Manifest manifest;
    };

}
using System;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Steam.Native;

// Callback structs are packed to 8 on Windows and 4 elsewhere (VALVE_CALLBACK_PACK_LARGE / _SMALL), so they are read field by field with CallbackReader; CSteamID and CGameID are pack(1).

// Pointer at 8 and size at 16 on both platforms; the tail padding differs.
[StructLayout( LayoutKind.Explicit, Size = 24 )]
internal unsafe struct CallbackMsg
{
	[FieldOffset( 0 )] public int SteamUser;
	[FieldOffset( 4 )] public int Callback;
	[FieldOffset( 8 )] public byte* Param;
	[FieldOffset( 16 )] public int ParamSize;
}

[StructLayout( LayoutKind.Explicit, Size = 136 )]
internal struct SteamNetworkingIdentity
{
	public const int TypeSteamID = 16;

	[FieldOffset( 0 )] public int Type;
	[FieldOffset( 4 )] public int Size;
	[FieldOffset( 8 )] public ulong SteamID64;

	public static SteamNetworkingIdentity FromSteamId( ulong steamId ) => new() { Type = TypeSteamID, Size = sizeof( ulong ), SteamID64 = steamId };

	public readonly ulong SteamId => Type == TypeSteamID ? SteamID64 : 0;
}

[StructLayout( LayoutKind.Sequential, Pack = 1, Size = 18 )]
internal unsafe struct SteamNetworkingIPAddr
{
	public fixed byte IPv6[16];
	public ushort Port;
}

[StructLayout( LayoutKind.Explicit, Size = 20 )]
internal struct SteamIPAddress
{
	[FieldOffset( 0 )] public uint IPv4;
	[FieldOffset( 16 )] public int Type;
}

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct MatchMakingKeyValuePair
{
	public fixed byte Key[256];
	public fixed byte Value[256];
}

// The fields we touch sit at these offsets on both platforms.
[StructLayout( LayoutKind.Explicit, Size = 216 )]
internal unsafe struct SteamNetworkingMessage
{
	[FieldOffset( 0 )] public void* Data;
	[FieldOffset( 8 )] public int Size;
	[FieldOffset( 12 )] public uint Connection;
	[FieldOffset( 16 )] public SteamNetworkingIdentity Peer;
	[FieldOffset( 192 )] public int Channel;
	[FieldOffset( 196 )] public int Flags;
}

// SteamItemDetails_t: the same offsets under either packing.
[StructLayout( LayoutKind.Explicit, Size = 16 )]
internal struct SteamItemDetails
{
	[FieldOffset( 0 )] public ulong ItemId;
	[FieldOffset( 8 )] public int Definition;
	[FieldOffset( 12 )] public ushort Quantity;
	[FieldOffset( 14 )] public ushort Flags;
}

[StructLayout( LayoutKind.Explicit, Size = 120 )]
internal struct SteamNetConnectionRealTimeStatus
{
	[FieldOffset( 0 )] public int State;
	[FieldOffset( 4 )] public int Ping;
	[FieldOffset( 8 )] public float ConnectionQualityLocal;
	[FieldOffset( 12 )] public float ConnectionQualityRemote;
	[FieldOffset( 16 )] public float OutPacketsPerSec;
	[FieldOffset( 20 )] public float OutBytesPerSec;
	[FieldOffset( 24 )] public float InPacketsPerSec;
	[FieldOffset( 28 )] public float InBytesPerSec;
	[FieldOffset( 32 )] public int SendRateBytesPerSecond;
}

// Its members are naturally aligned, so only its own alignment inside a callback differs between platforms.
internal readonly unsafe struct NetConnectionInfo
{
	public const int Size = 696;

	readonly byte* p;

	public NetConnectionInfo( byte* data ) => p = data;

	public ulong RemoteSteamId => ((SteamNetworkingIdentity*)p)->SteamId;
	public uint ListenSocket => *(uint*)(p + 144);
	public int State => *(int*)(p + 176);
	public int EndReason => *(int*)(p + 180);
	public string EndDebug => Utf8.Read( p + 184, 128 );
	public string Description => Utf8.Read( p + 312, 128 );
}

internal unsafe ref struct CallbackReader
{
	public static readonly int Pack = OperatingSystem.IsWindows() ? 8 : 4;

	readonly byte* data;
	int offset;

	public CallbackReader( byte* data ) => this.data = data;

	void Align( int natural )
	{
		var a = Math.Min( natural, Pack );
		offset = (offset + a - 1) / a * a;
	}

	public int Int() { Align( 4 ); var v = *(int*)(data + offset); offset += 4; return v; }
	public uint UInt() { Align( 4 ); var v = *(uint*)(data + offset); offset += 4; return v; }
	public ulong ULong() { Align( 8 ); var v = *(ulong*)(data + offset); offset += 8; return v; }
	public bool Bool() { var v = data[offset] != 0; offset += 1; return v; }
	public byte Byte() { var v = data[offset]; offset += 1; return v; }

	// pack(1): never aligned.
	public ulong SteamId() { var v = *(ulong*)(data + offset); offset += 8; return v; }

	public string String( int capacity ) { var v = Utf8.Read( data + offset, capacity ); offset += capacity; return v; }

	// Aligned for its int64 member.
	public NetConnectionInfo Info() { Align( 8 ); var v = new NetConnectionInfo( data + offset ); offset += Native.NetConnectionInfo.Size; return v; }

	public SteamNetworkingIdentity Identity() { var v = *(SteamNetworkingIdentity*)(data + offset); offset += sizeof( SteamNetworkingIdentity ); return v; }
}

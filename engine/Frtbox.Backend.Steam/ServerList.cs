using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;

namespace Frtbox.Backend.Steam;

// ISteamMatchmakingServerListResponse is a C++ interface: we hand Steam an object whose vtable points at our functions (this pointer first, on both the MSVC and Itanium ABIs).
internal sealed unsafe class ServerList : NativeObject, IServerList
{
	readonly WeakReference<Sandbox.Services.ServerList> owner;
	readonly List<(string Key, string Value)> filters = [];
	readonly IntPtr response;
	IntPtr request;
	MatchMakingKeyValuePair* filterData;
	MatchMakingKeyValuePair** filterPointers;

	public ServerList( Sandbox.Services.ServerList owner )
	{
		this.owner = new WeakReference<Sandbox.Services.ServerList>( owner );
		response = (IntPtr)NativeMemory.Alloc( (nuint)sizeof( IntPtr ) );
		*(IntPtr*)response = ServerLists.VTable;
		ServerLists.Live[response] = this;
	}

	void IServerList.AddFilter( string key, string value ) => filters.Add( (key, value ?? "") );

	void IServerList.StartQuery( bool lan )
	{
		Release();

		if ( !Client.Ensure() || Client.MatchmakingServers == IntPtr.Zero )
		{
			Finish();
			return;
		}

		var appId = Api.Utils_GetAppID( Client.Utils );
		if ( lan )
		{
			request = Api.Mms_RequestLANServerList( Client.MatchmakingServers, appId, response );
		}
		else
		{
			BuildFilters();
			request = Api.Mms_RequestInternetServerList( Client.MatchmakingServers, appId, filterPointers, (uint)filters.Count, response );
		}

		if ( request == IntPtr.Zero ) Finish();
	}

	void IServerList.Destroy() { }

	void BuildFilters()
	{
		FreeFilters();
		if ( filters.Count == 0 ) return;

		filterData = (MatchMakingKeyValuePair*)NativeMemory.AllocZeroed( (nuint)(filters.Count * sizeof( MatchMakingKeyValuePair )) );
		filterPointers = (MatchMakingKeyValuePair**)NativeMemory.Alloc( (nuint)(filters.Count * sizeof( IntPtr )) );
		for ( int i = 0; i < filters.Count; i++ )
		{
			Copy( filters[i].Key, filterData[i].Key );
			Copy( filters[i].Value, filterData[i].Value );
			filterPointers[i] = &filterData[i];
		}

		static void Copy( string s, byte* destination )
		{
			var bytes = System.Text.Encoding.UTF8.GetBytes( s );
			var n = Math.Min( bytes.Length, 255 );
			bytes.AsSpan( 0, n ).CopyTo( new Span<byte>( destination, 256 ) );
			destination[n] = 0;
		}
	}

	void FreeFilters()
	{
		NativeMemory.Free( filterData );
		NativeMemory.Free( filterPointers );
		filterData = null;
		filterPointers = null;
	}

	public void Release()
	{
		if ( request != IntPtr.Zero && Client.IsRunning ) Api.Mms_ReleaseRequest( Client.MatchmakingServers, request );
		request = IntPtr.Zero;
	}

	// Managed code frees the list from its finalizer too, but Steam calls into the response object while it dispatches on the main thread: with Steam up it is freed there.
	protected override void OnFree()
	{
		base.OnFree();
		if ( Client.IsRunning ) ServerLists.Pending.Enqueue( this );
		else Teardown();
	}

	internal void Teardown()
	{
		Release();
		ServerLists.Live.TryRemove( response, out _ );
		NativeMemory.Free( (void*)response );
		FreeFilters();
	}

	void Finish()
	{
		if ( owner.TryGetTarget( out var list ) ) ManagedCall.ServerList.OnFinished( list );
	}

	internal void OnResponded( IntPtr hRequest, int index )
	{
		if ( hRequest != request || !Client.IsRunning || !owner.TryGetTarget( out var list ) ) return;

		var item = Api.Mms_GetServerDetails( Client.MatchmakingServers, hRequest, index );
		if ( item == null ) return;

		Responded++;
		ManagedCall.ServerList.OnServerResponded( list, ToJson( item ) );
	}

	internal int Responded;
	internal readonly List<string> Unresponsive = [];

	internal void OnUnresponsive( IntPtr hRequest, int index )
	{
		if ( hRequest != request || !Client.IsRunning ) return;

		var item = Api.Mms_GetServerDetails( Client.MatchmakingServers, hRequest, index );
		if ( item == null ) return;

		var ip = *(uint*)(item + 4);
		Unresponsive.Add( $"{ip >> 24}.{(ip >> 16) & 0xff}.{(ip >> 8) & 0xff}.{ip & 0xff}:{*(ushort*)item} query {*(ushort*)(item + 2)}" );
	}

	internal void OnComplete( IntPtr hRequest, int response )
	{
		if ( hRequest != request ) return;

		// EMatchMakingServerResponse: 0 responded, 1 failed, 2 no servers listed. A query repeated within ~30s of the last answer ends at once with an undocumented 4.
		var silent = Unresponsive.Count == 0 ? "" : $" ({string.Join( ", ", Unresponsive.Take( 3 ) )}{(Unresponsive.Count > 3 ? ", ..." : "")})";
		SteamLog.Info( $"Server list query done ({response switch { 0 => "ok", 1 => "failed", 2 => "nothing listed", _ => response.ToString() }}): {Responded} responded, {Unresponsive.Count} listed but didn't answer{silent}" );
		Responded = 0;
		Unresponsive.Clear();
		Finish();
	}

	// gameserveritem_t: natural alignment, but its CSteamID is pack(1).
	static string ToJson( byte* p )
	{
		var connectionPort = *(ushort*)p;
		var ip = *(uint*)(p + 4);
		var tags = Utf8.Read( p + 236, 128 );

		var entry = new Dictionary<string, object>
		{
			["IPAddressAndPort"] = $"{ip >> 24}.{(ip >> 16) & 0xff}.{(ip >> 8) & 0xff}.{ip & 0xff}:{connectionPort}",
			["SteamId"] = *(ulong*)(p + 364),
			["Map"] = Utf8.Read( p + 46, 32 ),
			["Name"] = Utf8.Read( p + 172, 64 ),
			["Tags"] = string.IsNullOrEmpty( tags ) ? Array.Empty<string>() : tags.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ),
			["Players"] = *(int*)(p + 148),
			["MaxPlayers"] = *(int*)(p + 152),
			["Ping"] = *(int*)(p + 8),
			["HasPassword"] = p[160] != 0,
		};

		return JsonSerializer.Serialize( entry );
	}
}

internal static unsafe class ServerLists
{
	public static readonly ConcurrentDictionary<IntPtr, ServerList> Live = new();

	public static readonly IntPtr VTable = CreateVTable();

	static IntPtr CreateVTable()
	{
		var table = (IntPtr*)NativeMemory.Alloc( (nuint)(3 * sizeof( IntPtr )) );
		table[0] = (IntPtr)(delegate* unmanaged< IntPtr, IntPtr, int, void >)&ServerResponded;
		table[1] = (IntPtr)(delegate* unmanaged< IntPtr, IntPtr, int, void >)&ServerFailedToRespond;
		table[2] = (IntPtr)(delegate* unmanaged< IntPtr, IntPtr, int, void >)&RefreshComplete;
		return (IntPtr)table;
	}

	public static readonly ConcurrentQueue<ServerList> Pending = new();

	public static void FreePending()
	{
		while ( Pending.TryDequeue( out var list ) ) list.Teardown();
	}

	public static void ReleaseAll()
	{
		FreePending();
		foreach ( var list in Live.Values ) list.Release();
	}

	[UnmanagedCallersOnly]
	static void ServerResponded( IntPtr self, IntPtr request, int index )
	{
		try
		{
			if ( Live.TryGetValue( self, out var list ) ) list.OnResponded( request, index );
		}
		catch ( Exception e )
		{
			SteamLog.Warning( $"Server list response threw: {e}" );
		}
	}

	[UnmanagedCallersOnly]
	static void ServerFailedToRespond( IntPtr self, IntPtr request, int index )
	{
		try
		{
			if ( Live.TryGetValue( self, out var list ) ) list.OnUnresponsive( request, index );
		}
		catch ( Exception e )
		{
			SteamLog.Warning( $"Server list failure report threw: {e}" );
		}
	}

	[UnmanagedCallersOnly]
	static void RefreshComplete( IntPtr self, IntPtr request, int response )
	{
		try
		{
			if ( Live.TryGetValue( self, out var list ) ) list.OnComplete( request, response );
		}
		catch ( Exception e )
		{
			SteamLog.Warning( $"Server list completion threw: {e}" );
		}
	}
}

internal sealed class ServerListFactory : IServerListStatic
{
	IServerList IServerListStatic.Create( Sandbox.Services.ServerList serverObj ) => new ServerList( serverObj );
}

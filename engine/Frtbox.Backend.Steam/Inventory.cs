using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;

namespace Frtbox.Backend.Steam;

// Purchases go through the overlay store and are not offered.
internal sealed unsafe class Inventory : IInventoryStatic
{
	public static void OnDefinitionsUpdated( IntPtr inventory )
	{
		if ( inventory == IntPtr.Zero ) return;

		uint count = 0;
		if ( Api.Inv_GetItemDefinitionIDs( inventory, null, &count ) == 0 ) count = 0;

		var ids = new int[count];
		fixed ( int* p = ids )
		{
			if ( count > 0 && Api.Inv_GetItemDefinitionIDs( inventory, p, &count ) == 0 ) count = 0;
			ManagedCall.Callbacks.InventoryDefinitionsUpdated( (IntPtr)p, (int)count );
		}
	}

	static IntPtr Host => Server.IsRunning ? Server.Inventory : Client.Ensure() ? Client.Inventory : IntPtr.Zero;

	IInventoryResult IInventoryStatic.GetAllItems()
	{
		if ( !Client.Ensure() || Client.Inventory == IntPtr.Zero ) return null;

		int handle = -1;
		return Api.Inv_GetAllItems( Client.Inventory, &handle ) != 0 ? new InventoryResult( Client.Inventory, handle ) : null;
	}

	IInventoryResult IInventoryStatic.Deserialize( ReadOnlySpan<byte> blob )
	{
		var inventory = Host;
		if ( inventory == IntPtr.Zero ) return null;

		int handle = -1;
		fixed ( byte* buffer = blob )
		{
			return Api.Inv_DeserializeResult( inventory, &handle, buffer, (uint)blob.Length, 0 ) != 0 ? new InventoryResult( inventory, handle ) : null;
		}
	}

	string IInventoryStatic.GetDefinitionProperties( int definitionId )
	{
		var properties = new Dictionary<string, string>();
		var inventory = Client.Ensure() ? Client.Inventory : IntPtr.Zero;
		if ( inventory != IntPtr.Zero )
		{
			// A null name lists the property names, comma separated
			foreach ( var name in Property( inventory, definitionId, null )?.Split( ',' ) ?? [] )
			{
				if ( name.Length > 0 ) properties[name] = Property( inventory, definitionId, name );
			}
		}

		return JsonSerializer.Serialize( properties );
	}

	static string Property( IntPtr inventory, int definitionId, string name )
	{
		using var n = new Utf8( name );
		uint size = 0;
		if ( Api.Inv_GetItemDefinitionProperty( inventory, definitionId, n.Ptr, null, &size ) == 0 || size == 0 ) return null;

		var buffer = new byte[size];
		fixed ( byte* b = buffer )
		{
			if ( Api.Inv_GetItemDefinitionProperty( inventory, definitionId, n.Ptr, b, &size ) == 0 ) return null;
			return Utf8.Read( b, buffer.Length );
		}
	}

	ulong IInventoryStatic.StartPurchase( int* definitions, int count ) => 0;
	bool IInventoryStatic.GetPurchaseResult( ulong call ) => false;
}

internal sealed unsafe class InventoryResult : NativeObject, IInventoryResult
{
	readonly IntPtr inventory;
	int result;

	public InventoryResult( IntPtr inventory, int result )
	{
		this.inventory = inventory;
		this.result = result;
	}

	int Status => result == -1 ? 2 : Api.Inv_GetResultStatus( inventory, result ); // k_EResultFail without a result

	void IInventoryResult.Dispose() { }

	bool IInventoryResult.IsPending() => Status == 22; // k_EResultPending
	bool IInventoryResult.IsOk() => Status == 1;

	string IInventoryResult.GetItemsJson()
	{
		if ( Status != 1 ) return null;

		uint count = 0;
		if ( Api.Inv_GetResultItems( inventory, result, null, &count ) == 0 ) return "[]";

		var details = new SteamItemDetails[count];
		fixed ( SteamItemDetails* p = details )
		{
			if ( count > 0 && Api.Inv_GetResultItems( inventory, result, p, &count ) == 0 ) count = 0;
		}

		var items = new List<object>( (int)count );
		for ( uint i = 0; i < count; i++ )
		{
			var item = details[i];
			items.Add( new { ItemId = item.ItemId, DefinitionId = item.Definition, Quantity = (int)item.Quantity, Flags = (int)item.Flags, Acquired = Acquired( i ) } );
		}

		return JsonSerializer.Serialize( items );
	}

	// Steam writes it as 20231213T122225Z
	DateTime? Acquired( uint index )
	{
		using var name = new Utf8( "acquired" );
		var buffer = stackalloc byte[64];
		uint size = 64;
		if ( Api.Inv_GetResultItemProperty( inventory, result, index, name.Ptr, buffer, &size ) == 0 ) return null;

		var text = Utf8.Read( buffer, (int)Math.Min( size, 64u ) );
		return DateTime.TryParseExact( text, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var acquired ) ? acquired : null;
	}

	byte[] IInventoryResult.Serialize()
	{
		if ( Status != 1 ) return null;

		uint size = 0;
		if ( Api.Inv_SerializeResult( inventory, result, null, &size ) == 0 || size == 0 ) return null;

		var data = new byte[size];
		fixed ( byte* p = data )
		{
			if ( Api.Inv_SerializeResult( inventory, result, p, &size ) == 0 ) return null;
		}

		return data.AsSpan( 0, (int)size ).ToArray();
	}

	protected override void OnFree()
	{
		base.OnFree();

		// Managed code may free it from a finalizer, while Steam shuts down on the main thread
		using var inFlight = InFlight.Begin();
		if ( result != -1 && (Client.IsRunning || Server.IsRunning) ) Api.Inv_DestroyResult( inventory, result );
		result = -1;
	}
}

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Frtbox;

// s&box, whose engine may be newer, opens the same projects: JSON this build didn't consume is written back as it was.
internal sealed class KeptJson
{
	JsonObject unconsumed;
	Dictionary<string, (JsonNode File, string Loaded)> failed;

	// Nothing of a node an upgrader ran on: what an upgrade leaves behind is the old format's
	public static KeptJson Capture( JsonObject node, bool upgraded, Func<string, bool> consumed )
	{
		if ( node is null || upgraded ) return null;

		JsonObject left = null;
		foreach ( var (key, value) in node )
		{
			if ( consumed( key ) ) continue;
			left ??= new JsonObject();
			left[key] = value?.DeepClone();
		}

		return left is null ? null : new KeptJson { unconsumed = left };
	}

	public static KeptJson Failed( KeptJson kept, string member, JsonNode file, string loaded )
	{
		kept ??= new KeptJson();
		kept.failed ??= new( StringComparer.OrdinalIgnoreCase );
		kept.failed[member] = (file?.DeepClone(), loaded);
		return kept;
	}

	public void WriteTo( JsonObject json )
	{
		if ( failed is not null )
		{
			foreach ( var (member, (file, loaded)) in failed )
			{
				// Still unwritable, or unchanged since it failed: the file's value. Changed: the change, from now on.
				if ( !json.TryGetPropertyValue( member, out var now ) ) json[member] = file?.DeepClone();
				else if ( (now?.ToJsonString() ?? "null") == loaded ) json[member] = file?.DeepClone();
				else failed.Remove( member );
			}
		}

		if ( unconsumed is null ) return;
		foreach ( var (key, value) in unconsumed )
		{
			if ( !Contains( json, key ) ) json[key] = value?.DeepClone();
		}
	}

	static bool Contains( JsonObject json, string key )
	{
		if ( json.ContainsKey( key ) ) return true;
		foreach ( var (existing, _) in json )
		{
			if ( string.Equals( existing, key, StringComparison.OrdinalIgnoreCase ) ) return true;
		}
		return false;
	}

	public static HashSet<string> Keys( Type constants, params string[] more )
	{
		var keys = new HashSet<string>( more, StringComparer.OrdinalIgnoreCase );
		foreach ( var field in constants.GetFields( BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic ) )
		{
			if ( field.IsLiteral && field.GetRawConstantValue() is string key ) keys.Add( key );
		}
		return keys;
	}

	public static HashSet<string> PropertyNames( Type type, params string[] more )
	{
		var keys = new HashSet<string>( more, StringComparer.OrdinalIgnoreCase );
		foreach ( var property in type.GetProperties( BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic ) )
		{
			keys.Add( property.Name );
			if ( property.GetCustomAttribute<JsonPropertyNameAttribute>() is { } name ) keys.Add( name.Name );
		}
		return keys;
	}
}

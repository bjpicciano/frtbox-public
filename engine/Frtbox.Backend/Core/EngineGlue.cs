using System;
using System.Text;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

// Compiled (_c) containers are never parsed: a source resource is its JSON, which comes back as it is.
internal sealed class EngineGlue : IEngineGlueStatic
{
	static bool reportedCompiled;
	static long memoryRead;
	static ulong memory;

	// Asked every frame: the working set is read from the system twice a second
	ulong IEngineGlueStatic.ApproximateProcessMemoryUsage()
	{
		var now = Environment.TickCount64;
		if ( memory == 0 || now - memoryRead >= 500 )
		{
			memoryRead = now;
			memory = (ulong)Environment.WorkingSet;
		}
		return memory;
	}

	void IEngineGlueStatic.AddSearchPath( string path, string groupid, bool head ) => FileSystem.SearchPathGroups.Add( path, groupid, head );
	void IEngineGlueStatic.AddPrefixedSearchPath( string path, string groupid, bool head, string prefix ) => FileSystem.SearchPathGroups.AddPrefixed( path, groupid, head, prefix );
	bool IEngineGlueStatic.RemoveSearchPath( string path, string groupid ) => FileSystem.SearchPathGroups.Remove( path, groupid );

	string IEngineGlueStatic.ReadCompiledResourceFileJson( ReadOnlySpan<byte> bytes )
	{
		if ( bytes.IsEmpty ) return null;
		if ( IsJson( bytes ) ) return Encoding.UTF8.GetString( bytes.StartsWith( "﻿"u8 ) ? bytes[3..] : bytes );

		if ( !reportedCompiled )
		{
			reportedCompiled = true;
			Runtime.Log( "A compiled resource was handed to the backend: resources load from source files, compiled (_c) ones are not read" );
		}
		return null;
	}

	// Source JSON has no binary blocks: blob data lives in the source's _d sidecar.
	IntPtr IEngineGlueStatic.ReadCompiledResourceFileBlock( string blockName, IntPtr pHeader, int nDataSize, out int nSize )
	{
		nSize = 0;
		return IntPtr.Zero;
	}

	static System.Collections.Generic.Dictionary<string, string> legacyShaders;

	string IEngineGlueStatic.GetLegacyShaderSource( string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		var files = legacyShaders ??= LegacyShaderResources();
		return files.TryGetValue( LegacyName( name ), out var resource ) ? Read( resource ) : null;
	}

	static string LegacyName( string name ) => name.Replace( '\\', '/' ).TrimStart( '/' );

	static System.Collections.Generic.Dictionary<string, string> LegacyShaderResources()
	{
		var files = new System.Collections.Generic.Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var resource in typeof( EngineGlue ).Assembly.GetManifestResourceNames() )
		{
			var name = LegacyName( resource );
			if ( name.StartsWith( "legacy/", StringComparison.Ordinal ) ) files[name["legacy/".Length..]] = resource;
		}

		return files;
	}

	static string Read( string resource )
	{
		using var stream = typeof( EngineGlue ).Assembly.GetManifestResourceStream( resource );
		using var reader = new System.IO.StreamReader( stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true );
		return reader.ReadToEnd();
	}

	static bool IsJson( ReadOnlySpan<byte> bytes )
	{
		if ( bytes.StartsWith( "﻿"u8 ) ) bytes = bytes[3..];
		foreach ( var b in bytes )
		{
			if ( b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' ) continue;
			return b is (byte)'{' or (byte)'[';
		}
		return false;
	}
}

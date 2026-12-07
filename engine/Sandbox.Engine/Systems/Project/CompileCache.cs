using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sandbox;

// A cached assembly is loaded unchecked, as upstream loads its own cached ones: the code-access check runs inside the compile, and its compiler is one of the key's inputs.
internal static class CompileCache
{
	// Bump when what an entry holds or how its key is made changes
	internal const int Format = 1;

	internal static bool Enabled => Environment.GetEnvironmentVariable( "FRTBOX_COMPILE_CACHE" ) != "0";

	internal static string Key( IReadOnlyDictionary<string, string> inputs )
	{
		var text = new StringBuilder( $"format={Format}\n" );
		foreach ( var (name, digest) in inputs.OrderBy( x => x.Key, StringComparer.Ordinal ) ) text.Append( name ).Append( '=' ).Append( digest ).Append( '\n' );
		return Hex( SHA256.HashData( Encoding.UTF8.GetBytes( text.ToString() ) ) );
	}

	internal static string Of( string text ) => Hex( SHA256.HashData( Encoding.UTF8.GetBytes( text ?? "" ) ) );

	// By content, so a copy that keeps sizes and times can't hide a change; obj and bin as the compiler treats them
	internal static string Contents( IEnumerable<string> folders, Func<string, bool> include = null )
	{
		using var hash = IncrementalHash.CreateHash( HashAlgorithmName.SHA256 );
		int index = 0;
		foreach ( var folder in folders )
		{
			index++;
			if ( string.IsNullOrEmpty( folder ) || !Directory.Exists( folder ) ) continue;
			var files = Files( folder ).Where( f => include is null || include( f ) ).Select( f => (Relative: Path.GetRelativePath( folder, f ).Replace( '\\', '/' ), Full: f) ).OrderBy( f => f.Relative, StringComparer.Ordinal ).ToArray();

			// Each open waits on the disk and whatever scans it, so a few at once
			var digests = new byte[files.Length][];
			Parallel.For( 0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
			{
				byte[] content;
				try { content = File.ReadAllBytes( files[i].Full ); }
				catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { content = Encoding.UTF8.GetBytes( $"unreadable: {e.GetType().Name}" ); }
				digests[i] = SHA256.HashData( content );
			} );

			for ( int i = 0; i < files.Length; i++ )
			{
				hash.AppendData( Encoding.UTF8.GetBytes( $"{index}|{files[i].Relative}|" ) );
				hash.AppendData( digests[i] );
			}
		}

		return Hex( hash.GetHashAndReset() );
	}

	static IEnumerable<string> Files( string folder )
	{
		var pending = new Stack<(string Dir, bool Output)>( [(folder, false)] );
		while ( pending.TryPop( out var at ) )
		{
			IEnumerable<string> files, dirs;
			try
			{
				files = Directory.EnumerateFiles( at.Dir ).Where( f => !at.Output || Compiled( f ) ).ToList();
				dirs = Directory.EnumerateDirectories( at.Dir ).Where( d => !Path.GetFileName( d ).Equals( "obj", StringComparison.OrdinalIgnoreCase ) ).ToList();
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { continue; }
			foreach ( var f in files ) yield return f;
			foreach ( var d in dirs ) pending.Push( (d, at.Output || Path.GetFileName( d ).Equals( "bin", StringComparison.OrdinalIgnoreCase )) );
		}
	}

	// What the compiler compiles of a folder's files (Compiler.CollectFromFilesystem)
	static bool Compiled( string file ) => file.EndsWith( ".cs", StringComparison.OrdinalIgnoreCase ) || file.EndsWith( ".razor", StringComparison.OrdinalIgnoreCase );

	// Module ids: a new build of an assembly gives it a new one
	internal static string EngineAssemblies( string managedFolder )
	{
		var text = new StringBuilder( $"api={Engine.Protocol.Api}\n" );
		if ( Directory.Exists( managedFolder ) )
		{
			foreach ( var dll in Directory.EnumerateFiles( managedFolder, "*.dll" ).Order( StringComparer.OrdinalIgnoreCase ) )
				text.Append( Path.GetFileName( dll ) ).Append( '|' ).Append( ModuleId( dll ) ).Append( '\n' );
		}

		return Of( text.ToString() );
	}

	static string ModuleId( string dll )
	{
		try
		{
			using var stream = File.OpenRead( dll );
			using var pe = new System.Reflection.PortableExecutable.PEReader( stream );
			if ( !pe.HasMetadata ) return Hex( SHA256.HashData( File.ReadAllBytes( dll ) ) );
			var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader( pe );
			return reader.GetGuid( reader.GetModuleDefinition().Mvid ).ToString( "N" );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException )
		{
			return "unreadable";
		}
	}

	internal sealed class Entry
	{
		public int Format { get; set; }
		public string Key { get; set; }
		public Dictionary<string, string> Inputs { get; set; } = new();
		public string Dll { get; set; }
		public string Cll { get; set; }
	}

	static string EntryPath( string folder, string assembly ) => Path.Combine( folder, $"{assembly}.entry.json" );
	static string DllPath( string folder, string assembly ) => Path.Combine( folder, $"{assembly}.dll" );
	static string CllPath( string folder, string assembly ) => Path.Combine( folder, $"{assembly}.cll" );

	internal static bool TryLoad( string folder, string assembly, IReadOnlyDictionary<string, string> inputs, out byte[] dll, out byte[] cll, out string reason )
	{
		dll = null;
		cll = null;
		var entryPath = EntryPath( folder, assembly );
		if ( !File.Exists( entryPath ) )
		{
			reason = "nothing kept yet";
			return false;
		}

		Entry entry;
		try { entry = JsonSerializer.Deserialize<Entry>( File.ReadAllText( entryPath ) ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or JsonException ) { entry = null; }
		if ( entry?.Key is null || entry.Dll is null )
		{
			reason = "its entry was unreadable";
			Remove( folder, assembly );
			return false;
		}

		if ( entry.Format != Format || entry.Key != Key( inputs ) )
		{
			var changed = inputs.Keys.Union( entry.Inputs.Keys ).Where( k => inputs.GetValueOrDefault( k ) != entry.Inputs.GetValueOrDefault( k ) ).Order( StringComparer.Ordinal ).ToList();
			reason = entry.Format != Format ? "the cache's format changed" : $"changed: {(changed.Count > 0 ? string.Join( ", ", changed ) : "the key")}";
			return false;
		}

		try
		{
			dll = File.ReadAllBytes( DllPath( folder, assembly ) );
			cll = entry.Cll is null ? null : File.ReadAllBytes( CllPath( folder, assembly ) );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			dll = cll = null;
		}

		if ( dll is null || Hex( SHA256.HashData( dll ) ) != entry.Dll || entry.Cll is not null && (cll is null || Hex( SHA256.HashData( cll ) ) != entry.Cll) )
		{
			dll = cll = null;
			reason = "its files were damaged or missing";
			Remove( folder, assembly );
			return false;
		}

		reason = null;
		return true;
	}

	// The files first, the entry that vouches for them last
	internal static void Save( string folder, string assembly, IReadOnlyDictionary<string, string> inputs, byte[] dll, byte[] cll )
	{
		Directory.CreateDirectory( folder );
		File.Delete( EntryPath( folder, assembly ) );
		Write( DllPath( folder, assembly ), dll );
		if ( cll is not null ) Write( CllPath( folder, assembly ), cll );
		var entry = new Entry { Format = Format, Key = Key( inputs ), Inputs = new( inputs ), Dll = Hex( SHA256.HashData( dll ) ), Cll = cll is null ? null : Hex( SHA256.HashData( cll ) ) };
		Write( EntryPath( folder, assembly ), Encoding.UTF8.GetBytes( JsonSerializer.Serialize( entry ) ) );
	}

	static void Write( string path, byte[] bytes )
	{
		var temporary = $"{path}.{Environment.ProcessId}.tmp";
		try
		{
			File.WriteAllBytes( temporary, bytes );
			File.Move( temporary, path, true );
		}
		finally
		{
			// A replace fails while another process reads the file
			if ( File.Exists( temporary ) ) File.Delete( temporary );
		}
	}

	static void Remove( string folder, string assembly )
	{
		foreach ( var path in new[] { EntryPath( folder, assembly ), DllPath( folder, assembly ), CllPath( folder, assembly ) } )
		{
			try { File.Delete( path ); }
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
		}
	}

	static string Hex( byte[] bytes ) => Convert.ToHexString( bytes ).ToLowerInvariant();
}

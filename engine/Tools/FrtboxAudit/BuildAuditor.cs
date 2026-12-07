using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Frtbox.Audit;

// Clean-room rule: binaries are identified by name, magic number, version resource and hash only; nothing is disassembled.
public sealed class BuildAuditor
{
	public sealed record AuditLimits
	{
		public int MaxDepth { get; init; } = 2;

		public long MaxEntryBytes { get; init; } = 512L << 20;

		public long MaxExpandedBytes { get; init; } = 8L << 30;

		public int MaxEntries { get; init; } = 250_000;

		public long MemoryBytes { get; init; } = 16L << 20;
	}

	const int HeadBytes = 4096;

	static readonly HashSet<string> Executable = ["PE", "ELF", "Mach-O", "Java class", "ar", "PDB", "wasm"];

	readonly RuleSet rules;
	readonly string dir;
	readonly DependencyIndex index;
	readonly HashSet<string> own;
	readonly Dictionary<string, string> ownAssemblies;
	readonly Func<RuleDef, bool> enabled;
	readonly (DenyEntry Entry, GlobSet Globs)[] deny;
	readonly (AllowEntry Entry, GlobSet Globs)[] allow;
	readonly GlobSet binaries, devOutput;
	readonly RuleDef? compiled, art;
	readonly GlobSet compiledGlobs, artGlobs;

	long expanded;
	int listed;

	public BuildAuditor( RuleSet rules, string dir, DependencyIndex index, IEnumerable<string> ownNames, Func<RuleDef, bool>? enabled = null, IReadOnlyDictionary<string, string>? ownAssemblies = null )
	{
		this.rules = rules;
		this.dir = Path.GetFullPath( dir );
		this.index = index;
		own = new HashSet<string>( ownNames, StringComparer.OrdinalIgnoreCase );
		this.ownAssemblies = new Dictionary<string, string>( ownAssemblies ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase );
		this.enabled = enabled ?? ( _ => true );
		deny = rules.Build.Deny.Select( d => (d, new GlobSet( d.Patterns )) ).ToArray();
		allow = rules.Build.Allow.Select( a => (a, new GlobSet( a.Patterns )) ).ToArray();
		binaries = new GlobSet( rules.Build.BinaryPatterns );
		devOutput = new GlobSet( rules.Build.DevOutput );
		compiled = Rule( "build-compiled" );
		art = Rule( "build-art" );
		compiledGlobs = new GlobSet( compiled?.Patterns ?? [] );
		artGlobs = new GlobSet( art?.Patterns ?? [] );
	}

	public AuditLimits Limits { get; init; } = new();

	public int FilesChecked { get; private set; }

	// Only the assembly a project builds counts: a project file named otherwise (Sbox.csproj builds frtbox) would let a binary of that name pass as ours.
	public static IEnumerable<string> OwnProjectNames( IRepoSource repo ) => OwnAssemblies( repo ).Values.Distinct( StringComparer.OrdinalIgnoreCase );

	public static Dictionary<string, string> OwnAssemblies( IRepoSource repo )
	{
		var assemblyName = new Regex( @"<AssemblyName>\s*([^<]+?)\s*</AssemblyName>" );
		var result = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var f in repo.Files.Where( f => f.Path.EndsWith( ".csproj", StringComparison.OrdinalIgnoreCase ) ) )
		{
			var project = Path.GetFileNameWithoutExtension( f.Path );
			var text = repo.ReadText( f.Path );
			result.TryAdd( project, text is not null && assemblyName.Match( text ) is { Success: true } m && !m.Groups[1].Value.Contains( '$' ) ? m.Groups[1].Value : project );
		}
		return result;
	}

	bool IsOwnOutput( DenyException e, Item item, Identity id )
	{
		if ( item.Full is null || !ownAssemblies.TryGetValue( e.Project, out var assembly ) ) return false;
		var name = Path.GetFileName( item.Full );
		if ( !name.StartsWith( assembly + ".", StringComparison.OrdinalIgnoreCase ) ) return false;

		var ext = Path.GetExtension( name ).ToLowerInvariant();
		var assemblyId = ext is ".dll" or ".exe" ? id : ReadIdentity( new Item( "", Path.Combine( Path.GetDirectoryName( item.Full )!, assembly + ".dll" ), 0, null, null ), null );
		return assemblyId.Company is not null && assemblyId.Product is not null
			&& Regex.IsMatch( assemblyId.Company, e.Company ) && Regex.IsMatch( assemblyId.Product, e.Product );
	}

	RuleDef? Rule( string kind ) => rules.Rules.FirstOrDefault( r => r.Kind == kind && enabled( r ) );

	sealed record Item( string Rel, string? Full, long Length, Source? Data, Func<Stream>? Open, bool Sealed = false );

	sealed class BudgetException( string message ) : Exception( message );

	public List<Finding> Run()
	{
		var findings = new List<Finding>();
		var files = Directory.EnumerateFiles( dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 } )
			.Select( full => (Full: full, Rel: Path.GetRelativePath( dir, full ).Replace( '\\', '/' )) )
			.Where( x => !devOutput.IsMatch( x.Rel ) )
			.OrderBy( x => x.Rel, StringComparer.Ordinal )
			.ToList();
		FilesChecked = files.Count;

		foreach ( var (full, rel) in files )
		{
			expanded = 0;
			listed = 0;
			bool opened = false;
			try
			{
				using var handle = File.OpenHandle( full, FileMode.Open, FileAccess.Read, FileShare.Read );
				opened = true;
				var source = new FileSource( handle, RandomAccess.GetLength( handle ) );
				Inspect( new Item( rel, full, source.Length, source, null ), 0, findings );
			}
			catch ( BudgetException e )
			{
				Opaque( rel, e.Message, findings );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				if ( !opened ) PathRules( rel, findings );
				Opaque( rel, $"could not be read: {e.Message}", findings );
			}
		}

		Notices( files.Select( f => f.Rel ).ToList(), findings );
		return RepoAuditor.Sort( findings, rules );
	}

	readonly Dictionary<string, string> shipped = new( StringComparer.OrdinalIgnoreCase );

	void Notices( List<string> files, List<Finding> findings )
	{
		var missingRule = Rule( "build-notice-missing" );
		var extraRule = Rule( "build-notice-extra" );
		var folder = ( missingRule ?? extraRule )?.Patterns.FirstOrDefault()?.TrimEnd( '/' );
		if ( folder is null || !files.Any( f => f.StartsWith( folder + "/", StringComparison.Ordinal ) ) ) return;

		var content = files.Where( f => !f.StartsWith( folder + "/", StringComparison.Ordinal ) ).ToList();
		foreach ( var c in index.Components )
		{
			if ( shipped.ContainsKey( c.Name ) ) continue;
			foreach ( var glob in c.Ships.Select( p => new Glob( p ) ) )
			{
				if ( content.FirstOrDefault( glob.IsMatch ) is { } match )
				{
					shipped[c.Name] = match;
					break;
				}
			}
		}

		var present = files.Where( f => f.StartsWith( folder + "/", StringComparison.Ordinal ) )
			.Select( f => f[( folder.Length + 1 )..].Split( '/' )[0] ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		var needed = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (name, why) in shipped.OrderBy( x => x.Key, StringComparer.OrdinalIgnoreCase ) )
		{
			var slug = index.Find( name ) is { } c ? DependencyIndex.LicenseSlug( c ) : name.ToLowerInvariant().Replace( ' ', '-' );
			needed.Add( slug );
			if ( missingRule is not null && !present.Contains( slug ) )
				findings.Add( new Finding( missingRule.Id, missingRule.Severity, $"{folder}/{slug}", 0, $"{name} ships ({why}) but its licence text isn't in the build", null ) );
		}

		if ( extraRule is null ) return;
		foreach ( var slug in present.Where( p => !needed.Contains( p ) ).Order( StringComparer.OrdinalIgnoreCase ) )
			findings.Add( new Finding( extraRule.Id, extraRule.Severity, $"{folder}/{slug}", 0, "licence text of a component the build doesn't carry", null ) );
	}

	void PathRules( string rel, List<Finding> findings )
	{
		if ( compiled is not null && compiledGlobs.FirstMatch( rel ) is { } cg )
			findings.Add( new Finding( compiled.Id, compiled.Severity, rel, 0, ( compiled.Message ?? "matches {match}" ).Replace( "{match}", cg.Pattern ), null ) );
		if ( art is not null && artGlobs.FirstMatch( rel ) is { } ag )
			findings.Add( new Finding( art.Id, art.Severity, rel, 0, ( art.Message ?? "matches {match}" ).Replace( "{match}", ag.Pattern ), null ) );
	}

	void Inspect( Item item, int depth, List<Finding> findings )
	{
		PathRules( item.Rel, findings );
		if ( item.Sealed )
		{
			if ( binaries.IsMatch( item.Rel ) ) CheckBinary( item, null, null, findings );
			return;
		}

		string? format;
		byte[] head;
		try { format = Format( head = Head( item ) ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException )
		{
			Opaque( item.Rel, $"could not be read: {e.Message}", findings );
			return;
		}

		if ( format is "7z" or "xz" or "bzip2" or "zstd" or "rar" or "cab" )
		{
			Opaque( item.Rel, $"{format} archive; the audit reads zip, tar and gzip containers, so ship its contents unpacked or in one of those", findings );
			return;
		}

		bool container = format is "zip" or "tar" or "gzip";
		bool executable = format is "PE" or "ELF" or "Mach-O" or "Java class";
		bool binary = format is not null && Executable.Contains( format ) || binaries.IsMatch( item.Rel ) && !IsGameText( item.Rel, format, head );

		if ( item.Data is null && !container && !executable )
		{
			if ( binary ) CheckBinary( item, format, null, findings );
			return;
		}

		using var unpacked = item.Data is null ? Unpack( item, item.Rel, findings ) : null;
		var data = item.Data ?? unpacked?.Source;
		if ( data is null )
		{
			if ( binary ) CheckBinary( item, format, null, findings );
			return;
		}

		switch ( format )
		{
			case "zip": Container( item, depth, "zip", findings, () => ZipEntries( item.Rel, data, findings ) ); return;
			case "tar": Container( item, depth, "tar", findings, () => TarEntries( item.Rel, data ) ); return;
			case "gzip": Gzip( item, data, depth, findings ); return;
		}

		if ( binary ) CheckBinary( item, format, data, findings );
		Payloads( item, data, depth, format, findings );
	}

	void Opaque( string rel, string message, List<Finding> findings )
	{
		if ( Rule( "build-opaque" ) is { } r ) findings.Add( new Finding( r.Id, r.Severity, rel, 0, message, null ) );
	}

	// A JSON resource may share its extension with a binary format (a game's .node resources, Node.js's addons); executables are still found by magic number.
	static bool IsGameText( string rel, string? format, byte[] head )
	{
		if ( format is not null || !rel.StartsWith( "assets/", StringComparison.Ordinal ) || head.Length == 0 || head.Contains( (byte)0 ) ) return false;
		// The head may end inside a character
		var whole = head.AsSpan( 0, Math.Max( 0, head.Length - 3 ) );
		try { _ = new System.Text.UTF8Encoding( false, true ).GetCharCount( whole ); return true; }
		catch ( System.Text.DecoderFallbackException ) { return false; }
	}

	static byte[] Head( Item item )
	{
		if ( item.Data is { } data ) return data.ReadAt( 0, HeadBytes );
		using var s = item.Open!();
		var buffer = new byte[HeadBytes];
		int n = s.ReadAtLeast( buffer, buffer.Length, throwOnEndOfStream: false );
		return buffer[..n];
	}

	void Container( Item item, int depth, string kind, List<Finding> findings, Func<IEnumerable<Item>> entries )
	{
		if ( depth >= Limits.MaxDepth )
		{
			Opaque( item.Rel, $"{kind} nested inside a nested container; the audit opens one level of nesting", findings );
			return;
		}

		try
		{
			foreach ( var entry in entries() )
			{
				if ( ++listed > Limits.MaxEntries ) throw new BudgetException( $"its containers hold more than {Limits.MaxEntries} entries; the rest of its contents cannot be audited" );
				Inspect( entry, depth + 1, findings );
			}
		}
		catch ( OpaqueException e )
		{
			Opaque( item.Rel, e.Message, findings );
		}
		catch ( Exception e ) when ( e is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException or FormatException or OverflowException or ArgumentException )
		{
			Opaque( item.Rel, $"unreadable {kind} ({e.Message}); its contents cannot be audited", findings );
		}
	}

	// Windows tools write backslashes as folder separators.
	internal static string EntryName( string name )
	{
		var n = name.Replace( '\\', '/' );
		return string.Join( '/', n.Split( '/' ).Where( p => p.Length > 0 && p != "." ) );
	}

	IEnumerable<Item> ZipEntries( string rel, Source data, List<Finding> findings )
	{
		using var zip = new ZipArchive( data.Open(), ZipArchiveMode.Read, leaveOpen: false );
		foreach ( var entry in zip.Entries )
		{
			var name = EntryName( entry.FullName );
			if ( name.Length == 0 || entry.FullName.EndsWith( '/' ) || entry.FullName.EndsWith( '\\' ) ) continue;
			if ( entry.IsEncrypted )
			{
				Opaque( $"{rel}!/{name}", "encrypted zip entry; its contents cannot be audited, only its name", findings );
				yield return new Item( $"{rel}!/{name}", null, entry.Length, null, null, Sealed: true );
				continue;
			}
			var e = entry;
			yield return new Item( $"{rel}!/{name}", null, entry.Length, null, () => e.Open() );
		}
	}

	static IEnumerable<Item> TarEntries( string rel, Source data )
	{
		using var stream = data.Open();
		using var reader = new TarReader( stream, leaveOpen: true );
		while ( reader.GetNextEntry( copyData: false ) is { } entry )
		{
			var name = EntryName( entry.Name );
			if ( name.Length == 0 ) continue;
			switch ( entry.EntryType )
			{
				case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
					if ( entry.DataOffset < 0 || entry.DataOffset > data.Length - entry.Length ) throw new InvalidDataException( $"{name} lies outside the archive" );
					yield return new Item( $"{rel}!/{name}", null, entry.Length, data.Slice( entry.DataOffset, entry.Length ), null );
					break;
				case TarEntryType.SymbolicLink or TarEntryType.HardLink:
					yield return new Item( $"{rel}!/{name}", null, 0, null, null, Sealed: true );
					break;
			}
		}
	}

	static IEnumerable<Item> BundleEntries( string rel, Source data, DotnetBundle.Manifest manifest )
	{
		foreach ( var e in manifest.Entries )
		{
			var name = EntryName( e.Path );
			if ( name.Length == 0 ) continue;
			if ( e.CompressedSize > 0 )
			{
				var stored = data.Slice( e.Offset, e.CompressedSize );
				yield return new Item( $"{rel}!/{name}", null, e.Size, null, () => new DeflateStream( stored.Open(), CompressionMode.Decompress ) );
			}
			else
			{
				yield return new Item( $"{rel}!/{name}", null, e.Size, data.Slice( e.Offset, e.Size ), null );
			}
		}
	}

	void Gzip( Item item, Source data, int depth, List<Finding> findings )
	{
		if ( depth >= Limits.MaxDepth )
		{
			Opaque( item.Rel, "gzip nested inside a nested container; the audit opens one level of nesting", findings );
			return;
		}

		var inner = new Item( $"{item.Rel}!/{GzipName( item.Rel, data )}", null, -1, null, () => new GZipStream( data.Open(), CompressionMode.Decompress ) );
		using var unpacked = Unpack( inner, item.Rel, findings );
		if ( unpacked is null ) return;
		var content = unpacked.Source;

		// GZipStream stops quietly where a truncated stream ends; the trailer's size field (the length mod 2^32) catches that.
		if ( data.Length < 18 || data.UInt32( data.Length - 4 ) != (uint)content.Length )
		{
			Opaque( item.Rel, "truncated or corrupt gzip, or one of several gzip members, which the audit does not read; its contents cannot be audited", findings );
			return;
		}

		if ( Format( content.ReadAt( 0, HeadBytes ) ) == "tar" )
			Container( item, depth, "tar", findings, () => TarEntries( item.Rel, content ) );
		else
			Inspect( inner with { Length = content.Length, Data = content, Open = null }, depth + 1, findings );
	}

	static string GzipName( string rel, Source data )
	{
		var head = data.ReadAt( 0, 1024 );
		if ( head.Length > 10 && ( head[3] & 0x08 ) != 0 )
		{
			int i = 10;
			if ( ( head[3] & 0x04 ) != 0 && head.Length > 12 ) i += 2 + BinaryPrimitives.ReadUInt16LittleEndian( head.AsSpan( 10 ) );
			int end = i < head.Length ? Array.IndexOf( head, (byte)0, i ) : -1;
			if ( end > i ) return EntryName( System.Text.Encoding.Latin1.GetString( head, i, end - i ) ) is { Length: > 0 } stored ? stored : "data";
		}
		var name = rel[( rel.LastIndexOf( '/' ) + 1 )..];
		if ( name.EndsWith( ".tgz", StringComparison.OrdinalIgnoreCase ) ) return name[..^4] + ".tar";
		return name.EndsWith( ".gz", StringComparison.OrdinalIgnoreCase ) && name.Length > 3 ? name[..^3] : name + ".data";
	}

	void Payloads( Item item, Source data, int depth, string? format, List<Finding> findings )
	{
		var found = new List<(long Start, long End, string Kind, Func<IEnumerable<Item>> Entries)>();
		void Zip( (long Start, long End) z ) =>
			found.Add( (z.Start, z.End, "zip", () => ZipEntries( item.Rel, data.Slice( z.Start, z.End - z.Start ), findings )) );
		try
		{
			if ( ZipLocator.Find( data ) is { } tail ) Zip( tail );

			if ( format is "PE" or "ELF" or "Mach-O" or "Java class" )
			{
				var image = ExecutableImage.Read( data, format );
				var hits = Scan.Find( data, 4096, DotnetBundle.Signature, "ustar"u8.ToArray(), ZipLocator.EndRecordMagic );
				try
				{
					// Only a native app host carries a bundle; a .NET assembly that holds the signature as data (Sentry's does) is none.
					if ( image is not { Managed: true } && DotnetBundle.Find( data, hits[0], Limits.MaxEntries ) is { } bundle )
						found.Add( (bundle.Start, bundle.End, ".NET single-file bundle", () => BundleEntries( item.Rel, data, bundle )) );
				}
				catch ( OpaqueException e )
				{
					Opaque( item.Rel, e.Message, findings );
				}

				long tarEnd = -1;
				foreach ( long magic in hits[1] )
				{
					long at = magic - TarLocator.MagicOffset;
					if ( at < tarEnd || !TarLocator.IsHeader( data, at ) ) continue;
					long end = tarEnd = TarLocator.End( data, at, Limits.MaxEntries );
					found.Add( (at, end, "tar", () => TarEntries( item.Rel, data.Slice( at, end - at ) )) );
				}

				// After the image of a PE or ELF file (all of it when its headers do not hold together); not in a Mach-O file, whose
				// image the audit does not read.
				if ( format is "PE" or "ELF" )
				{
					long overlay = image?.End ?? 0;
					foreach ( long eocd in hits[2].Where( p => p >= overlay ) )
						if ( ZipLocator.At( data, eocd ) is { } z ) Zip( z );
				}
			}

			var claimed = new List<(long Start, long End)>();
			foreach ( var c in found.OrderBy( c => c.Start ).ThenByDescending( c => c.End ) )
			{
				if ( claimed.Any( t => c.Start < t.End && c.End > t.Start ) ) continue;
				claimed.Add( (c.Start, c.End) );
				Container( item, depth, c.Kind, findings, c.Entries );
			}
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			Opaque( item.Rel, $"could not be read: {e.Message}", findings );
		}
	}

	static string Size( long bytes ) => bytes >= 1 << 20 ? $"{bytes / (double)( 1 << 20 ):0.#} MiB" : $"{bytes} bytes";

	// Bytes are counted as they unpack, so a size the container misstates does not get past the bounds.
	Unpacked? Unpack( Item item, string reportAs, List<Finding> findings )
	{
		// A size the container states is given (exactly, where rounding would make it read as the bound); unpacking past the bound
		// leaves the real size unknown, so then only the bound is.
		string limit = Size( Limits.MaxEntryBytes );
		const string Rest = "the audit unpacks to look inside; its contents cannot be audited";
		if ( item.Length > Limits.MaxEntryBytes )
		{
			Opaque( reportAs, Size( item.Length ) != limit ? $"{Size( item.Length )} unpacked, more than the {limit} {Rest}"
				: $"{item.Length:N0} bytes unpacked, more than the {Limits.MaxEntryBytes:N0} bytes {Rest}", findings );
			return null;
		}

		var buffer = ArrayPool<byte>.Shared.Rent( 1 << 20 );
		SafeFileHandle? temp = null;
		try
		{
			using var input = item.Open!();
			var memory = new byte[(int)Math.Clamp( item.Length, 0, Limits.MemoryBytes )];
			long total = 0;
			int n;
			while ( ( n = input.Read( buffer ) ) > 0 )
			{
				if ( total + n > Limits.MaxEntryBytes )
				{
					Opaque( reportAs, $"unpacks to more than the {limit} {Rest}", findings );
					return null;
				}
				expanded += n;
				if ( expanded > Limits.MaxExpandedBytes )
					throw new BudgetException( $"its containers unpack to more than {Size( Limits.MaxExpandedBytes )}; the rest of its contents cannot be audited" );

				if ( temp is null && total + n > Limits.MemoryBytes )
				{
					// Windows deletes a delete-on-close file when the process ends however it ends; elsewhere that happens only on dispose,
					// so the name is unlinked at once and the open handle keeps the data.
					var path = Path.Combine( Path.GetTempPath(), $"frtbox-audit-{Guid.NewGuid():N}.tmp" );
					temp = File.OpenHandle( path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose );
					if ( !OperatingSystem.IsWindows() ) File.Delete( path );
					RandomAccess.Write( temp, memory.AsSpan( 0, (int)total ), 0 );
					memory = [];
				}
				if ( temp is not null ) RandomAccess.Write( temp, buffer.AsSpan( 0, n ), total );
				else
				{
					if ( total + n > memory.Length ) Array.Resize( ref memory, (int)Math.Min( Limits.MemoryBytes, Math.Max( total + n, memory.Length * 2L ) ) );
					buffer.AsSpan( 0, n ).CopyTo( memory.AsSpan( (int)total ) );
				}
				total += n;
			}

			if ( temp is null ) return new Unpacked( new ArraySource( memory, (int)total ), null );
			var file = new Unpacked( new FileSource( temp, total ), temp );
			temp = null;
			return file;
		}
		catch ( Exception e ) when ( e is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException )
		{
			Opaque( reportAs, $"could not be unpacked ({e.Message}); its contents cannot be audited", findings );
			return null;
		}
		finally
		{
			temp?.Dispose();
			ArrayPool<byte>.Shared.Return( buffer );
		}
	}

	public static string? Format( ReadOnlySpan<byte> head )
	{
		static bool At( ReadOnlySpan<byte> h, ReadOnlySpan<byte> magic, int offset = 0 ) => h.Length >= offset + magic.Length && h.Slice( offset, magic.Length ).SequenceEqual( magic );

		// A PE file is "MZ" plus a pointer at 0x3C to "PE\0\0"; text that happens to start with "MZ" is not one.
		if ( At( head, "MZ"u8 ) && head.Length >= 0x40 )
		{
			int peOffset = BinaryPrimitives.ReadInt32LittleEndian( head[0x3C..] );
			if ( peOffset >= 0x40 && At( head, "PE\0\0"u8, peOffset ) ) return "PE";
		}
		if ( At( head, [0x7F, (byte)'E', (byte)'L', (byte)'F'] ) ) return "ELF";
		if ( head.Length >= 4 )
		{
			uint be = BinaryPrimitives.ReadUInt32BigEndian( head );
			if ( be is 0xFEEDFACE or 0xFEEDFACF or 0xCEFAEDFE or 0xCFFAEDFE or 0xBEBAFECA ) return "Mach-O";
			if ( be == 0xCAFEBABE ) return "Java class"; // also a fat Mach-O; a binary either way
		}
		if ( At( head, "!<arch>\n"u8 ) ) return "ar";
		if ( At( head, "Microsoft C/C++ MSF 7.00"u8 ) || At( head, "BSJB"u8 ) ) return "PDB";
		if ( At( head, "\0asm"u8 ) ) return "wasm";
		if ( At( head, "PK\x03\x04"u8 ) || At( head, "PK\x05\x06"u8 ) || At( head, "PK\x07\x08"u8 ) ) return "zip";
		if ( At( head, [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C] ) ) return "7z";
		if ( At( head, [0x1F, 0x8B] ) ) return "gzip";
		if ( At( head, [0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0x00] ) ) return "xz";
		if ( At( head, "BZh"u8 ) ) return "bzip2";
		if ( At( head, [0x28, 0xB5, 0x2F, 0xFD] ) ) return "zstd";
		if ( At( head, "Rar!"u8 ) ) return "rar";
		if ( At( head, "MSCF"u8 ) ) return "cab";
		// POSIX and GNU tar put "ustar" in the first header; a tar has no magic number at offset 0.
		if ( At( head, "ustar"u8, 257 ) ) return "tar";
		return null;
	}

	sealed record Identity( string? Format, string? Company, string? Product, string? Version, string? OriginalName );

	static Identity ReadIdentity( Item item, string? format )
	{
		if ( item.Full is null ) return new Identity( format, null, null, null, null );
		try
		{
			var v = FileVersionInfo.GetVersionInfo( item.Full );
			static string? N( string? s ) => string.IsNullOrWhiteSpace( s ) ? null : s.Trim();
			return new Identity( format, N( v.CompanyName ), N( v.ProductName ), N( v.FileVersion ), N( v.OriginalFilename ) );
		}
		catch ( Exception )
		{
			return new Identity( format, null, null, null, null );
		}
	}

	string? Sha256( Item item, Source? data )
	{
		if ( ( data ?? item.Data ) is { } d )
		{
			using var s = d.Open();
			return Convert.ToHexStringLower( SHA256.HashData( s ) );
		}
		if ( item.Open is null ) return null;

		using var input = item.Open();
		using var hash = IncrementalHash.CreateHash( HashAlgorithmName.SHA256 );
		var buffer = ArrayPool<byte>.Shared.Rent( 1 << 16 );
		try
		{
			int n;
			while ( ( n = input.Read( buffer ) ) > 0 )
			{
				expanded += n;
				if ( expanded > Limits.MaxExpandedBytes )
					throw new BudgetException( $"its containers unpack to more than {Size( Limits.MaxExpandedBytes )}; the rest of its contents cannot be audited" );
				hash.AppendData( buffer, 0, n );
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return( buffer );
		}
		return Convert.ToHexStringLower( hash.GetHashAndReset() );
	}

	static string Evidence( Identity id, string? hash )
	{
		var parts = new List<string>();
		if ( id.Format is not null ) parts.Add( $"format={id.Format}" );
		if ( id.Company is not null ) parts.Add( $"company={id.Company}" );
		if ( id.Product is not null ) parts.Add( $"product={id.Product}" );
		if ( id.Version is not null ) parts.Add( $"version={id.Version}" );
		if ( id.OriginalName is not null ) parts.Add( $"original={id.OriginalName}" );
		if ( hash is not null ) parts.Add( $"sha256={hash}" );
		return parts.Count == 0 ? "no version resource" : string.Join( ", ", parts );
	}

	bool IsOwn( string name )
	{
		if ( own.Contains( name ) ) return true;
		var ext = Path.GetExtension( name ).ToLowerInvariant();
		return ext is ".dll" or ".exe" or ".so" or ".dylib" or ".pdb" && own.Contains( Stem( name ) );
	}

	static string Stem( string name )
	{
		var so = Regex.Match( name, @"\.so(\.|$)", RegexOptions.IgnoreCase );
		return so.Success ? name[..so.Index] : Path.GetFileNameWithoutExtension( name );
	}

	void CheckBinary( Item item, string? format, Source? data, List<Finding> findings )
	{
		var id = ReadIdentity( item, format );
		var rel = item.Rel;
		var name = rel[( rel.LastIndexOf( '/' ) + 1 )..];

		// Steamworks redistributables come first: they are Valve binaries, so the company deny entry would catch them.
		foreach ( var (a, globs) in allow.Where( x => x.Entry.Kind == "steamworks" ) )
		{
			if ( !globs.IsMatch( rel ) ) continue;
			CheckAllowed( a, item, data, id, findings );
			return;
		}

		// One of our binaries under another product's name passes on its version resource before the deny list, which holds
		// some of those names: our Qt glue is toolframework2, the module tools.def names. Unverified, the name decides below.
		foreach ( var (a, globs) in allow.Where( x => x.Entry.Kind == "forwarder" ) )
		{
			if ( !globs.IsMatch( rel ) || !IsForwarder( a, item, id ) ) continue;
			CheckAllowed( a, item, data, id, findings );
			return;
		}

		foreach ( var (d, globs) in deny )
		{
			bool byName = globs.IsMatch( rel );
			bool byCompany = d.Company is not null && id.Company is not null && Regex.IsMatch( id.Company, d.Company, RegexOptions.IgnoreCase );
			if ( !byName && !byCompany ) continue;
			if ( !byCompany && d.Except.Any( e => IsOwnOutput( e, item, id ) ) ) continue;
			if ( Rule( "build-denied" ) is { } r )
				findings.Add( new Finding( r.Id, r.Severity, rel, 0, d.Reason, Evidence( id, Sha256( item, data ) ) ) );
			return;
		}

		foreach ( var (a, globs) in allow )
		{
			if ( a.Kind == "steamworks" || !globs.IsMatch( rel ) ) continue;
			if ( a.Kind == "own" && !IsOwn( name ) ) continue;
			if ( a.Kind == "game" && !IsGame( a, item, id ) ) continue;
			if ( a.Kind == "game-code" && !IsAssembly( item, id ) ) continue;
			// A forwarder's name is s&box's too (and Sbox.csproj makes "sbox" one of our project names), so a file under it
			// that is not verifiably ours stops here rather than passing as our own by name
			if ( a.Kind == "forwarder" && !IsForwarder( a, item, id ) )
			{
				if ( Rule( "build-unlisted" ) is { } fr )
					findings.Add( new Finding( fr.Id, fr.Severity, rel, 0, "binary under the name of one of ours without f&rtbox's version resource", Evidence( id, Sha256( item, data ) ) ) );
				return;
			}
			// A company requirement narrows a broad name glob; it can only be checked on PE files on disk, which carry version resources.
			if ( a.Company is not null && id.Format == "PE" && item.Full is not null && ( id.Company is null || !Regex.IsMatch( id.Company, a.Company, RegexOptions.IgnoreCase ) ) ) continue;
			CheckAllowed( a, item, data, id, findings );
			return;
		}

		if ( Rule( "build-unlisted" ) is { } ur )
			findings.Add( new Finding( ur.Id, ur.Severity, rel, 0, "binary is not on the build allowlist", Evidence( id, Sha256( item, data ) ) ) );
	}

	// The apphost's path is relative to it, so only one at the build's root is the game.
	static bool IsGame( AllowEntry a, Item item, Identity id )
	{
		if ( id.Format != "PE" || item.Full is null || item.Rel.Contains( '/' ) || item.Length > 64 << 20 ) return false;
		var root = item.Full[..^item.Rel.Length];
		if ( !File.Exists( Path.Combine( root, a.Launches! ) ) ) return false;
		var path = System.Text.Encoding.UTF8.GetBytes( a.Launches!.Replace( '/', '\\' ) + "\0" );
		try { return File.ReadAllBytes( item.Full ).AsSpan().IndexOf( path ) >= 0; }
		catch ( IOException ) { return false; }
	}

	static bool IsAssembly( Item item, Identity id )
	{
		if ( id.Format != "PE" || item.Full is null ) return false;
		try
		{
			using var pe = new System.Reflection.PortableExecutable.PEReader( File.OpenRead( item.Full ) );
			return pe.HasMetadata && System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader( pe ).IsAssembly;
		}
		catch ( Exception e ) when ( e is IOException or BadImageFormatException or InvalidOperationException ) { return false; }
	}

	static bool IsForwarder( AllowEntry a, Item item, Identity id ) =>
		id.Format == "PE" && item.Full is not null
		&& id.Company is not null && Regex.IsMatch( id.Company, a.Company!, RegexOptions.IgnoreCase )
		&& id.Product is not null && Regex.IsMatch( id.Product, a.Product!, RegexOptions.IgnoreCase );

	void CheckAllowed( AllowEntry a, Item item, Source? data, Identity id, List<Finding> findings )
	{
		if ( a.Kind == "component" && a.Component is not null ) shipped.TryAdd( a.Component, item.Rel );
		if ( a.Kind == "steamworks" ) foreach ( var c in rules.SteamworksComponents.Where( c => index.Find( c ) is not null ) ) shipped.TryAdd( c, item.Rel );

		if ( a.Sha256.Count > 0 && Rule( "build-hash" ) is { } hr )
		{
			var hash = Sha256( item, data );
			if ( hash is null || !a.Sha256.Contains( hash, StringComparer.OrdinalIgnoreCase ) )
				findings.Add( new Finding( hr.Id, hr.Severity, item.Rel, 0, $"hash is not one of the {a.Sha256.Count} pinned for this entry", Evidence( id, hash ) ) );
		}

		if ( a.Kind == "component" && Rule( "build-component" ) is { } cr )
		{
			var c = a.Component is null ? null : index.Find( a.Component );
			if ( c is null )
				findings.Add( new Finding( cr.Id, cr.Severity, item.Rel, 0, $"maps to component '{a.Component}', which dependency_index.json does not list", Evidence( id, null ) ) );
			else if ( !rules.IsOpenLicense( c.License ) && !rules.SteamworksComponents.Contains( c.Name, StringComparer.OrdinalIgnoreCase ) )
				findings.Add( new Finding( cr.Id, cr.Severity, item.Rel, 0, $"maps to component '{c.Name}', licensed '{c.License}', which is not open", Evidence( id, null ) ) );
		}
	}
}

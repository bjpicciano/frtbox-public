using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Frtbox.Audit.Tests;

// Each container is built here from its documented format, so no binary is committed.
[TestClass]
public class ContainerTests
{
	static readonly RuleSet Shipped = RuleSet.Load( Path.Combine( FindRoot(), "engine", "Tools", "FrtboxAudit", "rules.json" ) );
	static readonly DependencyIndex Index = DependencyIndex.Parse( """{ "Components": [ { "Name": "dotnet", "License": "MIT" } ] }""" );

	static string FindRoot()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
			if ( File.Exists( Path.Combine( dir.FullName, "engine", "Tools", "FrtboxAudit", "rules.json" ) ) ) return dir.FullName;
		throw new DirectoryNotFoundException();
	}

	static readonly byte[] Pe = CoverageTests.Pe, Elf = CoverageTests.Elf, MachO = CoverageTests.MachO;
	static readonly byte[] Text = "{ \"x\": 1 }"u8.ToArray();

	static List<string> Audit( Dictionary<string, byte[]> files, string[] own, BuildAuditor.AuditLimits? limits = null ) =>
		AuditFindings( files, own, limits ).Select( x => $"{x.RuleId} {x.Path}" ).ToList();

	static List<Finding> AuditFindings( Dictionary<string, byte[]> files, string[] own, BuildAuditor.AuditLimits? limits = null )
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-test-" ).FullName;
		try
		{
			foreach ( var (rel, bytes) in files )
			{
				var full = Path.Combine( dir, rel );
				Directory.CreateDirectory( Path.GetDirectoryName( full )! );
				File.WriteAllBytes( full, bytes );
			}
			return new BuildAuditor( Shipped, dir, Index, own ) { Limits = limits ?? new() }.Run();
		}
		finally
		{
			Directory.Delete( dir, true );
		}
	}

	static void AssertFindings( string[] expected, List<string> found ) => CollectionAssert.AreEquivalent( expected, found, string.Join( "\n", found ) );

	static byte[] Concat( params byte[][] parts ) => parts.SelectMany( p => p ).ToArray();


	// Format 6 as dotnet/runtime's bundler writes it (src/installer/managed/Microsoft.NET.HostModel/Bundle).
	static byte[] Bundle( long? markerOffset, params (string Path, byte[] Data, bool Compress)[] files )
	{
		using var ms = new MemoryStream();
		using var w = new BinaryWriter( ms, Encoding.UTF8, leaveOpen: true );
		w.Write( Pe );
		w.Write( new byte[40] );
		long marker = ms.Position;
		w.Write( 0L );
		w.Write( Convert.FromHexString( "8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae" ) );
		w.Write( new byte[40] );

		var entries = new List<(long Offset, long Size, long Compressed, string Path)>();
		foreach ( var (path, data, compress) in files )
		{
			while ( ms.Position % 16 != 0 ) w.Write( (byte)0 );
			long offset = ms.Position;
			if ( compress )
			{
				using ( var d = new DeflateStream( ms, CompressionLevel.Optimal, leaveOpen: true ) ) d.Write( data );
				entries.Add( (offset, data.Length, ms.Position - offset, path) );
			}
			else
			{
				w.Write( data );
				entries.Add( (offset, data.Length, 0, path) );
			}
		}

		long header = ms.Position;
		w.Write( 6u );
		w.Write( 0u );
		w.Write( entries.Count );
		w.Write( "4aBcDeFgHiJk" );
		w.Write( 0L ); w.Write( 0L ); w.Write( 0L ); w.Write( 0L ); w.Write( 0UL );
		foreach ( var e in entries )
		{
			w.Write( e.Offset );
			w.Write( e.Size );
			w.Write( e.Compressed );
			w.Write( (byte)( e.Path.EndsWith( ".dll" ) ? 1 : 2 ) );
			w.Write( e.Path );
		}
		w.Flush();
		var bytes = ms.ToArray();
		BitConverter.TryWriteBytes( bytes.AsSpan( (int)marker ), markerOffset ?? header );
		return bytes;
	}

	[TestMethod]
	public void SingleFileBundlesAreAuditedByTheirManifest()
	{
		var files = new Dictionary<string, byte[]>
		{
			// Named after one of our projects, so the app host itself passes; what it carries must not.
			["FrtboxAudit.exe"] = Bundle( null,
				("FrtboxAudit.dll", Pe, false), ("engine2.dll", Pe, false), ("FrtboxAudit.deps.json", Text, false),
				("runtimes/linux-x64/native/libtier0.so", Elf, true), ("models\\citizen\\citizen.vmdl", Text, false) ),
			["Broken.exe"] = Bundle( Pe.Length, ("engine2.dll", Pe, false) ),
			["Plain.exe"] = Bundle( 0, ("engine2.dll", Pe, false) )[..( Pe.Length + 120 )],
			["Wild.exe"] = Bundle( 1L << 40, ("engine2.dll", Pe, false) ),
		};
		AssertFindings(
		[
			"build.denied-binary FrtboxAudit.exe!/engine2.dll",
			"build.denied-binary FrtboxAudit.exe!/runtimes/linux-x64/native/libtier0.so",
			"build.facepunch-art FrtboxAudit.exe!/models/citizen/citizen.vmdl",
			"build.opaque-container Broken.exe",
			"build.opaque-container Wild.exe",
		], Audit( files, ["FrtboxAudit", "Broken", "Plain", "Wild"] ) );
	}

	// Sentry.dll holds the bundle signature as data; only a native PE can carry a bundle.
	[TestMethod]
	public void ABundleMarkerInAManagedAssemblyIsNotABundle()
	{
		var marker = new byte[40];
		BitConverter.TryWriteBytes( marker, 1L << 40 );
		Convert.FromHexString( "8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae" ).CopyTo( marker, 8 );
		byte[] native = PeWithSections( [(".text", Signature( 600 ))], marker );
		byte[] managed = (byte[])native.Clone();
		// PE32+ optional header at 0x58: 16 data directories, and directory 14 (the CLI header) given an address and a size.
		BitConverter.TryWriteBytes( managed.AsSpan( 0x58 + 108 ), 16u );
		BitConverter.TryWriteBytes( managed.AsSpan( 0x58 + 112 + 14 * 8 ), 0x2008u );
		BitConverter.TryWriteBytes( managed.AsSpan( 0x58 + 112 + 14 * 8 + 4 ), 0x48u );

		var files = new Dictionary<string, byte[]> { ["Managed.dll"] = managed, ["Native.exe"] = native };
		AssertFindings( ["build.opaque-container Native.exe"], Audit( files, ["Managed", "Native"] ) );
	}


	[TestMethod]
	public void ZipsAndTarsAppendedToExecutablesAreAudited()
	{
		var payload = CoverageTests.Zip( ("win64/engine2.dll", Pe), ("readme.txt", Text) );
		var files = new Dictionary<string, byte[]>
		{
			["Sandbox.Engine.exe"] = Concat( Pe, payload ),
			["Sandbox.Engine"] = Concat( Elf, new byte[100], payload ),
			["Sandbox.Engine.dylib"] = Concat( MachO, payload ),
			["Sandbox.Tools.dll"] = Concat( Pe, payload, new byte[64] ),
			["Frtbox.Tools.exe"] = Concat( Pe, new byte[3], Tar( ("win64/engine2.dll", Pe), ("models/citizen/citizen.vmdl", Text) ) ),
			["Frtbox.Tools"] = Concat( Elf, Tar( ("lib/libtier0.so", Elf) ) ),
		};
		AssertFindings(
		[
			"build.denied-binary Sandbox.Engine.exe!/win64/engine2.dll",
			"build.denied-binary Sandbox.Engine!/win64/engine2.dll",
			"build.denied-binary Sandbox.Engine.dylib!/win64/engine2.dll",
			"build.denied-binary Sandbox.Tools.dll!/win64/engine2.dll",
			"build.denied-binary Frtbox.Tools.exe!/win64/engine2.dll",
			"build.facepunch-art Frtbox.Tools.exe!/models/citizen/citizen.vmdl",
			"build.denied-binary Frtbox.Tools!/lib/libtier0.so",
		], Audit( files, ["Sandbox.Engine", "Sandbox.Tools", "Frtbox.Tools"] ) );
	}

	static byte[] PeWithSections( (string Name, byte[] Data)[] sections, byte[] overlay )
	{
		const int lfanew = 0x40, optional = 0xF0, table = lfanew + 24 + optional;
		static int Align( int n ) => ( n + 0x1FF ) & ~0x1FF;
		var layout = new List<(int At, int Size)>();
		int at = Align( table + 40 * sections.Length );
		foreach ( var (_, data) in sections ) { layout.Add( (at, Align( data.Length )) ); at += Align( data.Length ); }

		var b = new byte[at + overlay.Length];
		"MZ"u8.CopyTo( b );
		BitConverter.TryWriteBytes( b.AsSpan( 0x3C ), lfanew );
		"PE\0\0"u8.CopyTo( b.AsSpan( lfanew ) );
		BitConverter.TryWriteBytes( b.AsSpan( lfanew + 4 ), (ushort)0x8664 );
		BitConverter.TryWriteBytes( b.AsSpan( lfanew + 6 ), (ushort)sections.Length );
		BitConverter.TryWriteBytes( b.AsSpan( lfanew + 20 ), (ushort)optional );
		BitConverter.TryWriteBytes( b.AsSpan( lfanew + 24 ), (ushort)0x20B );
		for ( int i = 0; i < sections.Length; i++ )
		{
			var h = b.AsSpan( table + 40 * i );
			Encoding.ASCII.GetBytes( sections[i].Name ).CopyTo( h );
			BitConverter.TryWriteBytes( h[8..], sections[i].Data.Length );
			BitConverter.TryWriteBytes( h[16..], layout[i].Size );
			BitConverter.TryWriteBytes( h[20..], layout[i].At );
			sections[i].Data.CopyTo( b.AsSpan( layout[i].At ) );
		}
		overlay.CopyTo( b.AsSpan( at ) );
		return b;
	}

	static byte[] ElfWithSections( (string Name, byte[] Data)[] sections, byte[] overlay )
	{
		using var ms = new MemoryStream();
		using var w = new BinaryWriter( ms );
		w.Write( new byte[64] );
		var placed = new List<(long At, int Size)>();
		foreach ( var (_, data) in sections ) { placed.Add( (ms.Position, data.Length) ); w.Write( data ); }
		var names = new List<int>();
		long strtab = ms.Position;
		w.Write( (byte)0 );
		foreach ( var name in sections.Select( s => s.Name ).Append( ".shstrtab" ) )
		{
			names.Add( (int)( ms.Position - strtab ) );
			w.Write( Encoding.ASCII.GetBytes( name ) );
			w.Write( (byte)0 );
		}
		long strtabSize = ms.Position - strtab;
		while ( ms.Position % 8 != 0 ) w.Write( (byte)0 );
		long shoff = ms.Position;
		void Header( int name, uint type, long offset, long size ) { w.Write( name ); w.Write( type ); w.Write( 0L ); w.Write( 0L ); w.Write( offset ); w.Write( size ); w.Write( new byte[24] ); }
		Header( 0, 0, 0, 0 );
		for ( int i = 0; i < sections.Length; i++ ) Header( names[i], 1, placed[i].At, placed[i].Size );
		Header( names[^1], 3, strtab, strtabSize );
		w.Write( overlay );
		w.Flush();

		var b = ms.ToArray();
		new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1 }.CopyTo( b, 0 );
		BitConverter.TryWriteBytes( b.AsSpan( 0x10 ), (ushort)2 );
		BitConverter.TryWriteBytes( b.AsSpan( 0x12 ), (ushort)0x3E );
		BitConverter.TryWriteBytes( b.AsSpan( 0x14 ), 1 );
		BitConverter.TryWriteBytes( b.AsSpan( 0x28 ), shoff );
		BitConverter.TryWriteBytes( b.AsSpan( 0x34 ), (ushort)64 );
		BitConverter.TryWriteBytes( b.AsSpan( 0x3A ), (ushort)64 );
		BitConverter.TryWriteBytes( b.AsSpan( 0x3C ), (ushort)( sections.Length + 2 ) );
		BitConverter.TryWriteBytes( b.AsSpan( 0x3E ), (ushort)( sections.Length + 1 ) );
		return b;
	}

	static byte[] Signature( int size ) => Enumerable.Range( 0, size ).Select( i => (byte)( i * 7 % 251 ) ).ToArray();

	[TestMethod]
	public void EveryContainerAfterTheImageIsFound()
	{
		var code = new byte[4096];
		var filler = Enumerable.Repeat( (byte)'A', 100_000 ).ToArray();
		var zip = CoverageTests.Zip( ("win64/tier0.dll", Pe) );
		var files = new Dictionary<string, byte[]>
		{
			["Two.exe"] = PeWithSections( [(".text", code)], Concat( Tar( ("win64/engine2.dll", Pe) ), zip ) ),
			["Padded.exe"] = PeWithSections( [(".text", code)], Concat( zip, filler ) ),
			["Padded"] = ElfWithSections( [(".text", code)], Concat( zip, filler ) ),
		};
		AssertFindings(
		[
			"build.denied-binary Two.exe!/win64/engine2.dll",
			"build.denied-binary Two.exe!/win64/tier0.dll",
			"build.denied-binary Padded.exe!/win64/tier0.dll",
			"build.denied-binary Padded!/win64/tier0.dll",
		], Audit( files, ["Two", "Padded"] ) );
	}


	static byte[] Tar( params (string Name, byte[] Data)[] files )
	{
		using var ms = new MemoryStream();
		using ( var w = new TarWriter( ms, TarEntryFormat.Pax, leaveOpen: true ) )
			foreach ( var (name, data) in files )
				w.WriteEntry( new PaxTarEntry( TarEntryType.RegularFile, name ) { DataStream = new MemoryStream( data ) } );
		return ms.ToArray();
	}

	static byte[] Gzip( byte[] data )
	{
		using var ms = new MemoryStream();
		using ( var g = new GZipStream( ms, CompressionLevel.Optimal, leaveOpen: true ) ) g.Write( data );
		return ms.ToArray();
	}

	[TestMethod]
	public void TarIsAuditedWhateverItsNameAndInsideGzip()
	{
		var tar = Tar( ("win64/engine2.dll", Pe), ("models/citizen/citizen.vmdl", Text), ("readme.txt", Text) );
		var files = new Dictionary<string, byte[]>
		{
			["natives.tar"] = tar,
			["natives"] = tar,
			["natives.tar.gz"] = Gzip( tar ),
			["engine2.dll.gz"] = Gzip( Pe ),
			["nested.zip"] = CoverageTests.Zip( ("linux.tgz", Gzip( tar )) ),
			["deep.zip"] = CoverageTests.Zip( ("a.zip", CoverageTests.Zip( ("b.tar", tar) )) ),
		};
		AssertFindings(
		[
			"build.denied-binary natives.tar!/win64/engine2.dll",
			"build.facepunch-art natives.tar!/models/citizen/citizen.vmdl",
			"build.denied-binary natives!/win64/engine2.dll",
			"build.facepunch-art natives!/models/citizen/citizen.vmdl",
			"build.denied-binary natives.tar.gz!/win64/engine2.dll",
			"build.facepunch-art natives.tar.gz!/models/citizen/citizen.vmdl",
			"build.denied-binary engine2.dll.gz!/engine2.dll",
			"build.denied-binary nested.zip!/linux.tgz!/win64/engine2.dll",
			"build.facepunch-art nested.zip!/linux.tgz!/models/citizen/citizen.vmdl",
			"build.opaque-container deep.zip!/a.zip!/b.tar",
		], Audit( files, [] ) );
	}


	[TestMethod]
	public void BackslashesInEntryNamesAreFolders()
	{
		var files = new Dictionary<string, byte[]>
		{
			["slashes.zip"] = CoverageTests.Zip( ("models\\citizen\\citizen.vmdl", Text), ("win64\\engine2.dll", Pe), ("\\core\\x.vmdl_c", Text) ),
		};
		AssertFindings(
		[
			"build.facepunch-art slashes.zip!/models/citizen/citizen.vmdl",
			"build.denied-binary slashes.zip!/win64/engine2.dll",
			"build.compiled-asset slashes.zip!/core/x.vmdl_c",
		], Audit( files, [] ) );
	}


	const int MiB = 1 << 20;

	static byte[] BigPe( int size )
	{
		var b = new byte[size];
		Pe.CopyTo( b, 0 );
		return b;
	}

	static byte[] Deflated( params (string Name, byte[] Data)[] entries )
	{
		using var ms = new MemoryStream();
		using ( var zip = new ZipArchive( ms, ZipArchiveMode.Create, leaveOpen: true ) )
		{
			foreach ( var (name, data) in entries )
			{
				using var s = zip.CreateEntry( name, CompressionLevel.Optimal ).Open();
				s.Write( data );
			}
		}
		return ms.ToArray();
	}

	[TestMethod]
	public void EntriesLargerThanTheUnpackBoundAreReported()
	{
		var limits = new BuildAuditor.AuditLimits { MaxEntryBytes = 1 * MiB };
		var files = new Dictionary<string, byte[]>
		{
			["natives.tar.gz"] = Gzip( Tar( ("win64/engine2.dll", Pe), ("pad.bin", new byte[2 * MiB]) ) ),
			["tools.zip"] = Deflated( ("tools/Big.exe", BigPe( 3 * MiB )), ("win64/tier0.dll", Pe) ),
		};
		var found = AuditFindings( files, [], limits );
		AssertFindings(
		[
			"build.opaque-container natives.tar.gz",
			"build.opaque-container tools.zip!/tools/Big.exe",
			"build.unlisted-binary tools.zip!/tools/Big.exe",
			"build.denied-binary tools.zip!/win64/tier0.dll",
		], found.Select( x => $"{x.RuleId} {x.Path}" ).ToList() );
		StringAssert.StartsWith( found.Single( x => x.Path == "tools.zip!/tools/Big.exe" && x.RuleId == "build.opaque-container" ).Message, "3 MiB unpacked, more than the 1 MiB" );
		StringAssert.StartsWith( found.Single( x => x.Path == "natives.tar.gz" ).Message, "unpacks to more than the 1 MiB" );
	}

	[TestMethod]
	public void UnpackingStopsAtTheBudgetForOneFile()
	{
		var limits = new BuildAuditor.AuditLimits { MaxExpandedBytes = 5 * MiB };
		var files = new Dictionary<string, byte[]>
		{
			["bomb.zip"] = Deflated( ("a/one.exe", BigPe( 2 * MiB )), ("b/two.exe", BigPe( 2 * MiB )), ("c/three.exe", BigPe( 2 * MiB )), ("d/engine2.dll", Pe) ),
			["after.zip"] = Deflated( ("win64/engine2.dll", Pe) ),
		};
		AssertFindings(
		[
			"build.unlisted-binary bomb.zip!/a/one.exe",
			"build.unlisted-binary bomb.zip!/b/two.exe",
			"build.opaque-container bomb.zip",
			"build.denied-binary after.zip!/win64/engine2.dll",
		], Audit( files, [], limits ) );
	}

	[TestMethod]
	public void ListingStopsAtTheEntryBound()
	{
		var limits = new BuildAuditor.AuditLimits { MaxEntries = 10 };
		var many = Enumerable.Range( 0, 50 ).Select( i => ($"data/{i}.json", Text) ).Append( ("win64/engine2.dll", Pe) ).ToArray();
		AssertFindings( ["build.opaque-container many.tar"], Audit( new() { ["many.tar"] = Tar( many ) }, [], limits ) );
	}

	[TestMethod]
	public void ContainersInsideExecutablesCountAsALevel()
	{
		var exe = Concat( Pe, CoverageTests.Zip( ("win64/engine2.dll", Pe) ) );
		var files = new Dictionary<string, byte[]>
		{
			["one.zip"] = CoverageTests.Zip( ("Sandbox.Engine.exe", exe) ),
			["two.zip"] = CoverageTests.Zip( ("inner.zip", CoverageTests.Zip( ("Sandbox.Engine.exe", exe) )) ),
		};
		AssertFindings(
		[
			"build.denied-binary one.zip!/Sandbox.Engine.exe!/win64/engine2.dll",
			"build.opaque-container two.zip!/inner.zip!/Sandbox.Engine.exe",
		], Audit( files, ["Sandbox.Engine"] ) );
	}

	[TestMethod]
	public void LargeEntriesAreUnpackedToATemporaryFileNotMemory()
	{
		var limits = new BuildAuditor.AuditLimits { MemoryBytes = 1 * MiB };
		// A 48 MiB executable carrying a zip at its end: finding what the zip holds shows the executable was unpacked and read.
		var big = BigPe( 48 * MiB );
		var payload = CoverageTests.Zip( ("win64/engine2.dll", Pe) );
		payload.CopyTo( big, big.Length - payload.Length );
		var files = new Dictionary<string, byte[]> { ["big.zip"] = Deflated( ("Sandbox.Engine.exe", big) ) };

		var temp = Path.GetTempPath();
		int before = Directory.GetFiles( temp, "frtbox-audit-*.tmp" ).Length;
		long allocated = GC.GetAllocatedBytesForCurrentThread();
		var found = Audit( files, ["Sandbox.Engine"], limits );
		allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

		AssertFindings( ["build.denied-binary big.zip!/Sandbox.Engine.exe!/win64/engine2.dll"], found );
		Assert.IsTrue( allocated < 16L * MiB, $"{allocated / MiB} MiB allocated to audit a 48 MiB entry" );
		Assert.AreEqual( before, Directory.GetFiles( temp, "frtbox-audit-*.tmp" ).Length, "temporary files left behind" );
	}

	[TestMethod]
	public void ForwardersPassOnlyWithOurVersionResource()
	{
		if ( !OperatingSystem.IsWindows() )
			Assert.Inconclusive( "Version resources are read on Windows only." );

		// This test assembly carries f&rtbox's company and product (engine/Tools/FrtboxAudit/Directory.Build.props)
		var ours = File.ReadAllBytes( typeof( ContainerTests ).Assembly.Location );
		var found = Audit( new()
		{
			["sbox.exe"] = ours,
			["bin/managed/sbox-cli.exe"] = ours,
			// No version resource: not ours, though Sbox.csproj makes "sbox" one of our project names
			["sbox-dev.exe"] = Pe,
			["sbox-server.exe"] = Pe,
		}, ["Sbox", "sbox", "sbox-dev", "Sbox-Server"] );

		CollectionAssert.AreEquivalent( new[] { "build.unlisted-binary sbox-dev.exe", "build.unlisted-binary sbox-server.exe" }, found, string.Join( "\n", found ) );
	}

	[TestMethod]
	public void OurToolFrameworkPassesOnlyWithOurVersionResource()
	{
		if ( !OperatingSystem.IsWindows() )
			Assert.Inconclusive( "Version resources are read on Windows only." );

		var ours = File.ReadAllBytes( typeof( ContainerTests ).Assembly.Location );
		var found = Audit( new()
		{
			["bin/win64/toolframework2.dll"] = ours,
			// Valve's module of that name carries no f&rtbox version resource
			["bin/other/toolframework2.dll"] = Pe,
			["bin/win64/libqtadvanceddocking-qt6.dll"] = Pe,
			["bin/win64/libc++.dll"] = Pe,
			["bin/win64/libunwind.dll"] = Pe,
		}, [] );

		// The runtime DLLs reach their component rows (this test's dependency index doesn't list those components)
		CollectionAssert.AreEquivalent( new[] { "build.denied-binary bin/other/toolframework2.dll" }, found.Where( x => !x.StartsWith( "build.component-license " ) ).ToArray(), string.Join( "\n", found ) );
	}

	[TestMethod]
	public void AddonDevelopmentOutputIsLeftOut()
	{
		var files = new Dictionary<string, byte[]>
		{
			[".vs/output/hammer.dll"] = Pe,
			[".vs/output/Microsoft.TestPlatform.CoreUtilities.dll"] = Pe,
			["editor/Hammer/Code/obj/Debug/hammer.dll"] = Pe,
			["addons/tools/Code/obj/Debug/ref/Base Editor Library.dll"] = Pe,
			["editor/Hammer/.sbox/bin/package.local.hammer.dll"] = Pe,
			[".sbox/bin/hammer.dll"] = Pe,
			["bin/managed/hammer.dll"] = Pe,
			["output/.vs/output/hammer.dll"] = Pe,
			["obj/hammer.dll"] = Pe,
		};
		AssertFindings(
		[
			"build.denied-binary bin/managed/hammer.dll",
			"build.denied-binary output/.vs/output/hammer.dll",
			"build.denied-binary obj/hammer.dll",
			"build.denied-binary .sbox/bin/hammer.dll",
		], Audit( files, [] ) );
	}
}

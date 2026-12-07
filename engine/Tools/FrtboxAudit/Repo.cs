using System.Diagnostics;
using System.Text;

namespace Frtbox.Audit;

public sealed record RepoFile( string Path, bool IsBinary );

public interface IRepoSource
{
	IReadOnlyList<RepoFile> Files { get; }

	string? ReadText( string path );
}

public sealed class MemoryRepo : IRepoSource
{
	readonly Dictionary<string, string> text = new( StringComparer.Ordinal );
	readonly List<RepoFile> files = [];

	public IReadOnlyList<RepoFile> Files => files;

	public MemoryRepo Add( string path, string content ) { files.Add( new RepoFile( path, false ) ); text[path] = content; return this; }
	public MemoryRepo AddBinary( string path ) { files.Add( new RepoFile( path, true ) ); return this; }

	public string? ReadText( string path ) => text.TryGetValue( path, out var t ) ? t : null;
}

public sealed class GitRepo : IRepoSource
{
	const long MaxTextBytes = 16 * 1024 * 1024;

	public string Root { get; }
	public IReadOnlyList<RepoFile> Files { get; }

	public GitRepo( string root )
	{
		Root = Path.GetFullPath( root );
		Files = ListFiles( Root );
	}

	public static string? FindRoot( string start )
	{
		try
		{
			var top = RunGit( start, null, "rev-parse", "--show-toplevel" ).Trim();
			return top.Length > 0 ? Path.GetFullPath( top ) : null;
		}
		catch ( Exception )
		{
			return null;
		}
	}

	// Git's binary rule applied here: asking git would let .gitattributes or core.attributesFile change the verdict between machines.
	static List<RepoFile> ListFiles( string root )
	{
		var paths = RunGit( root, null, "-c", "core.quotepath=off", "ls-files", "-z" ).Split( '\0', StringSplitOptions.RemoveEmptyEntries );
		var binary = new bool[paths.Length];
		Parallel.For( 0, paths.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min( 4, Environment.ProcessorCount ) },
			i => binary[i] = IsBinaryFile( Path.Combine( root, paths[i] ) ) );
		return paths.Select( ( p, i ) => new RepoFile( p, binary[i] ) ).ToList();
	}

	static bool IsBinaryFile( string full )
	{
		try
		{
			using var s = File.OpenRead( full );
			var head = new byte[8000];
			int n = s.ReadAtLeast( head, head.Length, throwOnEndOfStream: false );
			return IsBinaryContent( head.AsSpan( 0, n ), () => File.ReadAllBytes( full ) );
		}
		catch ( IOException ) { return false; }
		catch ( UnauthorizedAccessException ) { return false; }
	}

	public static bool IsBinaryContent( ReadOnlySpan<byte> head, Func<byte[]> whole )
	{
		if ( HasUtf16Bom( head ) ) return Decode( whole() ).Any( c => char.IsControl( c ) && c is not ( '\t' or '\n' or '\r' or '\f' ) );
		return head.Contains( (byte)0 );
	}

	public static bool HasUtf16Bom( ReadOnlySpan<byte> head ) => head.Length >= 2 && ( ( head[0] == 0xFF && head[1] == 0xFE ) || ( head[0] == 0xFE && head[1] == 0xFF ) );

	public string? ReadText( string path )
	{
		var full = Path.Combine( Root, path );
		var info = new FileInfo( full );
		if ( !info.Exists || info.Length > MaxTextBytes ) return null;
		return Decode( File.ReadAllBytes( full ) );
	}

	// Some tracked Valve .txt files are UTF-16; without a byte order mark git calls them binary.
	public static string Decode( byte[] bytes )
	{
		if ( bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ) return Encoding.Unicode.GetString( bytes, 2, bytes.Length - 2 );
		if ( bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF ) return Encoding.BigEndianUnicode.GetString( bytes, 2, bytes.Length - 2 );
		if ( bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ) return Encoding.UTF8.GetString( bytes, 3, bytes.Length - 3 );
		return Encoding.UTF8.GetString( bytes );
	}

	static string RunGit( string cwd, string? stdin, params string[] args )
	{
		var psi = new ProcessStartInfo( "git" )
		{
			WorkingDirectory = cwd,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			StandardOutputEncoding = Encoding.UTF8,
		};
		foreach ( var a in args ) psi.ArgumentList.Add( a );
		using var p = Process.Start( psi ) ?? throw new InvalidOperationException( "could not start git" );
		if ( stdin is not null ) p.StandardInput.Write( stdin );
		p.StandardInput.Close();
		var stderr = p.StandardError.ReadToEndAsync();
		var stdout = p.StandardOutput.ReadToEnd();
		p.WaitForExit();
		if ( p.ExitCode != 0 ) throw new InvalidOperationException( $"git {string.Join( ' ', args )} failed: {stderr.Result.Trim()}" );
		return stdout;
	}
}

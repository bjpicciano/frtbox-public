#nullable enable
using N = System.Numerics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Borealis.Source2.Materials;
using Borealis.Source2.Shaders;
using Borealis.Slang;

namespace Frtbox.Backend.Resources.Content;

internal sealed partial class MaterialFiles
{
	public const string ErrorShader = "shaders/error.shader";

	readonly Func<string, string?> resolve;
	readonly ConcurrentDictionary<string, ShaderModule> modules = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, MaterialInputs> inputs = new( StringComparer.OrdinalIgnoreCase );

	public MaterialFiles( Func<string, string?> resolve ) => this.resolve = resolve;

	public sealed record Result( MaterialFile File, IReadOnlyList<MaterialCompile.GeneratedTexture> Generated, IReadOnlyList<string> Warnings, string? FailedShader = null );

	sealed record ShaderModule( string Stamp, Lazy<(PassModule? Module, string? Error)> Read );

	// Built on another thread for the main thread to take once, if its file is still the one it was built from
	sealed record Ahead( string? Full, long Length, long Written, Result? Result );
	readonly ConcurrentDictionary<string, Lazy<Ahead>> ahead = new( StringComparer.OrdinalIgnoreCase );

	public void BuildAhead( string path )
	{
		var source = AssetPaths.Source( path );
		var built = new Lazy<Ahead>( () =>
		{
			var full = resolve( source );
			var (length, written) = Stamp( full );
			try { return new Ahead( full, length, written, Compile( path, full ) ); }
			catch ( Exception e ) when ( e is not OutOfMemoryException ) { return new Ahead( full, length, written, null ); }
		} );
		if ( ahead.TryAdd( source, built ) ) System.Threading.Tasks.Task.Run( () => built.Value );
	}

	public void ForgetAhead() => ahead.Clear();

	static (long Length, long Written) Stamp( string? full )
	{
		if ( full is null ) return (-1, 0);
		var info = new FileInfo( full );
		return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (-1, 0);
	}

	public Result? Build( string path )
	{
		var source = AssetPaths.Source( path );
		if ( ahead.TryRemove( source, out var built ) && built.Value is { Result: { } result } kept && resolve( source ) is { } full && full == kept.Full && Stamp( full ) == (kept.Length, kept.Written) )
			return result;
		return Compile( path );
	}

	Result? Compile( string path, string? resolved = null )
	{
		var source = AssetPaths.Source( path );
		if ( (resolved ?? resolve( source )) is not { } full ) return null;
		var warnings = new List<string>();
		var bytes = ResourceReloads.Replacement( full ) is { } unsaved ? System.Text.Encoding.UTF8.GetBytes( unsaved ) : File.ReadAllBytes( full );
		if ( Frtbox.Assets.Paths.GitLfsPointerException.IsPointer( bytes ) )
		{
			warnings.Add( new Frtbox.Assets.Paths.GitLfsPointerException( full ).Message );
			return new Result( new MaterialFile { Name = source, Shader = ErrorShader }, [], warnings );
		}
		var vmat = VmatSource.Parse( System.Text.Encoding.UTF8.GetString( bytes ).TrimStart( '﻿' ) );

		// A moved shader (tools_generic, now under tools/) is named by where it is now, as upstream's material compiler records it: under its old name nothing finds its surface
		var shader = MaterialCompile.ShaderName( vmat.Shader ) is { } named ? ShaderAliases.ResolveMoved( named ) : null;
		if ( shader is null )
		{
			warnings.Add( $"{source} names no shader" );
			return new Result( ErrorMaterial( source, vmat ), [], warnings );
		}
		var (module, stamp, error) = Module( shader );
		if ( module is null )
		{
			warnings.Add( $"{source}: its shader {shader} {error}; using the error material" );
			return new Result( ErrorMaterial( source, vmat ), [], warnings, ShaderAliases.Resolve( shader ) );
		}

		var features = vmat.Features;
		var declared = inputs.GetOrAdd( InputsKey( stamp, features ), _ => MaterialInputs.Read( module, features ) );
		var compiled = MaterialCompile.Compile( vmat, source, shader, declared, file => resolve( file ) is not null, ImageSize );
		var renamed = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var generated = new List<MaterialCompile.GeneratedTexture>();
		foreach ( var texture in compiled.Generated )
		{
			var stamped = renamed[texture.Path] = Stamped( texture );
			generated.Add( texture with { Path = stamped } );
		}
		return new Result( FromData( source, shader, compiled.Data, Blending( module, features ), renamed ), generated, warnings );
	}

	// What every material of a shader waits on, its module and its inputs per set of features, made before a scene asks for them
	public void Warm( string file )
	{
		var bytes = File.ReadAllBytes( file );
		if ( Frtbox.Assets.Paths.GitLfsPointerException.IsPointer( bytes ) ) return;
		var vmat = VmatSource.Parse( System.Text.Encoding.UTF8.GetString( bytes ).TrimStart( '﻿' ) );
		if ( MaterialCompile.ShaderName( vmat.Shader ) is not { } named ) return;
		var (module, stamp, _) = Module( ShaderAliases.ResolveMoved( named ) );
		var features = vmat.Features;
		if ( module is not null ) inputs.GetOrAdd( InputsKey( stamp, features ), _ => MaterialInputs.Read( module, features ) );
	}

	static string InputsKey( string stamp, IReadOnlyDictionary<string, int> features ) => stamp + "|" + string.Join( ",", features.OrderBy( f => f.Key, StringComparer.Ordinal ).Select( f => $"{f.Key}={f.Value}" ) );

	// Input files' sizes and write times are in the name so nothing that keeps textures by name holds the old one after a reload.
	string Stamped( MaterialCompile.GeneratedTexture texture )
	{
		var files = InputFiles( texture.Definition ).ToList();
		if ( files.Count == 0 ) return texture.Path;
		var stamp = new System.Text.StringBuilder();
		foreach ( var file in files )
		{
			var info = new FileInfo( file );
			stamp.Append( info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks};" : "-;" );
		}
		var hash = Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( System.Text.Encoding.UTF8.GetBytes( stamp.ToString() ) ), 0, 4 ).ToLowerInvariant();
		const string suffix = ".generated.vtex";
		return texture.Path.EndsWith( suffix, StringComparison.OrdinalIgnoreCase ) ? $"{texture.Path[..^suffix.Length]}_{hash}{suffix}" : $"{texture.Path}_{hash}";
	}

	public IEnumerable<string> InputFiles( string definition ) => Inputs( definition, found: true );

	public IEnumerable<string> MissingInputFiles( string definition ) => Inputs( definition, found: false );

	IEnumerable<string> Inputs( string definition, bool found )
	{
		foreach ( var input in VtexDefinition.Parse( definition ).Inputs )
		{
			if ( TextureComposer.Constant( input.File ) is not null ) continue;
			var full = resolve( input.File );
			if ( found && full is not null ) yield return full;
			else if ( !found && full is null ) yield return Frtbox.Assets.Paths.AssetPath.Normalize( input.File );
		}
	}

	// Keeps the material's own attributes: the engine reads them whether or not it draws. Typed as the material compiler types them: an int is a float attribute too, except a system one.
	static MaterialFile ErrorMaterial( string name, VmatSource vmat )
	{
		var ints = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		var floats = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		var vectors = new Dictionary<string, float[]>( StringComparer.OrdinalIgnoreCase );
		var strings = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (block, system) in new[] { (vmat.Attributes, false), (vmat.SystemAttributes, true) } )
		{
			foreach ( var (key, value) in block )
			{
				switch ( VmatSource.TypeOf( value ) )
				{
					case VmatSource.Kind.Int:
						ints[key] = int.Parse( value, CultureInfo.InvariantCulture );
						if ( !system ) floats[key] = ints[key];
						break;
					case VmatSource.Kind.Float: floats[key] = Float( value ); break;
					case VmatSource.Kind.Vector: vectors[key] = [.. value.Trim( '[', ']', ' ' ).Split( [' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries ).Select( Float ).Concat( [0f, 0f, 0f, 0f] ).Take( 4 )]; break;
					default: strings[key] = value; break;
				}
			}
		}
		return new MaterialFile { Name = name, Shader = ErrorShader, IntAttributes = ints, FloatAttributes = floats, VectorAttributes = vectors, StringAttributes = strings };
	}

	// A blending feature counts only where a combo follows it, as Borealis reads it (blendable.shader declares F_ADDITIVE_BLEND and reads it nowhere).
	static IEnumerable<(string, int)> Blending( PassModule module, IReadOnlyDictionary<string, int> features )
	{
		bool Set( string feature ) => features.TryGetValue( feature, out var v ) && v > 0 && module.Features.Any( f => string.Equals( f.Name, feature, StringComparison.OrdinalIgnoreCase ) );
		bool Selects( string feature ) => Enum.GetValues<StageKind>().Any( s => module.Combos( s ).Any( c => string.Equals( c.Feature, feature, StringComparison.OrdinalIgnoreCase ) ) );
		if ( (Set( "F_TRANSLUCENT" ) && Selects( "F_TRANSLUCENT" )) || (Set( "F_ADDITIVE_BLEND" ) && Selects( "F_ADDITIVE_BLEND" )) ) yield return ("translucent", 1);
		if ( Set( "F_ALPHA_TEST" ) ) yield return ("alphatest", 1);
	}

	// Keyed by the file's version so a shader fixed while the editor runs is read again, never kept failed.
	(PassModule? Module, string Stamp, string? Error) Module( string shader )
	{
		var name = ShaderAliases.Resolve( shader );
		var file = resolve( name );
		var stamp = Stamp( name, file );
		var entry = modules.AddOrUpdate( name, _ => New(), ( _, old ) => old.Stamp == stamp ? old : New() );
		var (module, error) = entry.Read.Value;
		return (module, entry.Stamp, error);

		ShaderModule New() => new( stamp, new Lazy<(PassModule?, string?)>( () =>
		{
			if ( file is null ) return (null, "isn't there");
			try
			{
				var folder = Path.GetDirectoryName( file )!;
				var search = new List<string> { ShadersFolder( file ) ?? folder };
				if ( resolve( "shaders/standard.shader" ) is { } core && Path.GetDirectoryName( core ) is { } coreFolder && !search.Contains( coreFolder, StringComparer.OrdinalIgnoreCase ) ) search.Add( coreFolder );
				return (PassModule.Read( file, search ), null);
			}
			catch ( Exception e ) when ( e is not OutOfMemoryException )
			{
				return (null, $"couldn't be read ({e.GetType().Name}: {e.Message})");
			}
		} ) );
	}

	static string Stamp( string name, string? file )
	{
		if ( file is null ) return name + "|-";
		var info = new FileInfo( file );
		return info.Exists ? $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : name + "|-";
	}

	static string? ShadersFolder( string file )
	{
		for ( var dir = Path.GetDirectoryName( file ); dir is not null; dir = Path.GetDirectoryName( dir ) )
			if ( Path.GetFileName( dir ).Equals( "shaders", StringComparison.OrdinalIgnoreCase ) ) return dir;
		return null;
	}

	(int Width, int Height)? ImageSize( string file )
	{
		if ( resolve( file ) is not { } full ) return null;
		try
		{
			using var stream = File.OpenRead( full );
			var head = Head( stream, 16 << 10 );
			if ( MaterialCompile.ImageSize( head ) is { } size ) return size;
			// A JPEG's frame or an EXR's data window can follow large metadata
			var deeper = head.Length < stream.Length && head is [0xFF, 0xD8, ..] or [0x76, 0x2F, 0x31, 0x01, ..];
			return deeper ? MaterialCompile.ImageSize( Head( stream, 1 << 20 ) ) : null;
		}
		catch ( IOException )
		{
			return null;
		}

		static byte[] Head( FileStream stream, int limit )
		{
			var head = new byte[(int)Math.Min( stream.Length, limit )];
			stream.Position = 0;
			stream.ReadExactly( head );
			return head;
		}
	}

	public static MaterialFile FromData( string name, string shader, string data, IEnumerable<(string Name, int Value)>? shaderAttributes = null, IReadOnlyDictionary<string, string>? renamed = null )
	{
		string Renamed( string path ) => renamed is not null && renamed.TryGetValue( path, out var to ) ? to : path;
		Dictionary<string, T> Map<T>() => new( StringComparer.OrdinalIgnoreCase );
		var ints = Map<int>();
		var floats = Map<float>();
		var vectors = Map<float[]>();
		var textures = Map<string>();
		var intAttributes = Map<int>();
		var floatAttributes = Map<float>();
		var vectorAttributes = Map<float[]>();
		var textureAttributes = Map<string>();
		var stringAttributes = Map<string>();
		int version = 0;
		foreach ( var line in data.Split( '\n' ) )
		{
			var m = ListLine().Match( line );
			if ( !m.Success )
			{
				if ( ShaderVersion().Match( line ) is { Success: true } v ) version = int.Parse( v.Groups[1].Value, CultureInfo.InvariantCulture );
				continue;
			}
			foreach ( Match item in Item().Matches( m.Groups["items"].Value ) )
			{
				var key = Unquote( item.Groups["name"].Value );
				var value = item.Groups["value"].Value;
				switch ( m.Groups["list"].Value )
				{
					case "m_intParams": ints[key] = Int( value ); break;
					case "m_floatParams": floats[key] = Float( value ); break;
					case "m_vectorParams": vectors[key] = Vector( value ); break;
					case "m_textureParams": textures[key] = Renamed( Resource( value ) ); break;
					case "m_intAttributes": intAttributes[key] = Int( value ); break;
					case "m_floatAttributes": floatAttributes[key] = Float( value ); break;
					case "m_vectorAttributes": vectorAttributes[key] = Vector( value ); break;
					case "m_textureAttributes": textureAttributes[key] = Renamed( Resource( value ) ); break;
					case "m_stringAttributes": stringAttributes[key] = Unquote( value.Trim( '"' ) ); break;
				}
			}
		}
		foreach ( var (key, value) in shaderAttributes ?? [] ) intAttributes.TryAdd( key, value );
		return new MaterialFile
		{
			Name = name,
			Shader = shader,
			Ints = ints,
			Floats = floats,
			Vectors = vectors,
			Textures = textures,
			IntAttributes = intAttributes,
			FloatAttributes = floatAttributes,
			VectorAttributes = vectorAttributes,
			TextureAttributes = textureAttributes,
			StringAttributes = stringAttributes,
			ShaderVersion = version,
		};
	}

	static int Int( string value ) => int.TryParse( value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i ) ? i : (int)Float( value );
	static float Float( string value ) => float.TryParse( value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0;
	static float[] Vector( string value ) => [.. value.Trim( '[', ']', ' ' ).Split( ',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries ).Select( Float ).Concat( [0f, 0f, 0f, 0f] ).Take( 4 )];
	static string Resource( string value ) => Unquote( value.StartsWith( "resource:", StringComparison.Ordinal ) ? value["resource:".Length..].Trim( '"' ) : value.Trim( '"' ) );
	static string Unquote( string text ) => text.Replace( "\\\"", "\"" ).Replace( "\\\\", "\\" );

	[GeneratedRegex( @"^\t(?<list>m_\w+) = \[(?<items>.*)\]\s*$" )]
	private static partial Regex ListLine();

	[GeneratedRegex( @"\{ m_name = ""(?<name>(?:[^""\\]|\\.)*)"" m_\w+ = (?<value>resource:""(?:[^""\\]|\\.)*""|""(?:[^""\\]|\\.)*""|\[[^\]]*\]|[^\s}]+) \}" )]
	private static partial Regex Item();

	[GeneratedRegex( @"^\tm_shaderVersion = (-?\d+)" )]
	private static partial Regex ShaderVersion();
}

internal static class AssetPaths
{
	public static string Source( string path )
	{
		path = path.Replace( '\\', '/' ).TrimStart( '/' );
		return path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ? path[..^2] : path;
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Facepunch.InteropGen;

public sealed class QtTarget
{
	public string Prelude { get; private set; }

	public List<string> Includes { get; } = new();

	public HashSet<string> StubClasses { get; } = new( StringComparer.Ordinal );

	public HashSet<string> StubFunctions { get; } = new( StringComparer.Ordinal );

	// Functions of stubbed classes implemented in the glue after all; each needs a body in a bodies file.
	public HashSet<string> GlueFunctions { get; } = new( StringComparer.Ordinal );

	public Dictionary<string, string> Bodies { get; } = new( StringComparer.Ordinal );

	readonly HashSet<string> usedKeys = new( StringComparer.Ordinal );

	public static QtTarget Load( string bindingsJson )
	{
		var target = new QtTarget();
		var folder = Path.GetDirectoryName( Path.GetFullPath( bindingsJson ) );

		using var doc = JsonDocument.Parse( File.ReadAllText( bindingsJson ), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip } );
		var root = doc.RootElement;

		target.Prelude = root.GetProperty( "prelude" ).GetString();

		if ( root.TryGetProperty( "includes", out var includes ) )
		{
			foreach ( var e in includes.EnumerateArray() )
				target.Includes.Add( e.GetString() );
		}

		foreach ( var e in root.GetProperty( "stubClasses" ).EnumerateArray() )
			target.StubClasses.Add( e.GetString() );

		if ( root.TryGetProperty( "stubFunctions", out var sf ) )
		{
			foreach ( var e in sf.EnumerateArray() )
				target.StubFunctions.Add( e.GetString() );
		}

		if ( root.TryGetProperty( "glueFunctions", out var gf ) )
		{
			foreach ( var e in gf.EnumerateArray() )
				target.GlueFunctions.Add( e.GetString() );
		}

		if ( root.TryGetProperty( "bodies", out var bodies ) )
		{
			foreach ( var e in bodies.EnumerateArray() )
				target.ParseBodies( Path.Combine( folder, e.GetString() ) );
		}

		return target;
	}

	// A line "@body Class::Function" (optionally "/argcount") starts a body, "@end" closes it; text outside blocks is commentary.
	void ParseBodies( string file )
	{
		string key = null;
		var body = new StringBuilder();
		int lineNo = 0;

		foreach ( var raw in File.ReadAllLines( file ) )
		{
			lineNo++;
			var line = raw.TrimEnd();
			var trimmed = line.Trim();

			if ( trimmed.StartsWith( "@body " ) )
			{
				if ( key != null ) throw new Exception( $"{file}:{lineNo}: @body inside @body {key}" );
				key = trimmed[6..].Trim();
				body.Clear();
				continue;
			}

			if ( trimmed == "@end" )
			{
				if ( key == null ) throw new Exception( $"{file}:{lineNo}: @end without @body" );
				if ( !Bodies.TryAdd( key, body.ToString() ) ) throw new Exception( $"{file}:{lineNo}: duplicate @body {key}" );
				key = null;
				continue;
			}

			if ( key != null )
				body.AppendLine( line );
		}

		if ( key != null ) throw new Exception( $"{file}: @body {key} is missing its @end" );
	}

	static string Key( Function f ) => $"{f.Class.NativeNameWithNamespace}::{f.Name}";

	public bool IsStub( Class c ) => StubClasses.Contains( c.NativeNameWithNamespace );

	public bool IsStub( Class c, Function f ) => ( IsStub( c ) && !GlueFunctions.Contains( Key( f ) ) ) || StubFunctions.Contains( Key( f ) );

	public string Body( Function f )
	{
		var overload = $"{Key( f )}/{f.Parameters.Length}";
		if ( Bodies.TryGetValue( overload, out var body ) )
		{
			usedKeys.Add( overload );
			return body;
		}

		if ( Bodies.TryGetValue( Key( f ), out body ) )
		{
			usedKeys.Add( Key( f ) );
			return body;
		}

		return null;
	}

	// So a typo or an upstream rename can't silently drop an adaptation.
	public void Validate( Definition d )
	{
		var classes = d.NativeClasses.Select( x => x.NativeNameWithNamespace ).ToHashSet();
		var functions = d.NativeClasses.SelectMany( x => x.Functions ).Select( Key ).ToHashSet();

		var errors = new List<string>();
		errors.AddRange( StubClasses.Where( x => !classes.Contains( x ) ).Select( x => $"stubClasses: no native class {x}" ) );
		errors.AddRange( StubFunctions.Where( x => !functions.Contains( x ) ).Select( x => $"stubFunctions: no function {x}" ) );
		errors.AddRange( Bodies.Keys.Where( x => !usedKeys.Contains( x ) ).Select( x => $"bodies: @body {x} matches no function" ) );
		errors.AddRange( GlueFunctions.Where( x => !functions.Contains( x ) ).Select( x => $"glueFunctions: no function {x}" ) );
		errors.AddRange( GlueFunctions.Where( x => functions.Contains( x ) && !Bodies.Keys.Any( k => k == x || k.StartsWith( x + "/" ) ) ).Select( x => $"glueFunctions: {x} has no @body" ) );

		if ( errors.Count > 0 )
			throw new Exception( "Qt target configuration doesn't match the def:\n  " + string.Join( "\n  ", errors ) );
	}
}

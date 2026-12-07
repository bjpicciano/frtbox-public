using System;
using System.Collections.Generic;
using System.Linq;

namespace Facepunch.InteropGen;

internal static class BackendAbi
{
	private static Arg Unwrap( Arg a )
	{
		while ( a is ArgWrapper w )
		{
			a = w.Base;
		}

		return a;
	}

	public static Class NativeClass( Arg a )
	{
		return a is ArgArray ? null : Unwrap( a ) is ArgDefinedClass dc ? dc.Class : null;
	}

	public static bool KeepsMarshalling( Arg a )
	{
		return a.HasFlag( "asref" ) || NativeClass( a ) != null;
	}

	public static string AbiType( Arg a, Dir dir )
	{
		return KeepsMarshalling( a ) ? a.DelegateType( Side.Managed, dir ) : a.ManagedType;
	}

	// Upstream's output snapshots (an out string or out T[] of a native function) carry no out flag of their own.
	public static bool IsOut( Arg a ) => a.HasFlag( "out" ) || a is ArgSnapshotOutput;

	public static string ToBackend( Arg a )
	{
		if ( KeepsMarshalling( a ) )
		{
			return a.ToInterop( Side.Managed );
		}

		if ( IsOut( a ) )
		{
			return $"out {a.Name}";
		}

		return a.HasFlag( "ref" ) ? $"ref {a.Name}" : a.Name;
	}

	public static string ReturnFromBackend( Arg ret, string call )
	{
		return KeepsMarshalling( ret ) ? ret.ReturnWrapCall( ret.FromInterop( Side.Managed, call ), Side.Managed ) : $"return {call};";
	}

	public static string FunctionPointer( Class c, Function f )
	{
		IEnumerable<string> types = c.SelfArg( false, f.Static ).Concat( f.Parameters ).Select( x => AbiType( x, Dir.Outgoing ) )
			.Concat( [f.HasReturn ? AbiType( f.Return, Dir.Incoming ) : "void"] );

		return $"delegate*< {string.Join( ", ", types )} >";
	}

	public static string GetterPointer( Class c, Variable v )
	{
		IEnumerable<string> types = c.SelfArg( false, v.Static ).Select( x => AbiType( x, Dir.Incoming ) ).Concat( [AbiType( v.Return, Dir.Incoming )] );
		return $"delegate*< {string.Join( ", ", types )} >";
	}

	public static string SetterPointer( Class c, Variable v )
	{
		IEnumerable<string> types = c.SelfArg( false, v.Static ).Select( x => AbiType( x, Dir.Incoming ) ).Concat( [AbiType( v.Return, Dir.Outgoing ), "void"] );
		return $"delegate*< {string.Join( ", ", types )} >";
	}

	public const string CastPointer = "delegate*< IntPtr, IntPtr >";

	public static string IdentName( Definition d )
	{
		string ident = d.Ident;
		return string.IsNullOrEmpty( ident ) ? "Unnamed" : char.ToUpperInvariant( ident[0] ) + ident[1..];
	}

	public static string BindingClass( Definition d )
	{
		return $"{d.Route.Namespace}.{IdentName( d )}Binding";
	}

	public static void Validate( Class c, Function f )
	{
		foreach ( Arg p in f.Parameters )
		{
			if ( NativeClass( p ) != null && (IsOut( p ) || p.HasFlag( "ref" )) )
			{
				throw new Exception( $"{c.ManagedNameWithNamespace}.{f.Name}: out/ref native class parameters aren't supported by the managed backend" );
			}
		}
	}
}

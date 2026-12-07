using Refit;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace Sandbox.Services.Offline;

internal enum OfflineMode
{
	Empty,

	// For APIs whose public wrappers document network failure as the way they report it (AI, the player database)
	Unreachable,
}

// There is no Facepunch backend: Frtbox.Services.Generator writes an offline class for every backend API interface at build time.
internal static partial class OfflineApi
{
	internal const string UnreachableMessage = "Online services are not available: this engine runs offline.";

	internal static event Action<string, string> RemotePackageRequested;

	static readonly ConcurrentDictionary<string, byte> reportedPackages = new( StringComparer.OrdinalIgnoreCase );

	internal static T Create<T>( OfflineMode mode = OfflineMode.Empty ) where T : class => (T)Implementations[typeof( T )]( mode );

	internal static Task Done( OfflineMode mode ) => mode == OfflineMode.Unreachable ? Task.FromException( Unreachable() ) : Task.CompletedTask;

	internal static Task<T> Done<T>( OfflineMode mode, T empty ) => mode == OfflineMode.Unreachable ? Task.FromException<T>( Unreachable() ) : Task.FromResult( empty );

	static HttpRequestException Unreachable() => new( UnreachableMessage, null, HttpStatusCode.ServiceUnavailable );

	static readonly RefitSettings settings = new();

	internal static ApiResponse<T> Unavailable<T>()
	{
		// Not disposed: the caller owns the response, and an empty one holds no resources.
#pragma warning disable CA2000
		var message = new HttpResponseMessage( HttpStatusCode.ServiceUnavailable ) { ReasonPhrase = "Offline", Content = new StringContent( "" ) };
#pragma warning restore CA2000
		return new ApiResponse<T>( message, default, settings );
	}

	internal static PackageFindResult EmptySearch() => new() { Packages = [] };

	// Called by the classes Frtbox.Services.Generator writes, for the methods it lists as lookups
	internal static void ReportPackageLookup( string requested )
	{
		if ( string.IsNullOrWhiteSpace( requested ) ) return;

		var ident = requested.Split( '#' )[0].Trim().ToLowerInvariant();
		if ( !reportedPackages.TryAdd( ident, 0 ) ) return;

		RemotePackageRequested?.Invoke( ident, FindRequester( new StackTrace() ) );
	}

	// An async caller is on the stack: each async method runs synchronously up to its first await
	internal static string FindRequester( StackTrace stack, int depth = 3 )
	{
		var callers = new List<string>();

		foreach ( var frame in stack.GetFrames() )
		{
			var method = frame.GetMethod();
			var type = method?.DeclaringType;
			if ( type is null ) continue;

			// Lambdas, async and iterator bodies live in nested compiler types: name the method they came from.
			var name = CompilerName( method.Name ) ?? method.Name;
			while ( type.Name.StartsWith( '<' ) && type.DeclaringType is not null )
			{
				name = CompilerName( type.Name ) ?? name;
				type = type.DeclaringType;
			}

			if ( IsPlumbing( type ) ) continue;

			var caller = $"{type.FullName}.{name}";
			if ( callers.Count > 0 && callers[^1] == caller ) continue;

			callers.Add( caller );
			if ( callers.Count == depth ) break;
		}

		return callers.Count > 0 ? string.Join( " via ", callers ) : "unknown code";
	}

	// "<Install>b__0" or "<Install>d__5" is Install. "<>c__DisplayClass5_0" names nothing.
	static string CompilerName( string name )
	{
		if ( !name.StartsWith( '<' ) ) return null;
		var end = name.IndexOf( '>' );
		return end > 1 ? name[1..end] : null;
	}

	static bool IsPlumbing( Type type )
	{
		if ( type.Assembly == typeof( OfflineApi ).Assembly ) return true;

		var ns = type.Namespace ?? "";
		if ( ns == "System" || ns.StartsWith( "System.", StringComparison.Ordinal ) ) return true;
		if ( ns.StartsWith( "Microsoft.", StringComparison.Ordinal ) ) return true;
		if ( ns == "Refit" || ns.StartsWith( "Refit.", StringComparison.Ordinal ) ) return true;

		// Package lookups go through Package's static fetch helpers: the caller is past them.
		for ( var t = type; t is not null; t = t.DeclaringType )
		{
			if ( t.FullName is "Sandbox.Package" or "Sandbox.RemotePackage" or "Sandbox.Workshop" ) return true;
		}

		return false;
	}

	internal static void ResetReports() => reportedPackages.Clear();
}

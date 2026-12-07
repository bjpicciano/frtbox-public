using Sandbox.Services.Offline;

namespace Sandbox;

internal static partial class Api
{
	static void InitializeOfflineServices()
	{
		Sandbox.Backend.Initialize();

		OfflineApi.RemotePackageRequested -= WarnRemotePackage;
		OfflineApi.RemotePackageRequested += WarnRemotePackage;
	}

	internal static Func<string, string> DescribePackageReferences;

	static void WarnRemotePackage( string ident, string requester )
	{
		if ( RemotePackageWarning( ident, requester ) is { } warning )
			Log.Warning( warning );
	}

	// A local project with the ident answers for itself: only its published copy was asked about
	internal static string RemotePackageWarning( string ident, string requester )
	{
		if ( Project.FindByIdent( ident ) is not null ) return null;

		string assets = null;
		try { assets = DescribePackageReferences?.Invoke( ident ); }
		catch ( Exception ) { /* the code that asked still names it */ }

		var by = string.IsNullOrEmpty( assets ) ? requester : $"{assets}, through {requester}";
		return $"Package '{ident}' is not available: remote packages are not downloaded, so it stays missing (requested by {by}).";
	}
}

using Sandbox.Services;
using Sandbox.Services.Offline;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

namespace ServicesTests;

// Serial: the backend is process-wide, and each test puts the previous state back
[TestClass, DoNotParallelize, TestCategory( "HardRule" )]
public class OfflineBackendTest
{
	const long Player = 76561197960279927;

	static readonly PropertyInfo[] BackendProperties = typeof( Backend ).GetProperties( BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static ).Where( x => x.SetMethod is not null ).ToArray();
	object[] saved;

	[TestInitialize]
	public void SaveBackend()
	{
		saved = BackendProperties.Select( x => x.GetValue( null ) ).ToArray();
		OfflineApi.ResetReports();
	}

	[TestCleanup]
	public void RestoreBackend()
	{
		for ( var i = 0; i < BackendProperties.Length; i++ )
			BackendProperties[i].SetValue( null, saved[i] );
	}

	static void InitializeOffline()
	{
		Backend.Initialize();
	}

	static OfflineMode ModeOf( string api ) => api is nameof( Backend.Storage ) or nameof( Backend.Ai ) ? OfflineMode.Unreachable : OfflineMode.Empty;

	[TestMethod]
	public async Task EveryBackendServiceIsOffline()
	{
		InitializeOffline();

		foreach ( var property in BackendProperties.Where( x => x.PropertyType.IsInterface ) )
		{
			var api = property.GetValue( null );
			Assert.IsNotNull( api, $"Backend.{property.Name} isn't set" );

			foreach ( var method in property.PropertyType.GetMethods() )
				await AssertCompletesOffline( method, api, ModeOf( property.Name ) );
		}
	}

	// Not covered: native engine start-up, work an API leaves running, UDP sent without a connect, Steam's own sockets inside steam_api64
	[TestMethod]
	public async Task NothingLeavesTheMachine()
	{
		using var guard = new NetworkGuard();

		await LoopbackRequest();
		Assert.IsTrue( guard.Observed.Any( x => x.StartsWith( "connect " ) && NetworkGuard.IsLocal( x["connect ".Length..] ) ), $"the guard didn't see the loopback connection:\n{string.Join( "\n", guard.Observed )}" );
		Assert.IsTrue( guard.Observed.Any( x => x.StartsWith( "request 127.0.0.1" ) ), $"the guard didn't see the loopback request:\n{string.Join( "\n", guard.Observed )}" );
		Assert.AreEqual( 0, guard.Outbound.Count, string.Join( "\n\n", guard.Outbound ) );

		await EveryBackendServiceIsOffline();
		using ( var api = new ServiceApi() )
		{
			foreach ( var property in typeof( ServiceApi ).GetProperties().Where( x => x.PropertyType.IsInterface ) )
			{
				foreach ( var method in property.PropertyType.GetMethods() )
					await AssertCompletesOffline( method, property.GetValue( api ), ModeOf( property.Name ) );
			}
		}

		Assert.IsNull( await Package.FetchAsync( "facepunch.flatgrass", false, false ) );
		Assert.AreEqual( 0, (await Package.FindAsync( "type:map" )).Packages.Length );

		await Sandbox.Services.News.GetPlatformNews();
		await Sandbox.Services.News.GetPackageNews( "facepunch.sandbox" );
		await Sandbox.Services.Organization.Get( "facepunch" );
		await Sandbox.Services.Players.Profile.Get( Player );
		await Sandbox.Services.Players.Overview.Get( Player );
		await Sandbox.Services.Jam.GetActive();
		await Sandbox.Services.PackageType.LoadAsync();
		await Sandbox.Services.Stats.GetGlobalStats( "facepunch.sandbox" ).Refresh();
		await Api.Stats.ForceFlushAsync();

		Assert.AreEqual( 0, guard.Outbound.Count, $"offline services reached the network:\n\n{string.Join( "\n\n", guard.Outbound )}" );
	}

	static async Task LoopbackRequest()
	{
		using var listener = new TcpListener( IPAddress.Loopback, 0 );
		listener.Start();

		try
		{
			var port = ((IPEndPoint)listener.LocalEndpoint).Port;
			var serve = Task.Run( async () =>
			{
				using var client = await listener.AcceptTcpClientAsync();
				using var stream = client.GetStream();
				var buffer = new byte[4096];
				var read = await stream.ReadAsync( buffer );
				Assert.IsTrue( read > 0 );
				await stream.WriteAsync( Encoding.ASCII.GetBytes( "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok" ) );
			} );

			using var http = new HttpClient { Timeout = TimeSpan.FromSeconds( 10 ) };
			Assert.AreEqual( "ok", await http.GetStringAsync( $"http://127.0.0.1:{port}/" ) );
			await serve.WaitAsync( TimeSpan.FromSeconds( 10 ) );
		}
		finally
		{
			listener.Stop();
		}
	}

	internal static async Task AssertCompletesOffline( MethodInfo method, object api, OfflineMode mode )
	{
		var name = $"{method.DeclaringType.Name}.{method.Name}";
		var args = method.GetParameters().Select( x => x.ParameterType.IsValueType ? Activator.CreateInstance( x.ParameterType ) : null ).ToArray();
		var result = method.Invoke( api, args );

		var task = result as Task;
		Assert.IsNotNull( task, $"{name} returns something that isn't a task" );
		Assert.IsTrue( task.IsCompleted, $"{name} didn't complete at once" );

		if ( mode == OfflineMode.Unreachable )
		{
			Assert.IsInstanceOfType( task.Exception?.InnerException, typeof( HttpRequestException ), $"{name} should fail as unreachable" );
			return;
		}

		Assert.IsTrue( task.IsCompletedSuccessfully, $"{name} failed: {task.Exception?.InnerException}" );
		await task;

		if ( !method.ReturnType.IsGenericType ) return;
		var value = method.ReturnType.GetProperty( "Result" ).GetValue( task );

		if ( value is Array array ) Assert.AreEqual( 0, array.Length, $"{name} returned something" );
		if ( value is System.Collections.ICollection collection ) Assert.AreEqual( 0, collection.Count, $"{name} returned something" );
		if ( value is Refit.IApiResponse response ) Assert.IsFalse( response.IsSuccessStatusCode, $"{name} claimed success" );
	}

	sealed class NetworkGuard : EventListener
	{
		// Initialized before the base constructor, which reports the event sources that already exist
		readonly ConcurrentQueue<string> observed = new();
		readonly ConcurrentQueue<string> outbound = new();

		public IReadOnlyCollection<string> Observed => observed;
		public IReadOnlyCollection<string> Outbound => outbound;

		protected override void OnEventSourceCreated( EventSource source )
		{
			if ( source.Name is "System.Net.Http" or "System.Net.Sockets" or "System.Net.NameResolution" )
				EnableEvents( source, EventLevel.Informational, EventKeywords.All );
		}

		protected override void OnEventWritten( EventWrittenEventArgs e )
		{
			var (kind, host) = (e.EventSource.Name, e.EventName) switch
			{
				("System.Net.NameResolution", "ResolutionStart" ) => ("resolve", Payload( e, "hostNameOrAddress" )),
				("System.Net.Sockets", "ConnectStart" ) => ("connect", HostOf( Payload( e, "address" ) )),
				("System.Net.Http", "RequestStart" ) => ("request", Payload( e, "host" )),
				_ => (null, null)
			};

			if ( kind is null ) return;

			observed.Enqueue( $"{kind} {host}" );
			if ( !IsLocal( host ) )
				outbound.Enqueue( $"{kind} {host} at\n{Environment.StackTrace}" );
		}

		static string Payload( EventWrittenEventArgs e, string name )
		{
			var index = e.PayloadNames?.IndexOf( name ) ?? -1;
			return index >= 0 ? e.Payload[index]?.ToString() : null;
		}

		internal static string HostOf( string address )
		{
			if ( address is null ) return null;

			var open = address.IndexOf( '{' );
			if ( open < 0 || !address.EndsWith( '}' ) ) return address;

			var bytes = address[(open + 1)..^1].Split( ',' ).Select( byte.Parse ).ToArray();
			if ( address.StartsWith( "InterNetworkV6:" ) && bytes.Length >= 22 ) return new IPAddress( bytes[6..22] ).ToString();
			if ( address.StartsWith( "InterNetwork:" ) && bytes.Length >= 6 ) return new IPAddress( bytes[2..6] ).ToString();
			if ( address.StartsWith( "Unix:" ) ) return "localhost";

			return address;
		}

		internal static bool IsLocal( string host )
		{
			// An empty lookup is this machine's own name
			if ( string.IsNullOrEmpty( host ) ) return true;

			host = host.Trim( '[', ']' );
			if ( host.Equals( "localhost", StringComparison.OrdinalIgnoreCase ) || host.EndsWith( ".localhost", StringComparison.OrdinalIgnoreCase ) ) return true;
			if ( host.Equals( Environment.MachineName, StringComparison.OrdinalIgnoreCase ) ) return true;

			if ( !IPAddress.TryParse( host, out var ip ) ) return false;
			if ( ip.IsIPv4MappedToIPv6 ) ip = ip.MapToIPv4();
			return IPAddress.IsLoopback( ip ) || ip.Equals( IPAddress.Any ) || ip.Equals( IPAddress.IPv6Any );
		}
	}
}

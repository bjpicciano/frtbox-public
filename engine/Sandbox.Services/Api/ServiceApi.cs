using Refit;
using System.Reflection;

namespace Sandbox.Services;

public partial class ServiceApi : IDisposable
{
	public IPackageApi Package { get; }
	public IVersionApi Version { get; }
	public IStatsApi Stats { get; }
	public ILeaderboardApi Leaderboards { get; }
	public IAchievementApi Achievements { get; }
	public IPlayerApi Player { get; }
	public INewsApi News { get; }
	public IJamApi Jam { get; }
	public INotificationApi Notification { get; }
	public IStorageApi Storage { get; }
	public IUtilityApi Utility { get; }
	public ICodeApi Code { get; }
	public IForumApi Forum { get; }
	public IPlatformApi Platform { get; }
	public IWorkshopApi Workshop { get; }

	/// <summary>
	/// AI queries and cached conversations using the caller's game session.
	/// </summary>
	public IAiApi Ai { get; }

	// f&rtbox: there is no Facepunch backend: every API is answered in-process, the url is ignored and nothing is sent
	public ServiceApi( string url = null )
	{
		Package = Offline.OfflineApi.Create<IPackageApi>();
		Version = Offline.OfflineApi.Create<IVersionApi>();
		Stats = Offline.OfflineApi.Create<IStatsApi>();
		Leaderboards = Offline.OfflineApi.Create<ILeaderboardApi>();
		Achievements = Offline.OfflineApi.Create<IAchievementApi>();
		Player = Offline.OfflineApi.Create<IPlayerApi>();
		News = Offline.OfflineApi.Create<INewsApi>();
		Jam = Offline.OfflineApi.Create<IJamApi>();
		Notification = Offline.OfflineApi.Create<INotificationApi>();
		Storage = Offline.OfflineApi.Create<IStorageApi>( Offline.OfflineMode.Unreachable );
		Utility = Offline.OfflineApi.Create<IUtilityApi>();
		Code = Offline.OfflineApi.Create<ICodeApi>();
		Forum = Offline.OfflineApi.Create<IForumApi>();
		Platform = Offline.OfflineApi.Create<IPlatformApi>();
		Workshop = Offline.OfflineApi.Create<IWorkshopApi>();
		Ai = Offline.OfflineApi.Create<IAiApi>( Offline.OfflineMode.Unreachable );
	}

	public void SetApiKey( string apiKey )
	{
	}

	public void Dispose()
	{
	}
}



class ParameterFormatter : DefaultUrlParameterFormatter
{
	public override string Format( object value, ICustomAttributeProvider attributeProvider, Type type )
	{
		// make sure bool is lowercase! what are you doing c#
		if ( value is bool b )
		{
			return b.ToString().ToLower();
		}

		return base.Format( value, attributeProvider, type );
	}
}

class LoggingHandler : DelegatingHandler
{
	public LoggingHandler( HttpMessageHandler innerHandler ) : base( innerHandler ) { }

	protected override async Task<HttpResponseMessage> SendAsync( HttpRequestMessage request, CancellationToken cancellationToken )
	{
		// Log request details
		Console.WriteLine( $"Request: {request.Method} {request.RequestUri}" );

		foreach ( var h in request.Headers )
		{
			Console.WriteLine( $"	{h.Key}: {h.Value.First()}" );
		}

		if ( request.Content != null )
		{
			var requestBody = await request.Content.ReadAsStringAsync( cancellationToken );
			Console.WriteLine( $"Request Body: {requestBody}" );

			foreach ( var h in request.Content.Headers )
			{
				Console.WriteLine( $"	{h.Key}: {h.Value.First()}" );
			}
		}

		// Call the inner handler
		var response = await base.SendAsync( request, cancellationToken );

		// Log response details
		Console.WriteLine( $"Response: {(int)response.StatusCode} {response.ReasonPhrase}" );
		if ( response.Content != null )
		{
			var responseBody = await response.Content.ReadAsStringAsync( cancellationToken );
			Console.WriteLine( $"Response Body: {responseBody}" );
		}

		return response;
	}
}

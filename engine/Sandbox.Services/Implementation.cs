using Refit;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using Sandbox.Services.Offline;
using static Sandbox.Services.ServiceApi;

namespace Sandbox;

public static class Backend
{
	public static IPackageApi Package { get; private set; }
	public static IVersionApi Version { get; private set; }
	public static IStatsApi Stats { get; private set; }
	public static ILeaderboardApi Leaderboards { get; private set; }
	public static IAccountApi Account { get; private set; }
	public static IBenchmarkApi Benchmarks { get; private set; }
	public static IAchievementApi Achievements { get; private set; }
	public static IPlayerApi Players { get; private set; }
	public static INewsApi News { get; private set; }
	public static INotificationApi Notifications { get; private set; }
	public static IStorageApi Storage { get; private set; }
	public static IUtilityApi Utility { get; private set; }
	public static IJamApi Jam { get; private set; }
	public static ICodeApi Code { get; private set; }
	public static IForumApi Forum { get; private set; }
	public static IPlatformApi Platform { get; private set; }
	public static IWorkshopApi Workshop { get; private set; }

	/// <summary>
	/// AI queries and cached conversations using the current game session.
	/// </summary>
	public static IAiApi Ai { get; private set; }

	internal static bool IsOffline { get; private set; }

	// f&rtbox: there is no Facepunch backend and no platform services: every API is answered in-process, at once and empty
	internal static void Initialize()
	{
		IsOffline = true;

		Package = OfflineApi.Create<IPackageApi>();
		Version = OfflineApi.Create<IVersionApi>();
		Stats = OfflineApi.Create<IStatsApi>();
		Leaderboards = OfflineApi.Create<ILeaderboardApi>();
		Account = OfflineApi.Create<IAccountApi>();
		Benchmarks = OfflineApi.Create<IBenchmarkApi>();
		Achievements = OfflineApi.Create<IAchievementApi>();
		Players = OfflineApi.Create<IPlayerApi>();
		News = OfflineApi.Create<INewsApi>();
		Notifications = OfflineApi.Create<INotificationApi>();
		Storage = OfflineApi.Create<IStorageApi>( OfflineMode.Unreachable );
		Utility = OfflineApi.Create<IUtilityApi>();
		Jam = OfflineApi.Create<IJamApi>();
		Code = OfflineApi.Create<ICodeApi>();
		Forum = OfflineApi.Create<IForumApi>();
		Platform = OfflineApi.Create<IPlatformApi>();
		Workshop = OfflineApi.Create<IWorkshopApi>();
		Ai = OfflineApi.Create<IAiApi>( OfflineMode.Unreachable );
	}

}

class CustomJsonContentSerializer : IHttpContentSerializer
{
	static readonly System.Text.Json.JsonSerializerOptions ReadOptions = new( Sandbox.Services.ServiceJsonContext.WithFallback ) { PropertyNameCaseInsensitive = true };

	public async Task<T> FromHttpContentAsync<T>( HttpContent content, CancellationToken cancellationToken = default )
	{
		// Read as bytes, decoding to a string goes through the process-wide encoding providers
		ReadOnlySpan<byte> json = await content.ReadAsByteArrayAsync();

		if ( json.StartsWith( Encoding.UTF8.Preamble ) ) json = json[Encoding.UTF8.Preamble.Length..];
		if ( json.Trim( " \t\r\n"u8 ).IsEmpty ) return default;

		return System.Text.Json.JsonSerializer.Deserialize<T>( json, ReadOptions );
	}

	public string GetFieldNameForProperty( PropertyInfo propertyInfo )
	{
		if ( propertyInfo is null )
			throw new ArgumentNullException( nameof( propertyInfo ) );

		return propertyInfo.GetCustomAttributes<JsonPropertyNameAttribute>( true )
				   .Select( a => a.Name )
				   .FirstOrDefault();
	}

	public HttpContent ToHttpContent<T>( T values )
	{
		var content = new ByteArrayContent( System.Text.Json.JsonSerializer.SerializeToUtf8Bytes( values ) );
		content.Headers.ContentType = new MediaTypeHeaderValue( "application/json" );
		return content;

	}
}

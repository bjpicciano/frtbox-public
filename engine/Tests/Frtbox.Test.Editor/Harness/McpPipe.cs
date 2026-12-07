using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Frtbox.Test.Editor;

sealed class McpPipe : IDisposable
{
	readonly NamedPipeClientStream pipe;
	readonly StreamReader reader;
	int id;

	McpPipe( NamedPipeClientStream pipe )
	{
		this.pipe = pipe;
		reader = new StreamReader( pipe, new UTF8Encoding( false ) );
	}

	public static string PipeName( Process process ) => $"sbox-mcp-{process.Id}-{process.StartTime.ToUniversalTime().Ticks:x}";

	public static McpPipe? Connect( Process process, TimeSpan timeout, Func<bool>? abandon = null )
	{
		var name = PipeName( process );
		var clock = Stopwatch.StartNew();
		while ( clock.Elapsed < timeout && !process.HasExited && abandon?.Invoke() != true )
		{
			var pipe = new NamedPipeClientStream( ".", name, PipeDirection.InOut, PipeOptions.Asynchronous );
			try
			{
				pipe.Connect( 1000 );
				var client = new McpPipe( pipe );
				client.Call( "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "frtbox-editor-tests", ["version"] = "1" } }, TimeSpan.FromSeconds( 60 ) );
				client.Send( new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" } );
				return client;
			}
			catch ( Exception e ) when ( e is TimeoutException or IOException )
			{
				pipe.Dispose();
			}
		}

		return null;
	}

	public string Run( string code, TimeSpan? timeout = null )
	{
		var result = Call( "tools/call", new JsonObject { ["name"] = "run_csharp", ["arguments"] = new JsonObject { ["code"] = code } }, timeout ?? TimeSpan.FromMinutes( 2 ) );
		var text = string.Join( "\n", (result["content"]?.AsArray() ?? []).Select( x => x?["text"]?.GetValue<string>() ?? "" ) );
		if ( result["isError"]?.GetValue<bool>() == true ) throw new InvalidOperationException( $"script failed: {text}" );
		return text;
	}

	public string Tool( string name, JsonObject arguments, TimeSpan? timeout = null )
	{
		var result = Call( "tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments }, timeout ?? TimeSpan.FromMinutes( 1 ) );
		return string.Join( "\n", (result["content"]?.AsArray() ?? []).Select( x => x?["text"]?.GetValue<string>() ?? "" ) );
	}

	JsonNode Call( string method, JsonObject parameters, TimeSpan timeout )
	{
		var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = parameters };
		Send( request );

		using var cancel = new CancellationTokenSource( timeout );
		while ( true )
		{
			string? line;
			try
			{
				line = reader.ReadLineAsync( cancel.Token ).AsTask().GetAwaiter().GetResult();
			}
			catch ( OperationCanceledException )
			{
				throw new TimeoutException( $"{method} got no answer within {timeout}" );
			}

			if ( line is null ) throw new IOException( $"the editor closed its pipe during {method}" );

			var message = JsonNode.Parse( line );
			if ( message?["id"]?.GetValue<int>() != id ) continue;
			if ( message["error"] is { } error ) throw new InvalidOperationException( $"{method}: {error.ToJsonString()}" );
			return message["result"] ?? new JsonObject();
		}
	}

	void Send( JsonObject message )
	{
		var bytes = Encoding.UTF8.GetBytes( message.ToJsonString() + "\n" );
		pipe.Write( bytes );
		pipe.Flush();
	}

	public void Dispose()
	{
		reader.Dispose();
		pipe.Dispose();
	}

	public static string Json( object value ) => JsonSerializer.Serialize( value );
}

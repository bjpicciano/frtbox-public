#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Frtbox.Backend.Resources.Content;

internal sealed class VtexDefinition
{
	public sealed record Input( string Name, string File, bool Srgb, string Processor );

	public sealed record Channel( IReadOnlyList<string> Inputs, string Source, string Destination, string Algorithm, bool Srgb );

	public IReadOnlyList<Input> Inputs { get; init; } = [];
	public IReadOnlyList<Channel> Channels { get; init; } = [];
	public string Type { get; init; } = "2D";
	public string Format { get; init; } = "";

	public Input? Find( string name ) => Inputs.FirstOrDefault( i => i.Name == name );

	public static VtexDefinition Parse( string text )
	{
		var tokens = Tokens( text ).ToList();
		int at = 0;
		var root = Element( tokens, ref at );
		var inputs = new List<Input>();
		foreach ( var e in Elements( root, "m_inputTextureArray" ) )
		{
			var processor = Elements( e, "m_imageProcessorArray" ).Select( p => Text( p, "m_algorithm" ) ).FirstOrDefault( a => a.Length > 0 ) ?? "";
			inputs.Add( new Input( Text( e, "m_name" ), Text( e, "m_fileName" ), Text( e, "m_colorSpace" ) == "srgb", processor ) );
		}
		var channels = new List<Channel>();
		foreach ( var e in Elements( root, "m_textureOutputChannelArray" ) )
		{
			var names = e.TryGetValue( "m_inputTextureArray", out var list ) && list is List<object> l ? l.OfType<string>().ToList() : [];
			var mip = e.TryGetValue( "m_mipAlgorithm", out var m ) && m is Dictionary<string, object> mipElement ? Text( mipElement, "m_algorithm" ) : "";
			channels.Add( new Channel( names, Text( e, "m_srcChannels" ), Text( e, "m_dstChannels" ), mip, Text( e, "m_outputColorSpace" ) == "srgb" ) );
		}
		return new VtexDefinition { Inputs = inputs, Channels = channels, Type = Text( root, "m_outputTypeString" ), Format = Text( root, "m_outputFormat" ) };
	}

	static string Text( Dictionary<string, object> e, string key ) => e.TryGetValue( key, out var v ) && v is string s ? s : "";

	static IEnumerable<Dictionary<string, object>> Elements( Dictionary<string, object> e, string key ) =>
		e.TryGetValue( key, out var v ) && v is List<object> list ? list.OfType<Dictionary<string, object>>() : [];

	static Dictionary<string, object> Element( List<string> t, ref int at )
	{
		var e = new Dictionary<string, object>();
		if ( at < t.Count && t[at] != "{" ) at++;
		if ( at >= t.Count || t[at] != "{" ) return e;
		at++;
		while ( at < t.Count && t[at] != "}" )
		{
			var name = t[at++];
			if ( at >= t.Count ) break;
			var type = t[at++];
			if ( at < t.Count && t[at] == "{" )
			{
				at--; // the type is the nested element's class
				e[name] = Element( t, ref at );
			}
			else if ( at < t.Count && t[at] == "[" )
			{
				at++;
				var items = new List<object>();
				while ( at < t.Count && t[at] != "]" )
				{
					if ( t[at] == "," ) { at++; continue; }
					if ( type == "element_array" ) items.Add( Element( t, ref at ) );
					else items.Add( t[at++] );
				}
				at++;
				e[name] = items;
			}
			else if ( at < t.Count )
			{
				e[name] = t[at++];
			}
		}
		at++;
		return e;
	}

	static IEnumerable<string> Tokens( string text )
	{
		int i = 0;
		while ( i < text.Length )
		{
			char c = text[i];
			if ( char.IsWhiteSpace( c ) ) { i++; continue; }
			if ( c == '<' && text.AsSpan( i ).StartsWith( "<!--" ) )
			{
				int end = text.IndexOf( "-->", i, System.StringComparison.Ordinal );
				i = end < 0 ? text.Length : end + 3;
				continue;
			}
			if ( c is '{' or '}' or '[' or ']' or ',' ) { yield return c.ToString(); i++; continue; }
			if ( c == '"' )
			{
				var sb = new StringBuilder();
				i++;
				while ( i < text.Length && text[i] != '"' )
				{
					if ( text[i] == '\\' && i + 1 < text.Length ) i++;
					sb.Append( text[i++] );
				}
				i++;
				yield return sb.ToString();
				continue;
			}
			int start = i;
			while ( i < text.Length && !char.IsWhiteSpace( text[i] ) && text[i] is not ('{' or '}' or '[' or ']' or ',' or '"') ) i++;
			yield return text[start..i];
		}
	}
}

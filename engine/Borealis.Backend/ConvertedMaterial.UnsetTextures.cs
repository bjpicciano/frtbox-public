using Borealis.Slang;
using System.Linq;

namespace Borealis.Backend;

internal sealed partial class ConvertedMaterial
{
	Action<string> reportUnset;
	readonly HashSet<string> reportedUnset = new( StringComparer.OrdinalIgnoreCase );

	public void FillUnsetTextures( GpuTexture texture, Action<string> reportUnset )
	{
		FillUnsetTextures( texture );
		this.reportUnset = reportUnset;
	}

	// Native's material named a texture its shader reads but nothing set (Texture 'g_tAgeColor' doesn't exist in material ...), and said nothing of one its features leave out. Once per texture.
	private protected override void Writing()
	{
		if ( reportUnset is not { } report || unsetFill is not { } fill ) return;

		var features = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (name, value) in File?.Ints ?? new Dictionary<string, int>() )
		{
			if ( name.StartsWith( "F_", StringComparison.OrdinalIgnoreCase ) ) features[name] = value;
		}

		foreach ( var (name, value) in featuresSet ?? new Dictionary<string, int>() ) features[name] = value;
		rules.ApplyInPlace( features );

		foreach ( var name in ShownTextures( Shader, features ) )
		{
			if ( !ReferenceEquals( Texture( name ), fill ) ) continue;
			bool first;
			lock ( reportedUnset ) first = reportedUnset.Add( name );
			if ( first ) report( $"Texture '{name}' doesn't exist in material '{Name}'" );
		}
	}

	static readonly Dictionary<string, (PassModule Module, string[] Names)> shownTextures = new( StringComparer.OrdinalIgnoreCase );

	static string[] ShownTextures( string path, IReadOnlyDictionary<string, int> ints )
	{
		var module = ModuleOf( path );
		if ( module is null ) return [];

		var named = NamedFeatures( module );
		var features = new SortedDictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (name, value) in ints )
		{
			if ( named.Contains( name ) ) features[name] = value;
		}

		var key = path + "|" + string.Join( ",", features.Select( f => $"{f.Key}={f.Value}" ) );
		lock ( shownTextures )
		{
			if ( shownTextures.TryGetValue( key, out var known ) && ReferenceEquals( known.Module, module ) ) return known.Names;
		}

		string[] names = [.. MaterialInputs.Read( module, features ).ShownTextures.Select( t => t.Name )];
		lock ( shownTextures ) shownTextures[key] = (module, names);
		return names;
	}
}

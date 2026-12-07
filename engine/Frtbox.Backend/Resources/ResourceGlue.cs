using System;
using System.Linq;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Resources;

// A name that can't load is still a resource, its kind's error stand-in, as native's: the engine's wrappers rely on it to show feedback. Texture web streaming is a Facepunch service and is off.
internal sealed class ResourceGlue : IResourcesStatic
{
	bool IResourcesStatic.IsAnonymousResource( IntPtr handle ) => ResourceLibrary.EntryOf( Handles.Get( handle ) ) is null;

	IIMaterial IResourcesStatic.GetMaterial( string name, Guid guid ) => ResourceLibrary.Get( ResourceKind.Material, name, guid )?.Resource as IIMaterial;

	IIModel IResourcesStatic.GetModel( string name, Guid guid ) => ResourceLibrary.Get( ResourceKind.Model, name, guid )?.Resource as IIModel;

	string IResourcesStatic.GetModelResourceName( IIModel model ) => ResourceLibrary.EntryOf( model )?.Path ?? model?.GetModelName() ?? "";

	ICPhysicsData IResourcesStatic.GetPhysics( string name, Guid guid ) => ResourceLibrary.Get( ResourceKind.Physics, name, guid )?.Resource as ICPhysicsData;

	bool IResourcesStatic.IsModelProcedural( IIModel model ) => model is not null && ResourceLibrary.EntryOf( model ) is null;

	// A missing texture is the error texture under its name, as native's load gives; it isn't kept, so the file is found once it appears
	string IResourcesStatic.LoadTexture( string name, Guid guid, out Guid foundGuid, out int state )
	{
		var found = Texture( name, guid, out foundGuid, out state );
		if ( state != 0 || string.IsNullOrEmpty( name ) || !ResourceLibrary.HasFactory( ResourceKind.Texture ) ) return found;
		state = 2;
		return ResourceLibrary.Normalize( name );
	}

	string IResourcesStatic.GetMaterialTexture( IIMaterial material, string param, out Guid guid, out int state, out long id )
	{
		id = 0;
		string path = null;
		if ( material is Render.Material m )
		{
			if ( !string.IsNullOrEmpty( param ) ) m.Strings.TryGetValue( param, out path );
			else if ( !m.Strings.TryGetValue( "RepresentativeTexture", out path ) )
				path = m.Strings.FirstOrDefault( p => p.Key.StartsWith( "g_t", StringComparison.Ordinal ) ).Value;
		}

		return Texture( path, Guid.Empty, out guid, out state );
	}

	// Returns the name's length in UTF-8 and writes it only when it fits: the caller asks for a longer one as a string
	unsafe int IResourcesStatic.GetMaterialTextureName( IIMaterial material, string param, IntPtr buffer, int capacity, out Guid guid, out int state, out long id )
	{
		var name = ((IResourcesStatic)this).GetMaterialTexture( material, param, out guid, out state, out id ) ?? "";
		var length = System.Text.Encoding.UTF8.GetByteCount( name );
		if ( length <= capacity ) System.Text.Encoding.UTF8.GetBytes( name, new Span<byte>( (void*)buffer, capacity ) );
		return length;
	}

	static string Texture( string name, Guid guid, out Guid foundGuid, out int state )
	{
		var entry = string.IsNullOrEmpty( name ) ? null : ResourceLibrary.Get( ResourceKind.Texture, name, guid );
		foundGuid = entry?.Guid ?? Guid.Empty;
		state = entry is null ? 0 : entry.Resource is { IsError: true } ? 2 : 1;
		return entry?.Path ?? "";
	}

	bool IResourcesStatic.IsTextureWebStreamingActive() => false;

	bool IResourcesStatic.HasTextureWebStreamingRequests() => false;

	bool IResourcesStatic.PrefetchTextureWebStreaming( string path, string url, int size, int generation ) => false;

	int IResourcesStatic.CancelTextureWebStreamingPrefetch() => 0;

	void IResourcesStatic.SetTextureWebStreamingState( bool paused, int bytesPerSecond ) { }
}

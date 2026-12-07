using System.Text.Json.Nodes;

namespace Sandbox;

// Not a doc comment: the editor shows the type's description from its upstream part.
public partial class SceneFile
{
	// The fields older scene files had, which the upgraders read (and Title and Description, which they leave)
	static readonly HashSet<string> _ownKeys = Frtbox.KeptJson.PropertyNames( typeof( SceneFile ), "__version", "Title", "Description", "Id" );

	internal Frtbox.KeptJson Kept;

	protected override void OnJsonDeserialize( JsonObject node )
	{
		base.OnJsonDeserialize( node );
		Kept = Frtbox.KeptJson.Capture( node, false, _ownKeys.Contains );
	}

	protected override void OnJsonSerialize( JsonObject node )
	{
		base.OnJsonSerialize( node );
		Kept?.WriteTo( node );
	}
}

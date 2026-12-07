namespace Sandbox;

// Not a doc comment: the editor shows the type's description from its upstream part.
public partial class GameObject
{
	Frtbox.KeptJson _keptJson;

	// A prefab scene's root has its own keys, which PrefabScene reads and writes
	static readonly HashSet<string> _ownKeys = Frtbox.KeptJson.Keys( typeof( JsonKeys ), "__properties", "__variables" );
}

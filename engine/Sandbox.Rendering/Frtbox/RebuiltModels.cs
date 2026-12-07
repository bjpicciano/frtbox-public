using System.Runtime.CompilerServices;

namespace Frtbox;

// A model built in code is made in the background and shown once it is made. An object given a new one every frame (a mesh while its vertices are dragged) would have each replaced before it was shown, and keep drawing the mesh from before the drag until the rebuilding stopped: a model that replaces another within Frames of it, when that one also replaced another within Frames, is made at once. One replacement soon after an object's first model isn't rebuilding, and keeps drawing the mesh it replaces while the new one is made.
internal static class RebuiltModels
{
	const ulong Frames = 2;

	sealed class Given
	{
		public Model Model;
		public ulong Frame;
		public bool Soon;
	}

	static readonly ConditionalWeakTable<SceneObject, Given> given = new();

	[ThreadStatic] public static bool MakeNow;

	public static bool Replaces( SceneObject sceneObject, Model model, ulong frame )
	{
		if ( model is not { IsProcedural: true } ) return false;

		var last = given.GetOrCreateValue( sceneObject );
		if ( last.Model == model ) return false;

		var soon = last.Model is not null && frame - last.Frame <= Frames;
		var rebuilding = soon && last.Soon;
		last.Model = model;
		last.Frame = frame;
		last.Soon = soon;
		return rebuilding;
	}
}

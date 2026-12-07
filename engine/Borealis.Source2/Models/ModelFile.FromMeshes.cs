using System.Linq;

namespace Borealis.Source2.Models;

#pragma warning disable CS1591

public sealed partial class ModelFile
{
	// Each mesh's bones are the model's own in order: a model made in code has no remapping table to say otherwise.
	public ModelFile( IReadOnlyList<ModelMesh> meshes ) : this( [.. Enumerable.Range( 0, meshes.Max( x => (int?)x.Bones.Count ) ?? 0 ).Select( x => (short)x )], new ushort[meshes.Count] )
	{
		Meshes = meshes;
	}

	public static BodyGroup[] BodyGroupsOf( IReadOnlyList<string> meshGroups, IReadOnlyList<ModelMesh> meshes ) => MakeBodyGroups( meshGroups, [.. meshes] );
}

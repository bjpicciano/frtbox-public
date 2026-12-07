using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Frtbox.Import;
using Frtbox.Import.Meshes;
using Frtbox.Import.Models;
using N = System.Numerics;

namespace Frtbox.Backend.Animation;

// Stand-ins for the citizen's clothing, which isn't ours to ship. Each also carries a copy of the body parts its kind may
// hide, a little inside the body's own, so a garment that hides more than its shell covers never leaves a hole.
internal static class PlaceholderGarments
{
	public enum Kind { Shirt, Jacket, Trousers, Shorts, Dress, Shoes, Gloves, Hat, Hair }

	public const string Folder = "models/frtbox/garments/";

	public static string PathOf( Kind kind ) => $"{Folder}{kind.ToString().ToLowerInvariant()}.vmdl";

	public const string SkinMaterial = "materials/frtbox/mannequin/skin.vmat";

	// Smaller than the body's limbs, so the body draws over the copy where it's shown
	public const float UnderScale = 0.96f;

	public static string MaterialOf( Kind kind ) => $"materials/frtbox/garments/{kind.ToString().ToLowerInvariant()}.vmat";

	public static void Register()
	{
		foreach ( var kind in Enum.GetValues<Kind>() )
			ProceduralModels.Register( PathOf( kind ), async ( path, importer ) => Build( kind, path, await PlaceholderModel.DataFor( importer ).ConfigureAwait( false ) ) );
	}

	static readonly string[] torso = ["spine_0", "spine_1", "spine_2", "clavicle_L", "clavicle_R"];
	static readonly string[] sleeves = ["arm_upper_L", "arm_upper_R", "arm_lower_L", "arm_lower_R"];
	static readonly string[] hips = ["pelvis", "leg_upper_L", "leg_upper_R"];
	static readonly string[] shins = ["leg_lower_L", "leg_lower_R"];

	static (string[] Limbs, float Plus) Cover( Kind kind ) => kind switch
	{
		Kind.Shirt => ([.. torso, .. sleeves], 0.5f),
		// Over a shirt, so a little thicker than one
		Kind.Jacket => ([.. torso, .. sleeves], 1.0f),
		Kind.Trousers => ([.. hips, .. shins], 0.5f),
		Kind.Shorts => (hips, 0.6f),
		Kind.Dress => ([.. torso, .. hips], 0.9f),
		Kind.Shoes => (["ankle_L", "ankle_R"], 0.7f),
		Kind.Gloves => (["hand_L", "hand_R"], 0.4f),
		Kind.Hat or Kind.Hair => (["head"], 0.4f),
		_ => ([], 0),
	};

	public static string[] Hides( Kind kind ) => kind switch
	{
		Kind.Shirt or Kind.Jacket => ["Chest"],
		Kind.Trousers or Kind.Shorts => ["Legs"],
		Kind.Dress => ["Chest", "Legs"],
		Kind.Shoes => ["Feet"],
		Kind.Gloves => ["Hands"],
		Kind.Hat or Kind.Hair => ["Head"],
		_ => [],
	};

	// The upper chest's shell stops well short of the neck, as a collar does: a shell that far round it would swallow the head
	public static (N.Vector3 From, N.Vector3 To, float Radius) Shell( Kind kind, string limb, N.Vector3 from, N.Vector3 to, float radius, float scale )
	{
		if ( kind == Kind.Hat ) return (to + new N.Vector3( 0, 0, 0.5f ) * scale, to + new N.Vector3( 0, 0, 2.5f ) * scale, radius * 0.95f);
		if ( limb == "spine_2" ) to = from + (to - from) * 0.35f;
		return (from, to, radius + Cover( kind ).Plus * scale);
	}

	public static ModelData Build( Kind kind, string path = null, AnimatedModelData data = null )
	{
		data ??= PlaceholderCitizen.Data;
		var scale = CitizenRig.For( data ).Scale;
		var limbs = Cover( kind ).Limbs;
		var g = new PlaceholderModel.Geometry();
		foreach ( var (bone, a, b, radius) in PlaceholderCitizen.Limbs( data ) )
		{
			var name = data.Bones[bone].Name;
			if ( !limbs.Contains( name, StringComparer.OrdinalIgnoreCase ) ) continue;
			var firstIndex = g.Indices.Count;
			var (from, to, r) = Shell( kind, name, a, b, radius, scale );
			PlaceholderModel.Capsule( g, from, to, r );
			if ( kind == Kind.Hair ) CutFace( g, firstIndex, (a + b) / 2, radius );

			while ( g.Bones.Count < g.Positions.Count ) g.Bones.Add( bone );
		}

		var hides = Hides( kind );
		var under = new PlaceholderModel.Geometry();
		foreach ( var (bone, a, b, radius) in PlaceholderCitizen.Limbs( data ) )
		{
			if ( !hides.Contains( PlaceholderModel.RegionOf( data.Bones[bone].Name ) ) ) continue;
			PlaceholderModel.Capsule( under, a, b, radius * UnderScale );
			while ( under.Bones.Count < under.Positions.Count ) under.Bones.Add( bone );
		}

		var used = new SortedSet<int>();
		foreach ( var bone in g.Bones.Concat( under.Bones ).Distinct() )
			for ( var b = bone; b >= 0 && used.Add( b ); b = data.Bones[b].Parent ) { }
		var order = used.ToList();
		var index = new Dictionary<int, int>();
		var model = new ModelData { Path = path ?? PathOf( kind ) };
		foreach ( var b in order )
		{
			index[b] = model.Bones.Count;
			var parent = data.Bones[b].Parent;
			model.Bones.Add( new MeshBone( data.Bones[b].Name, parent >= 0 ? index[parent] : -1, PlaceholderModel.ToMatrix( data.BindModel[b] ) ) );
		}

		MeshSurface Surface( PlaceholderModel.Geometry geometry, string material ) => new()
		{
			Material = material,
			Positions = [.. geometry.Positions],
			Normals = [.. geometry.Normals],
			Tangents = [.. geometry.Tangents],
			UVs = [[.. geometry.UVs]],
			BoneIndices = [.. geometry.Bones.Select( b => index[b] )],
			BoneWeights = [.. Enumerable.Repeat( 1f, geometry.Bones.Count )],
			BonesPerVertex = 1,
			Indices = [.. geometry.Indices],
		};

		var mesh = new ModelMesh { Name = kind.ToString().ToLowerInvariant() };
		foreach ( var (geometry, material) in new[] { (g, MaterialOf( kind )), (under, SkinMaterial) } )
			if ( geometry.Indices.Count > 0 ) mesh.Surfaces.Add( new ModelSurface { Geometry = Surface( geometry, material ), SourceMaterial = material, Material = material } );
		model.Meshes.Add( mesh );
		model.Lods.Add( new ModelLod( 0, [0] ) );
		var positions = g.Positions.Concat( under.Positions ).ToList();
		if ( positions.Count > 0 )
		{
			model.BoundsMin = positions.Aggregate( N.Vector3.Min );
			model.BoundsMax = positions.Aggregate( N.Vector3.Max );
		}

		return model;
	}

	static void CutFace( PlaceholderModel.Geometry g, int firstIndex, N.Vector3 center, float radius )
	{
		var kept = new List<int>();
		for ( var t = firstIndex; t + 2 < g.Indices.Count; t += 3 )
		{
			var c = (g.Positions[g.Indices[t]] + g.Positions[g.Indices[t + 1]] + g.Positions[g.Indices[t + 2]]) / 3 - center;
			if ( c.X > 0.1f * radius && c.Z < 0.45f * radius ) continue;
			kept.AddRange( [g.Indices[t], g.Indices[t + 1], g.Indices[t + 2]] );
		}

		g.Indices.RemoveRange( firstIndex, g.Indices.Count - firstIndex );
		g.Indices.AddRange( kept );
	}
}

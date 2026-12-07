using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Frtbox.Import;
using Frtbox.Import.Meshes;
using Frtbox.Import.Models;
using N = System.Numerics;

namespace Frtbox.Backend.Animation;

internal static class PlaceholderModel
{
	public const string ResourcePath = "models/frtbox/placeholder_human.vmdl";

	public const string Material = "materials/frtbox/mannequin/mannequin_body.vmat";

	public static readonly string[] SkinTones = ["body_01", "body_02", "body_03", "body_04"];

	// Must match the engine's ModelPartsStandIn.StandInKey
	public const string StandInKey = "frtbox_stand_in";

	public static string SkinMaterial( string tone ) => $"materials/frtbox/mannequin/skin_{tone[^2..]}.vmat";

	const int Sides = 10, CapRings = 4;

	// Named as clothing hides them (Clothing.BodyGroups)
	public static readonly string[] Regions = ["Head", "Chest", "Legs", "Hands", "Feet"];

	public static string RegionOf( string bone ) => bone switch
	{
		"head" or "neck_0" => "Head",
		_ when bone.StartsWith( "hand_", StringComparison.Ordinal ) => "Hands",
		_ when bone.StartsWith( "ankle_", StringComparison.Ordinal ) || bone.StartsWith( "ball_", StringComparison.Ordinal ) => "Feet",
		_ when bone == "pelvis" || bone.StartsWith( "leg_", StringComparison.Ordinal ) => "Legs",
		_ => "Chest",
	};

	public static async Task<ModelData> Build( string path, AssetImporter importer ) => Build( path, await DataFor( importer ).ConfigureAwait( false ) );

	public static async Task<AnimatedModelData> DataFor( AssetImporter importer )
	{
		var skeleton = importer is null ? null : await ProjectSkeleton.For( importer ).ConfigureAwait( false );
		return skeleton is null ? null : made.GetValue( skeleton, Make );
	}

	static readonly ConditionalWeakTable<ProjectSkeleton.Skeleton, AnimatedModelData> made = new();

	static AnimatedModelData Make( ProjectSkeleton.Skeleton skeleton )
	{
		try
		{
			return PlaceholderCitizen.Build( skeleton.Bones );
		}
		catch ( ArgumentException e )
		{
			Runtime.Log( $"animation: the citizen skeleton in {skeleton.From.FirstOrDefault()} can't be used ({e.Message}); the placeholder human keeps its own" );
			return PlaceholderCitizen.Data;
		}
	}

	public static ModelData Build( string path = null, AnimatedModelData data = null )
	{
		data ??= PlaceholderCitizen.Data;
		var model = new ModelData { Path = path ?? ResourcePath };

		for ( var i = 0; i < data.BoneCount; i++ )
			model.Bones.Add( new MeshBone( data.Bones[i].Name, data.Bones[i].Parent, ToMatrix( data.BindModel[i] ) ) );

		// Each body group's last choice is empty: clothing hides the parts it covers and games hide the whole body
		var positions = new List<N.Vector3>();
		foreach ( var region in Regions )
		{
			var geometry = new Geometry();
			(int Bone, int First, int End)? head = null;
			foreach ( var (bone, a, b, radius) in PlaceholderCitizen.Limbs( data ) )
			{
				if ( RegionOf( data.Bones[bone].Name ) != region ) continue;
				var first = geometry.Positions.Count;
				Capsule( geometry, a, b, radius );
				while ( geometry.Bones.Count < geometry.Positions.Count ) geometry.Bones.Add( bone );
				if ( data.Bones[bone].Name == "head" ) head = (bone, first, geometry.Positions.Count);
			}

			positions.AddRange( geometry.Positions );
			var surface = new MeshSurface
			{
				Material = Material,
				Positions = geometry.Positions.ToArray(),
				Normals = geometry.Normals.ToArray(),
				Tangents = geometry.Tangents.ToArray(),
				UVs = [geometry.UVs.ToArray()],
				BoneIndices = geometry.Bones.ToArray(),
				BoneWeights = Enumerable.Repeat( 1f, geometry.Bones.Count ).ToArray(),
				BonesPerVertex = 1,
				Indices = geometry.Indices.ToArray(),
			};
			if ( head is { } h ) surface.Morphs = PlaceholderFace.Make( surface, h.First, h.End, data.BindModel[h.Bone].Position, CitizenRig.For( data ).Scale );

			var mesh = new ModelMesh { Name = region.ToLowerInvariant() };
			var part = new ModelSurface { Geometry = surface, SourceMaterial = Material, Material = Material };
			foreach ( var tone in SkinTones ) part.SkinMaterials[tone] = SkinMaterial( tone );
			mesh.Surfaces.Add( part );
			model.BodyGroups.Add( new ModelBodyGroup( region, false, [new ModelBodyGroupChoice( mesh.Name, [model.Meshes.Count] ), new ModelBodyGroupChoice( "", [] )] ) );
			model.Meshes.Add( mesh );
		}
		model.Lods.Add( new ModelLod( 0, [.. Enumerable.Range( 0, model.Meshes.Count )] ) );
		model.Skins.AddRange( SkinTones );

		// A stand-in: a mask saved with the model it replaces doesn't pick one choice of each body group here, and the engine
		// draws the default instead of reading it as this model's (ModelParts.Drawn)
		model.GameData.Add( new Frtbox.Assets.Models.GameDataSource( new Frtbox.Assets.Models.ModelDocNode { Class = "GenericGameData", Properties = new Frtbox.Assets.KeyValues.KVObject() }, StandInKey, new Frtbox.Assets.KeyValues.KVObject() ) );

		foreach ( var s in data.Sequences )
		{
			model.Animations.Add( new ModelAnimation
			{
				Name = s.Name,
				FrameRate = s.FrameRate,
				FrameCount = s.FrameCount,
				Looping = s.Looping,
				Tracks = s.Tracks.Select( t => new Frtbox.Import.Meshes.BoneTrack
				{
					Bone = t.Bone,
					Positions = t.Positions.Select( p => (N.Vector3)p ).ToArray(),
					Rotations = t.Rotations.Select( r => (N.Quaternion)r ).ToArray(),
					Scales = t.Scales.Select( x => (N.Vector3)x ).ToArray(),
				} ).ToList(),
			} );
		}

		foreach ( var a in data.Attachments )
			model.Attachments.Add( new ModelAttachment( a.Name, a.Bone >= 0 ? data.Bones[a.Bone].Name : "", ToMatrix( a.Local ), a.IgnoreRotation ) );

		var ragdoll = PlaceholderCitizen.Ragdoll( data );
		foreach ( var part in ragdoll.Parts )
		{
			foreach ( var shape in part.Shapes )
			{
				model.Collision.Add( new CollisionShape
				{
					Kind = CollisionShapeKind.Capsule,
					Name = part.Name,
					ParentBone = part.Name,
					SurfaceProperty = "flesh",
					Point0 = part.Transform.PointToWorld( shape.A ),
					Point1 = part.Transform.PointToWorld( shape.B ),
					Radius = shape.Radius,
				} );
			}
		}

		foreach ( var joint in ragdoll.Joints )
		{
			var parent = ragdoll.Parts[joint.Body1];
			var kind = joint.Kind == Frtbox.Backend.Physics.PhysicsAggregateDescription.JointKind.Hinge ? ModelJointKind.Hinge : ModelJointKind.Ball;
			model.Joints.Add( new ModelJoint( kind, parent.Name, ragdoll.Parts[joint.Body2].Name, ToMatrix( parent.Transform.ToWorld( joint.Frame1 ) ), joint.Swing, joint.TwistMin, joint.TwistMax ) );
		}

		// Hitboxes as the citizen has them, for traces that ask for hitboxes (ModelHitboxes)
		foreach ( var (bone, a, b, radius) in PlaceholderCitizen.Limbs() )
		{
			var bind = data.BindModel[bone];
			var name = data.Bones[bone].Name;
			model.Hitboxes.Add( new Frtbox.Assets.Models.HitboxSource
			{
				Node = new Frtbox.Assets.Models.ModelDocNode { Class = "Hitbox", Properties = new Frtbox.Assets.KeyValues.KVObject() },
				Kind = "Capsule",
				Name = name,
				ParentBone = name,
				Point0 = bind.PointToLocal( a ),
				Point1 = bind.PointToLocal( b ),
				Radius = radius,
				Tags = name == "head" ? "head" : "",
				SurfaceProperty = "flesh",
			} );
		}

		AttachedAnimation.Attach( model, data );
		model.BoundsMin = positions.Aggregate( N.Vector3.Min );
		model.BoundsMax = positions.Aggregate( N.Vector3.Max );
		return model;
	}

	internal sealed class Geometry
	{
		public readonly List<N.Vector3> Positions = [], Normals = [];
		public readonly List<N.Vector4> Tangents = [];
		public readonly List<N.Vector2> UVs = [];
		public readonly List<int> Bones = [], Indices = [];
	}

	// Counter-clockwise seen from outside; U runs around, V along; tangents point around (+U)
	internal static void Capsule( Geometry g, N.Vector3 a, N.Vector3 b, float radius )
	{
		var axis = b - a;
		var length = axis.Length();
		var up = length > 1e-3f ? axis / length : N.Vector3.UnitZ;
		var side = N.Vector3.Normalize( N.Vector3.Cross( up, MathF.Abs( up.Z ) < 0.9f ? N.Vector3.UnitZ : N.Vector3.UnitX ) );
		var forward = N.Vector3.Cross( up, side );

		var rings = new List<(N.Vector3 Center, float Height, float Radius)>();
		for ( var i = 0; i <= CapRings; i++ )
		{
			var angle = -MathF.PI / 2 + MathF.PI / 2 * i / CapRings;
			rings.Add( (a, MathF.Sin( angle ), MathF.Cos( angle )) );
		}
		for ( var i = 0; i <= CapRings; i++ )
		{
			var angle = MathF.PI / 2 * i / CapRings;
			rings.Add( (b, MathF.Sin( angle ), MathF.Cos( angle )) );
		}

		var start = g.Positions.Count;
		for ( var ring = 0; ring < rings.Count; ring++ )
		{
			var (center, height, r) = rings[ring];
			for ( var s = 0; s < Sides; s++ )
			{
				var t = MathF.Tau * s / Sides;
				var around = side * MathF.Cos( t ) + forward * MathF.Sin( t );
				var direction = up * height + around * r;
				g.Positions.Add( center + direction * radius );
				g.Normals.Add( N.Vector3.Normalize( direction ) );
				g.Tangents.Add( new N.Vector4( -side * MathF.Sin( t ) + forward * MathF.Cos( t ), 1 ) );
				g.UVs.Add( new N.Vector2( s / (float)Sides, 1 - ring / (float)(rings.Count - 1) ) );
			}
		}

		for ( var ring = 0; ring < rings.Count - 1; ring++ )
		{
			for ( var s = 0; s < Sides; s++ )
			{
				var i0 = start + ring * Sides + s;
				var i1 = start + ring * Sides + (s + 1) % Sides;
				var i2 = i0 + Sides;
				var i3 = i1 + Sides;
				g.Indices.AddRange( [i0, i1, i3, i0, i3, i2] );
			}
		}
	}

	// The importer's matrices are row-vector
	internal static N.Matrix4x4 ToMatrix( Transform t ) =>
		N.Matrix4x4.CreateScale( t.Scale ) * N.Matrix4x4.CreateFromQuaternion( t.Rotation ) * N.Matrix4x4.CreateTranslation( t.Position );
}

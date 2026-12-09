using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Physics;
using Sandbox;

namespace Frtbox.Backend.Animation;

// Written from scratch, no third-party art or data: Facepunch's citizen isn't ours to ship
internal static class PlaceholderCitizen
{
	public const float FrameRate = 30;

	// Seconds per cycle of two steps
	public const float WalkCycle = 0.8f, RunCycle = 0.6f, CrouchWalkCycle = 1.0f;

	public const float WalkSpeed = 80, RunSpeed = 200, CrouchWalkSpeed = 60;

	public const float PelvisHeight = 38, CodedHeight = 62;

	static readonly Lazy<AnimatedModelData> data = new( () => Build( Coded() ) );

	public static AnimatedModelData Data => data.Value;

	static readonly (string Name, string Parent, Vector3 Offset, float Radius)[] skeleton =
	[
		("pelvis", null, new( 0, 0, PelvisHeight ), 6),
		("spine_0", "pelvis", new( 0, 0, 4 ), 6),
		("spine_1", "spine_0", new( 0, 0, 6 ), 6.5f),
		("spine_2", "spine_1", new( 0, 0, 6 ), 7),
		("neck_0", "spine_2", new( 0, 0, 8 ), 2.5f),
		("head", "neck_0", new( 0, 0, 3 ), 4.5f),
		("clavicle_L", "spine_2", new( 0, 2, 6 ), 2),
		("arm_upper_L", "clavicle_L", new( 0, 5, 0 ), 2.2f),
		("arm_lower_L", "arm_upper_L", new( 0, 0, -11 ), 2),
		("hand_L", "arm_lower_L", new( 0, 0, -10 ), 1.8f),
		("hold_L", "hand_L", new( 1, -1, -3 ), 0.5f),
		("clavicle_R", "spine_2", new( 0, -2, 6 ), 2),
		("arm_upper_R", "clavicle_R", new( 0, -5, 0 ), 2.2f),
		("arm_lower_R", "arm_upper_R", new( 0, 0, -11 ), 2),
		("hand_R", "arm_lower_R", new( 0, 0, -10 ), 1.8f),
		("hold_R", "hand_R", new( 1, 1, -3 ), 0.5f),
		("leg_upper_L", "pelvis", new( 0, 4, -2 ), 3),
		("leg_lower_L", "leg_upper_L", new( 0, 0, -17 ), 2.5f),
		("ankle_L", "leg_lower_L", new( 0, 0, -16 ), 2),
		("ball_L", "ankle_L", new( 5, 0, -3 ), 1.5f),
		("leg_upper_R", "pelvis", new( 0, -4, -2 ), 3),
		("leg_lower_R", "leg_upper_R", new( 0, 0, -17 ), 2.5f),
		("ankle_R", "leg_lower_R", new( 0, 0, -16 ), 2),
		("ball_R", "ankle_R", new( 5, 0, -3 ), 1.5f),
	];

	public static readonly string[] CoreBones = [.. skeleton.Select( x => x.Name ).Where( x => !x.StartsWith( "hold_", StringComparison.Ordinal ) && !x.StartsWith( "ball_", StringComparison.Ordinal ) )];

	static readonly Dictionary<string, string> limbEnd = new( StringComparer.OrdinalIgnoreCase )
	{
		["pelvis"] = "spine_0",
		["spine_0"] = "spine_1",
		["spine_1"] = "spine_2",
		["spine_2"] = "neck_0",
		["neck_0"] = "head",
		["clavicle_L"] = "arm_upper_L",
		["arm_upper_L"] = "arm_lower_L",
		["arm_lower_L"] = "hand_L",
		["clavicle_R"] = "arm_upper_R",
		["arm_upper_R"] = "arm_lower_R",
		["arm_lower_R"] = "hand_R",
		["leg_upper_L"] = "leg_lower_L",
		["leg_lower_L"] = "ankle_L",
		["ankle_L"] = "ball_L",
		["leg_upper_R"] = "leg_lower_R",
		["leg_lower_R"] = "ankle_R",
		["ankle_R"] = "ball_R",
	};

	public static float RadiusOf( string bone ) => Array.Find( skeleton, x => string.Equals( x.Name, bone, StringComparison.OrdinalIgnoreCase ) ).Radius;

	public static List<(string Name, int Parent, Transform Model)> Coded()
	{
		var bones = new List<(string Name, int Parent, Transform Model)>();
		foreach ( var (name, parent, offset, _) in skeleton )
		{
			var p = parent is null ? -1 : bones.FindIndex( x => x.Name == parent );
			bones.Add( (name, p, new Transform( (p < 0 ? Vector3.Zero : bones[p].Model.Position) + offset )) );
		}

		return bones;
	}

	public static AnimatedModelData Build( IReadOnlyList<(string Name, int Parent, Transform Model)> bones )
	{
		var list = bones.ToList();
		var scale = CitizenRig.SizeOf( list.Find( x => x.Name == "head" ).Model.Position.z,
			list.Where( x => x.Name is "ankle_L" or "ankle_R" ).Select( x => x.Model.Position.z ) );
		foreach ( var (name, parent, offset, _) in skeleton )
		{
			if ( list.Exists( x => string.Equals( x.Name, name, StringComparison.OrdinalIgnoreCase ) ) ) continue;
			var p = list.FindIndex( x => string.Equals( x.Name, parent, StringComparison.OrdinalIgnoreCase ) );
			if ( p >= 0 ) list.Add( (name, p, new Transform( list[p].Model.Position + offset * scale )) );
		}

		var bare = AnimatedModelData.FromModelSpace( list );
		var rig = new CitizenRig( bare );
		var built = new AnimatedModelData( bare.Bones, rig.Clips, Attachments( bare, rig.Scale ), Boxes( bare, rig.Scale ) )
		{
			AnimGraph = CitizenGraph.ResourceNames[0],
			FlexControllers = PlaceholderFace.Morphs,
			BoneMasks = new Dictionary<string, IReadOnlyDictionary<string, float>>( StringComparer.OrdinalIgnoreCase )
			{
				["upper_body"] = new Dictionary<string, float> { ["pelvis"] = 0, ["spine_0"] = 1 },
				["arms"] = new Dictionary<string, float> { ["clavicle_L"] = 1, ["clavicle_R"] = 1 },
				["head"] = new Dictionary<string, float> { ["neck_0"] = 1 },
			},
		};
		CitizenRig.Share( built, rig );
		return built;
	}

	static List<ModelAttachmentPoint> Attachments( AnimatedModelData model, float scale )
	{
		var list = new List<ModelAttachmentPoint>();
		void On( string name, string bone, Vector3? offset = null )
		{
			var b = model.FindBone( bone );
			if ( b < 0 ) return;
			var local = offset is { } o ? model.BindModel[b].ToLocal( new Transform( model.BindModel[b].Position + o * scale ) ) : Transform.Zero;
			list.Add( new ModelAttachmentPoint( name, b, local ) );
		}

		On( "eyes", "head", new Vector3( 3.5f, 0, 3 ) );
		On( "hat", "head", new Vector3( 0, 0, 6 ) );
		On( "mouth", "head", new Vector3( 4, 0, -1 ) );
		On( "hand_R", "hold_R" );
		On( "hand_L", "hold_L" );
		On( "foot_R", "ankle_R" );
		On( "foot_L", "ankle_L" );
		On( "chest", "spine_2", new Vector3( 6, 0, 2 ) );
		return list;
	}

	static List<RenderBoneBox> Boxes( AnimatedModelData model, float scale )
	{
		var limbs = Limbs( model, scale ).ToDictionary( x => x.Bone );
		var boxes = new List<RenderBoneBox>();
		for ( var i = 0; i < model.BoneCount; i++ )
		{
			var (tip, r) = limbs.TryGetValue( i, out var limb ) ? (model.BindModel[i].PointToLocal( limb.To ), limb.Radius) : (Vector3.Zero, 0.5f * scale);
			boxes.Add( new RenderBoneBox( i, tip.ComponentMin( Vector3.Zero ) - new Vector3( r ), tip.ComponentMax( Vector3.Zero ) + new Vector3( r ) ) );
		}

		return boxes;
	}

	public static IEnumerable<(int Bone, System.Numerics.Vector3 From, System.Numerics.Vector3 To, float Radius)> Limbs( AnimatedModelData model = null, float? size = null )
	{
		model ??= Data;
		var scale = size ?? CitizenRig.For( model ).Scale;
		for ( var i = 0; i < model.BoneCount; i++ )
		{
			var name = model.Bones[i].Name;
			var radius = RadiusOf( name );
			if ( radius <= 0 || name.StartsWith( "hold_", StringComparison.OrdinalIgnoreCase ) ) continue;

			var from = model.BindModel[i].Position;
			var to = name == "head" ? from + new Vector3( 1, 0, 4 ) * scale
				: limbEnd.TryGetValue( name, out var end ) && model.FindBone( end ) is var e and >= 0 ? model.BindModel[e].Position : from;
			yield return (i, from, to, radius * scale);
		}
	}

	public static readonly string[] RightArm = ["clavicle_R", "arm_upper_R", "arm_lower_R", "hand_R", "hold_R"];
	public static readonly string[] LeftArm = ["clavicle_L", "arm_upper_L", "arm_lower_L", "hand_L", "hold_L"];

	public static string ClipFor( string name )
	{
		var n = (name ?? "").ToLowerInvariant();
		if ( n.Contains( "punch" ) || n.Contains( "melee" ) )
			return n.Contains( "left" ) ? "punch_left" : n.Contains( "right" ) || n.Contains( "attack" ) ? "punch_right" : "punch_stance";
		if ( n.Contains( "wave" ) ) return "wave";
		if ( n.Contains( "run" ) || n.Contains( "sprint" ) ) return "run_N";
		if ( n.Contains( "walk" ) ) return "walk_N";
		if ( n.Contains( "crouch" ) ) return "crouch_idle";
		if ( n.Contains( "jump" ) || n.Contains( "fall" ) ) return "jump_air";
		if ( n.Contains( "sit" ) ) return "sit_chair";
		if ( n.Contains( "fidget" ) || n.Contains( "examine" ) ) return "fidget";
		return "idle";
	}

	public static PhysicsAggregateDescription Ragdoll( AnimatedModelData model = null )
	{
		model ??= Data;
		var scale = CitizenRig.For( model ).Scale;
		var description = new PhysicsAggregateDescription();
		var parts = new Dictionary<string, int>();

		void Part( string bone, string tip, float mass )
		{
			var i = model.FindBone( bone );
			var radius = RadiusOf( bone ) * scale;
			var bind = model.BindModel[i];
			var part = new PhysicsAggregateDescription.Part { Name = bone, Transform = bind, Mass = mass };
			var end = bind.PointToLocal( tip is null ? bind.Position + Vector3.Up * radius : model.BindModel[model.FindBone( tip )].Position );
			part.Shapes.Add( new PhysicsAggregateDescription.Shape { Kind = PhysicsAggregateDescription.ShapeKind.Capsule, A = Vector3.Zero, B = end, Radius = radius } );
			parts[bone] = description.Parts.Count;
			description.Parts.Add( part );
		}

		Part( "pelvis", "spine_1", 15 );
		Part( "spine_2", "neck_0", 15 );
		Part( "head", null, 5 );
		foreach ( var side in new[] { "L", "R" } )
		{
			Part( $"arm_upper_{side}", $"arm_lower_{side}", 3 );
			Part( $"arm_lower_{side}", $"hand_{side}", 2 );
			Part( $"leg_upper_{side}", $"leg_lower_{side}", 8 );
			Part( $"leg_lower_{side}", $"ankle_{side}", 5 );
		}

		// Hinges turn about their frame's up axis: lay it along y, across the knee and elbow
		var acrossY = Rotation.FromAxis( new Vector3( 1, 0, 0 ), -90 );

		void Joint( PhysicsAggregateDescription.JointKind kind, string parent, string child, float min, float max, float swing = 0, Rotation? frame = null )
		{
			var a = parts[parent];
			var b = parts[child];
			var anchor = new Transform( model.BindModel[model.FindBone( child )].Position, frame ?? Rotation.Identity );
			description.Joints.Add( new PhysicsAggregateDescription.Joint
			{
				Kind = kind,
				Body1 = a,
				Body2 = b,
				Frame1 = description.Parts[a].Transform.ToLocal( anchor ),
				Frame2 = description.Parts[b].Transform.ToLocal( anchor ),
				EnableLimit = true,
				Min = min,
				Max = max,
				Swing = swing,
				TwistMin = min,
				TwistMax = max,
			} );
		}

		var ball = PhysicsAggregateDescription.JointKind.BallSocket;
		var hinge = PhysicsAggregateDescription.JointKind.Hinge;
		Joint( ball, "pelvis", "spine_2", -20, 20, 30 );
		Joint( ball, "spine_2", "head", -45, 45, 40 );
		foreach ( var side in new[] { "L", "R" } )
		{
			Joint( ball, "spine_2", $"arm_upper_{side}", -60, 60, 80 );
			Joint( hinge, $"arm_upper_{side}", $"arm_lower_{side}", -140, 0, frame: acrossY );
			Joint( ball, "pelvis", $"leg_upper_{side}", -20, 20, 60 );
			Joint( hinge, $"leg_upper_{side}", $"leg_lower_{side}", 0, 140, frame: acrossY );
		}

		return description;
	}
}

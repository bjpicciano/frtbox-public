using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Sandbox;
using static Frtbox.Backend.Animation.PlaceholderCitizen;

namespace Frtbox.Backend.Animation;

// Clips are turns about the model's axes from a stance, each carried by its parent's, so a knee bends forward on any skeleton however its bones are rolled
internal sealed class CitizenRig
{
	static readonly ConditionalWeakTable<AnimatedModelData, CitizenRig> rigs = new();

	public static CitizenRig For( AnimatedModelData model ) => rigs.GetValue( model, m => new CitizenRig( m ) );

	public static void Share( AnimatedModelData model, CitizenRig rig ) => rigs.AddOrUpdate( model, rig );

	// Degrees out from straight down: the hands clear of the hips, the feet a little apart
	public const float ArmSpread = 7, LegSpread = 2;

	readonly AnimatedModelData model;
	readonly Rotation[] parentStance;
	readonly Lazy<List<AnimationSequence>> clips;
	readonly Lazy<Dictionary<string, AnimationSequence>> clipsByName;
	readonly int pelvis;
	readonly int[] ankles;
	readonly float ground, lift;

	public float Scale { get; }

	public Transform[] Stance { get; }

	public Transform[] StanceModel { get; }

	public CitizenRig( AnimatedModelData model )
	{
		this.model = model;
		Scale = SizeOf( model.FindBone( "head" ) is var h and >= 0 ? model.BindModel[h].Position.z : float.NaN,
			new[] { "ankle_L", "ankle_R" }.Select( model.FindBone ).Where( b => b >= 0 ).Select( b => model.BindModel[b].Position.z ) );

		Stance = model.Bones.Select( b => b.Local ).ToArray();
		StanceModel = new Transform[model.BoneCount];
		ToModel( model, Stance, StanceModel );
		foreach ( var (side, sign) in new[] { ("L", 1f), ("R", -1f) } )
		{
			Hang( $"arm_upper_{side}", $"arm_lower_{side}", sign, ArmSpread );
			Hang( $"arm_lower_{side}", $"hand_{side}", sign, ArmSpread );
			Hang( $"leg_upper_{side}", $"leg_lower_{side}", sign, LegSpread );
			Hang( $"leg_lower_{side}", $"ankle_{side}", sign, LegSpread );
		}

		parentStance = new Rotation[model.BoneCount];
		for ( var i = 0; i < model.BoneCount; i++ )
			parentStance[i] = model.Bones[i].Parent is var p and >= 0 ? StanceModel[p].Rotation : Rotation.Identity;

		pelvis = model.FindBone( "pelvis" );
		ankles = new[] { "ankle_L", "ankle_R" }.Select( model.FindBone ).Where( b => b >= 0 ).ToArray();
		// The floor is where the bind pose stands; the stance's straightened legs reach a little further down
		ground = ankles.Length > 0 ? ankles.Min( a => model.BindModel[a].Position.z ) : 0;
		lift = ankles.Length > 0 ? ground - ankles.Min( a => StanceModel[a].Position.z ) : 0;

		clips = new( Build );
		clipsByName = new( () => clips.Value.GroupBy( c => c.Name, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase ) );
	}

	public static float SizeOf( float head, IEnumerable<float> ankles )
	{
		var low = ankles.DefaultIfEmpty( float.NaN ).Min();
		var size = (head - low) / CodedHeight;
		return float.IsFinite( size ) && size > 0.05f ? size : 1;
	}

	public IReadOnlyList<AnimationSequence> Clips => clips.Value;

	public AnimationSequence Clip( string name ) => name is not null && clipsByName.Value.TryGetValue( name, out var clip ) ? clip : null;

	public Rotation Local( int bone, Rotation turn ) => parentStance[bone].Inverse * turn * parentStance[bone] * Stance[bone].Rotation;

	public Rotation Turn( int bone, Rotation local ) => parentStance[bone] * local * Stance[bone].Rotation.Inverse * parentStance[bone].Inverse;

	public static void ToModel( AnimatedModelData model, ReadOnlySpan<Transform> local, Span<Transform> into )
	{
		for ( var i = 0; i < model.BoneCount; i++ )
		{
			var parent = model.Bones[i].Parent;
			into[i] = parent < 0 ? local[i] : into[parent].ToWorld( local[i] );
		}
	}

	void Hang( string bone, string tip, float side, float degrees )
	{
		var b = model.FindBone( bone );
		var t = model.FindBone( tip );
		if ( b < 0 || t < 0 ) return;

		var from = StanceModel[t].Position - StanceModel[b].Position;
		if ( from.LengthSquared < 1e-6f ) return;
		var spread = degrees * MathF.PI / 180;
		var to = new Vector3( 0, side * MathF.Sin( spread ), -MathF.Cos( spread ) );
		if ( Vector3.Dot( from.Normal, to ) > 0.99999f ) return;

		var turn = Rotation.FromToRotation( from.Normal, to );
		var parent = model.Bones[b].Parent is var p and >= 0 ? StanceModel[p].Rotation : Rotation.Identity;
		Stance[b] = Stance[b].WithRotation( parent.Inverse * turn * parent * Stance[b].Rotation );
		ToModel( model, Stance, StanceModel );
	}

	static Rotation Pitch( float degrees ) => Rotation.FromAxis( new Vector3( 0, 1, 0 ), degrees );
	static Rotation Roll( float degrees ) => Rotation.FromAxis( new Vector3( 1, 0, 0 ), degrees );
	static float Wave( float phase, float offset = 0 ) => MathF.Sin( (phase + offset) * MathF.Tau );

	// Pitch is about the model's y (positive swings a hanging limb's tip back, toward -x), then roll about x, in degrees
	AnimationSequence Clip( string name, float seconds, bool planted, Func<float, float> bob, params (string Bone, Func<float, float> Pitch, Func<float, float> Roll)[] curves )
	{
		var frames = Math.Max( 2, (int)MathF.Round( seconds * FrameRate ) + 1 );
		var count = model.BoneCount;
		var poses = new Transform[frames][];
		var posed = new Transform[count];
		var driven = curves.Select( c => (Bone: model.FindBone( c.Bone ), c.Pitch, c.Roll) ).Where( c => c.Bone >= 0 ).ToArray();

		for ( var f = 0; f < frames; f++ )
		{
			var phase = f / (float)(frames - 1);
			var local = (Transform[])Stance.Clone();
			foreach ( var (bone, pitch, roll) in driven )
				local[bone] = local[bone].WithRotation( Local( bone, Pitch( pitch?.Invoke( phase ) ?? 0 ) * Roll( roll?.Invoke( phase ) ?? 0 ) ) );

			if ( pelvis >= 0 )
			{
				var drop = (bob?.Invoke( phase ) ?? 0) * Scale;
				if ( planted && ankles.Length > 0 )
				{
					ToModel( model, local, posed );
					drop += ground - ankles.Min( a => posed[a].Position.z );
				}
				else
				{
					drop += lift;
				}

				local[pelvis] = local[pelvis].WithPosition( local[pelvis].Position + parentStance[pelvis].Inverse * new Vector3( 0, 0, drop ) );
			}

			poses[f] = local;
		}

		var tracks = new List<BoneTrack>();
		for ( var b = 0; b < count; b++ )
		{
			var bind = model.Bones[b].Local;
			var rotates = poses.Any( p => !Same( p[b].Rotation, bind.Rotation ) );
			if ( b != pelvis && !rotates ) continue;
			tracks.Add( new BoneTrack
			{
				Bone = model.Bones[b].Name,
				Positions = b == pelvis ? poses.Select( p => p[b].Position ).ToArray() : [],
				Rotations = rotates ? poses.Select( p => p[b].Rotation ).ToArray() : [],
			} );
		}

		return Moving( new AnimationSequence { Name = name, FrameRate = FrameRate, FrameCount = frames, Tracks = tracks } );
	}

	static bool Same( Rotation a, Rotation b ) => MathF.Abs( a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w ) > 1 - 1e-7f;

	static AnimationSequence Moving( AnimationSequence clip )
	{
		var speed = clip.Name switch { "walk_N" => WalkSpeed, "run_N" => RunSpeed, "crouch_walk_N" => CrouchWalkSpeed, _ => 0 };
		if ( speed == 0 && clip.Name != "Jump_Standing" ) return clip;

		ClipEvent Step( float phase, int foot ) => new( phase * clip.Duration, "AE_FOOTSTEP", new Dictionary<string, object>
		{
			["Foot"] = foot,
			["attachment"] = foot == 0 ? "foot_L" : "foot_R",
			["volume"] = clip.Name == "run_N" ? 1f : 0.5f,
		} );

		return new AnimationSequence
		{
			Name = clip.Name,
			FrameRate = clip.FrameRate,
			FrameCount = clip.FrameCount,
			Looping = clip.Looping,
			Tracks = clip.Tracks,
			Movement = new Vector3( speed, 0, 0 ),
			Events = [Step( 0.25f, 0 ), Step( 0.75f, 1 )],
		};
	}

	List<AnimationSequence> Build()
	{
		static (string, Func<float, float>, Func<float, float>) Leg( string side, float swing, float offset ) =>
			($"leg_upper_{side}", p => -swing * Wave( p, offset ), null);

		static (string, Func<float, float>, Func<float, float>) Knee( string side, float knee, float offset ) =>
			($"leg_lower_{side}", p => knee * MathF.Max( 0, Wave( p, offset + 0.25f ) ), null);

		static (string, Func<float, float>, Func<float, float>) Arm( string side, float swing, float offset ) =>
			($"arm_upper_{side}", p => swing * Wave( p, offset ), null);

		static (string, Func<float, float>, Func<float, float>) Elbow( string side, float bend ) =>
			($"arm_lower_{side}", _ => -bend, null);

		static (string, Func<float, float>, Func<float, float>) Hold( string bone, float pitch, float roll = 0 ) =>
			(bone, _ => pitch, _ => roll);

		return
		[
			Clip( "idle", 2, true, p => -0.2f * (1 - MathF.Cos( p * MathF.Tau )),
				("spine_1", p => -1.5f * Wave( p ), null), Arm( "L", 2, 0.25f ), Arm( "R", 2, 0.25f ), Elbow( "L", 5 ), Elbow( "R", 5 ) ),

			Clip( "walk_N", WalkCycle, true, null,
				Leg( "L", 25, 0 ), Leg( "R", 25, 0.5f ), Knee( "L", 35, 0 ), Knee( "R", 35, 0.5f ),
				Arm( "L", 15, 0 ), Arm( "R", 15, 0.5f ), Elbow( "L", 10 ), Elbow( "R", 10 ) ),

			Clip( "run_N", RunCycle, false, p => -2 - 1.2f * MathF.Cos( 2 * p * MathF.Tau ),
				("spine_0", _ => -8, null),
				("leg_upper_L", p => -5 - 30 * Wave( p ), null), ("leg_upper_R", p => -5 - 30 * Wave( p, 0.5f ), null),
				("leg_lower_L", p => 20 + 70 * MathF.Max( 0, Wave( p, 0.25f ) ), null), ("leg_lower_R", p => 20 + 70 * MathF.Max( 0, Wave( p, 0.75f ) ), null),
				Arm( "L", 25, 0 ), Arm( "R", 25, 0.5f ), Elbow( "L", 80 ), Elbow( "R", 80 ) ),

			Clip( "crouch_idle", 1, true, null,
				("spine_0", _ => -20, null), Hold( "leg_upper_L", -75 ), Hold( "leg_upper_R", -75 ), Hold( "leg_lower_L", 120 ), Hold( "leg_lower_R", 120 ),
				Hold( "ankle_L", -45 ), Hold( "ankle_R", -45 ), Elbow( "L", 30 ), Elbow( "R", 30 ) ),

			Clip( "crouch_walk_N", CrouchWalkCycle, true, null,
				("spine_0", _ => -20, null),
				("leg_upper_L", p => -75 - 20 * Wave( p ), null), ("leg_upper_R", p => -75 - 20 * Wave( p, 0.5f ), null),
				Hold( "leg_lower_L", 115 ), Hold( "leg_lower_R", 115 ), Hold( "ankle_L", -40 ), Hold( "ankle_R", -40 ),
				Arm( "L", 10, 0 ), Arm( "R", 10, 0.5f ), Elbow( "L", 30 ), Elbow( "R", 30 ) ),

			Clip( "jump_air", 1, false, null,
				Hold( "leg_upper_L", -30 ), Hold( "leg_upper_R", -10 ), Hold( "leg_lower_L", 50 ), Hold( "leg_lower_R", 30 ),
				Hold( "arm_upper_L", 0, -40 ), Hold( "arm_upper_R", 0, 40 ), Elbow( "L", 20 ), Elbow( "R", 20 ) ),

			// Facepunch's human has a clip of this name, and upstream's tests play it by name for its footsteps: a hop from foot to foot on the spot, timed as the walk
			Clip( "Jump_Standing", WalkCycle, false, p => 3 * MathF.Abs( Wave( p ) ),
				Leg( "L", 12, 0 ), Leg( "R", 12, 0.5f ), Knee( "L", 30, 0 ), Knee( "R", 30, 0.5f ), Elbow( "L", 15 ), Elbow( "R", 15 ) ),

			Clip( "fall", 1, false, null,
				Hold( "leg_upper_L", -10, -8 ), Hold( "leg_upper_R", 5, 8 ), Hold( "leg_lower_L", 15 ), Hold( "leg_lower_R", 10 ),
				Hold( "arm_upper_L", -30, -70 ), Hold( "arm_upper_R", -30, 70 ), Elbow( "L", 20 ), Elbow( "R", 20 ) ),

			Clip( "sit_chair", 1, true, null,
				Hold( "leg_upper_L", -90 ), Hold( "leg_upper_R", -90 ), Hold( "leg_lower_L", 90 ), Hold( "leg_lower_R", 90 ),
				Hold( "arm_upper_L", -20 ), Hold( "arm_upper_R", -20 ), Elbow( "L", 60 ), Elbow( "R", 60 ) ),

			Clip( "hold_one_handed", 1, true, null, Hold( "arm_upper_R", -80 ), Elbow( "R", 10 ) ),
			Clip( "hold_two_handed", 1, true, null,
				Hold( "arm_upper_R", -60, 10 ), Elbow( "R", 40 ), Hold( "arm_upper_L", -70, -35 ), Elbow( "L", 50 ) ),
			Clip( "wave", 2, true, null,
				("arm_upper_R", p => -150 * MathF.Sin( MathF.Min( p * 4, 1 ) * MathF.PI / 2 ) * (p > 0.85f ? (1 - p) / 0.15f : 1), p => 20 * Wave( p * 3 )),
				Elbow( "R", 30 ) ),
			Clip( "punch_stance", 1, true, _ => -1, Hold( "arm_upper_L", -40, -10 ), Elbow( "L", 110 ), Hold( "arm_upper_R", -30, 10 ), Elbow( "R", 120 ) ),
			Clip( "punch_left", 0.5f, true, _ => -1,
				("arm_upper_L", p => -40 - 50 * MathF.Sin( p * MathF.PI ), null), ("arm_lower_L", p => -110 * (1 - MathF.Sin( p * MathF.PI )), null),
				Hold( "arm_upper_R", -30, 10 ), Elbow( "R", 120 ) ),
			Clip( "punch_right", 0.5f, true, _ => -1,
				("arm_upper_R", p => -30 - 60 * MathF.Sin( p * MathF.PI ), null), ("arm_lower_R", p => -120 * (1 - MathF.Sin( p * MathF.PI )), null),
				Hold( "arm_upper_L", -40, -10 ), Elbow( "L", 110 ) ),
			Clip( "fidget", 3, true, p => -0.3f * Wave( p ),
				("spine_1", p => -3 * Wave( p ), p => 4 * Wave( p, 0.25f )), ("head", null, p => 8 * Wave( p * 2 )),
				Arm( "L", 6, 0 ), Arm( "R", 6, 0.5f ), Elbow( "L", 15 ), Elbow( "R", 15 ) ),
			Clip( "hold_melee", 1, true, null, Hold( "arm_upper_R", -20 ), Elbow( "R", 75 ) ),
			Clip( "hold_item", 1, true, null, Hold( "arm_upper_R", -35 ), Elbow( "R", 70 ), Hold( "arm_upper_L", -35 ), Elbow( "L", 70 ) ),
		];
	}
}

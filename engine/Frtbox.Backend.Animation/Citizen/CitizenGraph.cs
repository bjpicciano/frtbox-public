using System;
using Sandbox;
using static Frtbox.Backend.Animation.PlaceholderCitizen;

namespace Frtbox.Backend.Animation;

// Our own stand-in for the citizen's graph, which isn't ours to ship, with the parameters CitizenAnimationHelper sets
internal sealed class CitizenGraph : LegacyGraph
{
	public static readonly string[] ResourceNames = ["models/citizen/citizen.vanmgrph", "animgraphs/citizen.vanmgrph", "citizen"];

	// Declared before Instance, which reads it
	public static readonly string[] HoldTypes = ["none", "pistol", "rifle", "shotgun", "holditem", "melee_punch", "melee_weapons", "rpg", "physgun"];

	public static readonly CitizenGraph Instance = new();

	public const float AirFade = 0.15f, JumpHold = 0.3f, SitFade = 0.25f;
	public const float MaxHipTurn = 75, MaxBodyAim = 45, MaxHeadYaw = 75, MaxHeadPitch = 50;

	// Defaults as the citizen's own graph has them (aim_eyes 100 units ahead, hit_bone 20), which games read back
	CitizenGraph() : base( ResourceNames[0],
	[
		GraphParameter.Float( "move_groundspeed" ), GraphParameter.Float( "move_x" ), GraphParameter.Float( "move_y" ), GraphParameter.Float( "move_z" ),
		GraphParameter.Float( "wish_groundspeed" ), GraphParameter.Float( "wish_x" ), GraphParameter.Float( "wish_y" ), GraphParameter.Float( "wish_z" ),
		GraphParameter.Float( "move_rotationspeed" ), GraphParameter.Float( "move_shuffle" ),
		GraphParameter.Float( "duck" ), GraphParameter.Float( "voice" ), GraphParameter.Float( "speed_reload", 1 ),
		GraphParameter.Float( "sit_offset_height" ), GraphParameter.Float( "scale_height", 1 ),
		GraphParameter.Bool( "b_grounded", true ), GraphParameter.Bool( "b_sit" ), GraphParameter.Bool( "b_swim" ), GraphParameter.Bool( "b_noclip" ),
		GraphParameter.Bool( "b_weapon_lower" ), GraphParameter.Bool( "b_long_idle" ),
		GraphParameter.Trigger( "b_jump" ), GraphParameter.Trigger( "b_deploy" ), GraphParameter.Trigger( "b_attack" ), GraphParameter.Trigger( "b_reload" ),
		GraphParameter.Vector( "aim_eyes", new Vector3( 100, 0, 0 ) ), GraphParameter.Vector( "aim_head", Vector3.Forward ), GraphParameter.Vector( "aim_body", Vector3.Forward ),
		GraphParameter.Float( "aim_eyes_weight", 1 ), GraphParameter.Float( "aim_head_weight", 1 ), GraphParameter.Float( "aim_body_weight", 1 ),
		GraphParameter.Float( "aim_body_pitch" ),
		GraphParameter.Enum( "holdtype", HoldTypes ),
		GraphParameter.Enum( "holdtype_handedness", "both", "right", "left" ),
		GraphParameter.Enum( "move_style", "auto", "walk", "run" ),
		GraphParameter.Enum( "special_movement_states", "none", "ledgegrab", "roll", "slide" ),
		GraphParameter.Enum( "sit", "none", "chair1", "chair2", "chair3", "floor1", "floor2", "floor3", "floor4" ),
		GraphParameter.Trigger( "hit" ), GraphParameter.Int( "hit_bone", 20 ), GraphParameter.Vector( "hit_offset" ), GraphParameter.Vector( "hit_direction" ),
		GraphParameter.Float( "hit_strength" ),
		.. IkParameters( "hand_left" ), .. IkParameters( "hand_right" ), .. IkParameters( "foot_left" ), .. IkParameters( "foot_right" ),
	] )
	{
	}

	static GraphParameter[] IkParameters( string name ) =>
		[GraphParameter.Bool( $"ik.{name}.enabled" ), GraphParameter.Vector( $"ik.{name}.position" ), GraphParameter.Rotation( $"ik.{name}.rotation" )];

	public const float FlinchTime = 0.4f, MaxFlinch = 25, AttackTime = 0.5f, MaxWishReach = 35, FallSpeed = 150, MaxShuffle = 0.5f;

	public override GraphState CreateState( AnimatedModelData model ) => new State( this, model );

	static float GroundSpeed( GraphState s )
	{
		var speed = s.Float( "move_groundspeed" );
		return speed > 0 ? speed : new Vector2( s.Float( "move_x" ), s.Float( "move_y" ) ).Length;
	}

	public static float CycleRate( float speed, int style = 0 )
	{
		if ( style == 1 ) return speed / (WalkSpeed * WalkCycle);
		if ( style == 2 ) return speed / (RunSpeed * RunCycle);
		var run = Math.Clamp( (speed - WalkSpeed) / (RunSpeed - WalkSpeed), 0, 1 );
		var stride = WalkSpeed * WalkCycle + (RunSpeed * RunCycle - WalkSpeed * WalkCycle) * run;
		return speed / stride;
	}

	sealed class State : GraphState
	{
		readonly AnimatedModelData model;
		readonly CitizenRig rig;
		readonly AnimationSequence idle, walk, run, crouch, crouchWalk, air, fall, sit, holdOne, holdTwo, holdItem, holdMelee, guard, punch;
		readonly int pelvis, spine0, spine1, spine2, neck, head;
		readonly int[] rightArm, leftArm;
		Transform[] pose = [], layer = [], crouched = [];

		float idleTime, phase, airWeight, sitWeight, jumpTimer, fallWeight;
		float flinchTimer, flinchStrength, attackTimer;
		Vector3 flinchDirection;
		// The chain's parameter names are made once: the graph runs every frame and mustn't allocate
		readonly (string Enabled, string Position, string Rotation, int Upper, int Lower, int End)[] ikChains;

		public State( CitizenGraph graph, AnimatedModelData model ) : base( graph )
		{
			this.model = model;
			rig = CitizenRig.For( model );
			AnimationSequence Find( string name ) => model.FindSequence( name ) ?? rig.Clip( name );
			idle = Find( "idle" );
			walk = Find( "walk_N" );
			run = Find( "run_N" );
			crouch = Find( "crouch_idle" );
			crouchWalk = Find( "crouch_walk_N" );
			air = Find( "jump_air" );
			fall = Find( "fall" );
			punch = Find( "punch_right" );
			sit = Find( "sit_chair" );
			holdOne = Find( "hold_one_handed" );
			holdTwo = Find( "hold_two_handed" );
			holdItem = Find( "hold_item" );
			holdMelee = Find( "hold_melee" );
			guard = Find( "punch_stance" );

			pelvis = model.FindBone( "pelvis" );
			spine0 = model.FindBone( "spine_0" );
			spine1 = model.FindBone( "spine_1" );
			spine2 = model.FindBone( "spine_2" );
			neck = model.FindBone( "neck_0" );
			head = model.FindBone( "head" );
			rightArm = Array.ConvertAll( RightArm, model.FindBone );
			leftArm = Array.ConvertAll( LeftArm, model.FindBone );

			(string, string, string, int, int, int) Chain( string name, string upper, string lower, string end ) =>
				($"ik.{name}.enabled", $"ik.{name}.position", $"ik.{name}.rotation", model.FindBone( upper ), model.FindBone( lower ), model.FindBone( end ));
			ikChains =
			[
				Chain( "hand_left", "arm_upper_L", "arm_lower_L", "hand_L" ), Chain( "hand_right", "arm_upper_R", "arm_lower_R", "hand_R" ),
				Chain( "foot_left", "leg_upper_L", "leg_lower_L", "ankle_L" ), Chain( "foot_right", "leg_upper_R", "leg_lower_R", "ankle_R" ),
			];
		}

		void Sample( AnimationSequence clip, float time, Span<Transform> into )
		{
			if ( clip is null ) SequenceSampler.BindPose( model, into );
			else SequenceSampler.Sample( model, clip, clip.Duration > 0 ? time % clip.Duration : 0, into );
		}

		void Mix( AnimationSequence clip, float time, Span<Transform> into, float weight )
		{
			if ( weight <= 0 ) return;
			Sample( clip, time, layer );
			SequenceSampler.Blend( into, layer, weight );
		}

		public override void Evaluate( float dt, Span<Transform> local )
		{
			if ( pose.Length != local.Length )
			{
				pose = new Transform[local.Length];
				layer = new Transform[local.Length];
				crouched = new Transform[local.Length];
			}

			var speed = GroundSpeed( this );
			var forward = Float( "move_x" );
			var left = -Float( "move_y" );

			// The step cycle: backwards when moving more back than forward, so the feet keep up with the ground
			var heading = speed > 1 && (forward != 0 || left != 0) ? MathF.Atan2( left, forward ) * 180 / MathF.PI : 0;
			var backwards = MathF.Abs( heading ) > 90 + 1e-3f;
			var hipTurn = backwards ? heading - MathF.CopySign( 180, heading ) : heading;
			hipTurn = Math.Clamp( hipTurn, -MaxHipTurn, MaxHipTurn );

			var style = Int( "move_style" );

			var turnSpeed = MathF.Abs( Float( "move_rotationspeed" ) );
			var shuffle = speed < 10 ? Math.Clamp( turnSpeed / 360, 0, MaxShuffle ) * (1 - speed / 10) : 0;

			var rate = speed > 0 ? CycleRate( speed, style ) : 0;
			phase += (backwards ? -1 : 1) * rate * dt + (shuffle > 0 ? turnSpeed / 360 * dt : 0);
			phase -= MathF.Floor( phase );
			idleTime += dt;

			var walking = Math.Clamp( speed / WalkSpeed, 0, 1 );
			var running = style switch
			{
				1 => 0,
				2 => walking,
				_ => Math.Clamp( (speed - WalkSpeed) / (RunSpeed - WalkSpeed), 0, 1 ),
			};
			Sample( idle, idleTime, pose );
			Mix( walk, phase * WalkCycle, pose, MathF.Max( walking, shuffle ) );
			Mix( run, phase * RunCycle, pose, running );

			var duck = Math.Clamp( Float( "duck" ), 0, 1 );
			if ( duck > 0 )
			{
				Sample( crouch, idleTime, layer );
				layer.AsSpan().CopyTo( crouched );
				Sample( crouchWalk, phase * CrouchWalkCycle, layer );
				SequenceSampler.Blend( crouched, layer, Math.Clamp( speed / CrouchWalkSpeed, 0, 1 ) );
				SequenceSampler.Blend( pose, crouched, duck );
			}

			if ( Bool( "b_jump" ) ) jumpTimer = JumpHold;
			jumpTimer = MathF.Max( 0, jumpTimer - dt );
			var airborne = !Bool( "b_grounded" ) || jumpTimer > 0;
			airWeight = Approach( airWeight, airborne ? 1 : 0, dt / AirFade );
			Mix( air, 0, pose, airWeight );

			var falling = airborne && Float( "move_z" ) < -FallSpeed;
			fallWeight = Approach( fallWeight, falling ? 1 : 0, dt / AirFade );
			Mix( fall, 0, pose, MathF.Min( fallWeight, airWeight ) );

			if ( airWeight > 0 )
			{
				var wish = new Vector2( Float( "wish_x" ), -Float( "wish_y" ) ) / RunSpeed;
				var reach = new Vector2( Math.Clamp( wish.x, -1, 1 ), Math.Clamp( wish.y, -1, 1 ) ) * MaxWishReach * airWeight;
				// One call for each arm: an array of the two would be allocated every frame
				var reachAhead = Rotation.FromAxis( new Vector3( 0, 1, 0 ), -reach.x );
				Turn( rightArm[1], reachAhead * Rotation.FromAxis( new Vector3( 1, 0, 0 ), reach.y ) );
				Turn( leftArm[1], reachAhead * Rotation.FromAxis( new Vector3( 1, 0, 0 ), -reach.y ) );
			}

			var seated = Bool( "b_sit" ) || Int( "sit" ) != 0;
			sitWeight = Approach( sitWeight, seated ? 1 : 0, dt / SitFade );
			if ( sitWeight > 0 )
			{
				Sample( sit, 0, layer );
				if ( pelvis >= 0 ) layer[pelvis] = layer[pelvis].WithPosition( layer[pelvis].Position + new Vector3( 0, 0, Float( "sit_offset_height" ) ) );
				SequenceSampler.Blend( pose, layer, sitWeight );
			}

			var moving = Math.Clamp( speed / 10, 0, 1 ) * (1 - sitWeight);
			if ( hipTurn != 0 && moving > 0 )
			{
				Turn( pelvis, Rotation.FromAxis( Vector3.Up, hipTurn * moving ) );
				Turn( spine0, Rotation.FromAxis( Vector3.Up, -hipTurn * moving * 0.5f ) );
				Turn( spine1, Rotation.FromAxis( Vector3.Up, -hipTurn * moving * 0.5f ) );
			}

			var hold = Int( "holdtype" );
			if ( hold > 0 )
			{
				var clip = HoldTypes[Math.Min( hold, HoldTypes.Length - 1 )] switch
				{
					"rifle" or "shotgun" or "rpg" or "physgun" => holdTwo,
					"holditem" => holdItem,
					"melee_punch" => guard,
					"melee_weapons" => holdMelee,
					_ => holdOne,
				};
				var oneArmed = clip == holdOne || clip == holdMelee;

				Sample( clip, 0, layer );
				var weight = Bool( "b_weapon_lower" ) ? 1 / 3f : 1;
				if ( oneArmed && Int( "holdtype_handedness" ) == 2 )
				{
					for ( var i = 0; i < rightArm.Length; i++ )
						if ( rightArm[i] >= 0 && leftArm[i] >= 0 ) pose[leftArm[i]] = Transform.Lerp( pose[leftArm[i]], Mirror( rightArm[i], leftArm[i], layer[rightArm[i]] ), weight, true );
				}
				else
				{
					foreach ( var bone in rightArm ) Layer( bone, weight );
					if ( !oneArmed ) foreach ( var bone in leftArm ) Layer( bone, weight );
				}
			}

			if ( Bool( "b_attack" ) ) attackTimer = AttackTime;
			if ( attackTimer > 0 && punch is not null )
			{
				var elapsed = AttackTime - attackTimer;
				Sample( punch, elapsed / AttackTime * punch.Duration, layer );
				var weight = MathF.Min( 1, MathF.Min( elapsed, attackTimer ) / 0.05f );
				var leftHanded = Int( "holdtype_handedness" ) == 2;
				for ( var i = 0; i < rightArm.Length; i++ )
				{
					var (from, to) = leftHanded ? (rightArm[i], leftArm[i]) : (rightArm[i], rightArm[i]);
					if ( from >= 0 && to >= 0 ) pose[to] = Transform.Lerp( pose[to], leftHanded ? Mirror( from, to, layer[from] ) : layer[from], weight, true );
				}

				attackTimer = MathF.Max( 0, attackTimer - dt );
			}

			if ( Bool( "hit" ) )
			{
				flinchTimer = FlinchTime;
				flinchStrength = Math.Clamp( Float( "hit_strength" ), 0, 1 );
				flinchDirection = Vector( "hit_direction" ).WithZ( 0 );
			}

			if ( flinchTimer > 0 )
			{
				flinchTimer = MathF.Max( 0, flinchTimer - dt );
				var envelope = MathF.Sin( MathF.PI * (1 - flinchTimer / FlinchTime) );
				var axis = Vector3.Cross( Vector3.Up, flinchDirection );
				if ( axis.LengthSquared > 1e-6f )
				{
					var angle = MaxFlinch * flinchStrength * envelope;
					var bend = Rotation.FromAxis( axis.Normal, angle * 0.4f );
					Turn( spine1, bend );
					Turn( spine2, bend );
					Turn( neck, Rotation.FromAxis( axis.Normal, angle * 0.2f ) );
				}
			}

			var body = Aim( Vector( "aim_body" ), MaxBodyAim, 0, Float( "aim_body_weight" ) );
			var third = Rotation.Slerp( Rotation.Identity, body, 1 / 3f, false );
			Turn( spine0, third );
			Turn( spine1, third );
			Turn( spine2, third );

			var aimHead = Aim( Vector( "aim_head" ), MaxHeadYaw, MaxHeadPitch, Float( "aim_head_weight" ) );
			var headAim = aimHead * body.Inverse;
			Turn( neck, Rotation.Slerp( Rotation.Identity, headAim, 0.4f, false ) );
			Turn( head, Rotation.Slerp( Rotation.Identity, headAim, 0.6f, false ) );

			var scale = Float( "scale_height" );
			if ( pelvis >= 0 && scale > 0 && scale != 1 )
				pose[pelvis] = new Transform( pose[pelvis].Position * scale, pose[pelvis].Rotation, pose[pelvis].Scale * scale );

			Reach();
			pose.AsSpan().CopyTo( local );
		}

		// Mirrored as a turn from the stance, so it holds whichever way the two sides' bones are rolled
		Transform Mirror( int from, int to, Transform posed ) => pose[to].WithRotation( rig.Local( to, Reflect( rig.Turn( from, posed.Rotation ) ) ) );

		static Rotation Reflect( Rotation r ) => new( -r.x, r.y, -r.z, r.w );

		void Reach()
		{
			foreach ( var (enabled, position, rotation, upper, lower, end) in ikChains )
			{
				if ( upper < 0 || lower < 0 || end < 0 || !Bool( enabled ) ) continue;
				var target = Vector( position );
				var targetRotation = RotationValue( rotation );

				var parentOfUpper = ModelSpace( model.Bones[upper].Parent );
				var a = parentOfUpper.ToWorld( pose[upper] );
				var b = a.ToWorld( pose[lower] );
				var c = b.ToWorld( pose[end] );

				var upperLength = (b.Position - a.Position).Length;
				var lowerLength = (c.Position - b.Position).Length;
				var toTarget = target - a.Position;
				var reach = Math.Clamp( toTarget.Length, MathF.Abs( upperLength - lowerLength ) + 1e-3f, upperLength + lowerLength - 1e-3f );
				var direction = toTarget.Length > 1e-4f ? toTarget.Normal : (c.Position - a.Position).Normal;

				var pole = b.Position - a.Position;
				pole -= direction * Vector3.Dot( pole, direction );
				if ( pole.LengthSquared < 1e-6f ) pole = Vector3.Cross( direction, Vector3.Up ).LengthSquared > 1e-6f ? Vector3.Cross( direction, Vector3.Up ) : Vector3.Forward;
				pole = pole.Normal;

				var along = (upperLength * upperLength - lowerLength * lowerLength + reach * reach) / (2 * reach);
				var height = MathF.Sqrt( MathF.Max( 0, upperLength * upperLength - along * along ) );
				var middle = a.Position + direction * along + pole * height;
				var tip = a.Position + direction * reach;

				var aRotation = Rotation.FromToRotation( (b.Position - a.Position).Normal, (middle - a.Position).Normal ) * a.Rotation;
				var bWorld = new Transform( middle, aRotation * pose[lower].Rotation, b.Scale );
				var bRotation = Rotation.FromToRotation( (bWorld.ToWorld( pose[end] ).Position - middle).Normal, (tip - middle).Normal ) * bWorld.Rotation;

				pose[upper] = pose[upper].WithRotation( parentOfUpper.Rotation.Inverse * aRotation );
				pose[lower] = pose[lower].WithRotation( aRotation.Inverse * bRotation );
				pose[end] = pose[end].WithRotation( bRotation.Inverse * targetRotation );
			}
		}

		Transform ModelSpace( int bone )
		{
			return bone < 0 ? Transform.Zero : ModelSpace( model.Bones[bone].Parent ).ToWorld( pose[bone] );
		}

		void Layer( int bone, float weight )
		{
			if ( bone >= 0 ) pose[bone] = Transform.Lerp( pose[bone], layer[bone], weight, true );
		}

		void Turn( int bone, Rotation by )
		{
			if ( bone < 0 ) return;
			var frame = model.Bones[bone].Parent is var parent and >= 0 ? ModelSpace( parent ).Rotation : Rotation.Identity;
			pose[bone] = pose[bone].WithRotation( frame.Inverse * by * frame * pose[bone].Rotation );
		}

		static Rotation Aim( Vector3 direction, float maxYaw, float maxPitch, float weight )
		{
			if ( direction.LengthSquared < 1e-6f || weight <= 0 ) return Rotation.Identity;
			var yaw = Math.Clamp( MathF.Atan2( direction.y, direction.x ) * 180 / MathF.PI, -maxYaw, maxYaw );
			var pitch = Math.Clamp( MathF.Atan2( direction.z, new Vector2( direction.x, direction.y ).Length ) * 180 / MathF.PI, -maxPitch, maxPitch );
			weight = Math.Clamp( weight, 0, 1 );
			return Rotation.FromAxis( Vector3.Up, yaw * weight ) * Rotation.FromAxis( new Vector3( 0, 1, 0 ), -pitch * weight );
		}

		static float Approach( float value, float target, float step ) =>
			value < target ? MathF.Min( target, value + step ) : MathF.Max( target, value - step );
	}
}

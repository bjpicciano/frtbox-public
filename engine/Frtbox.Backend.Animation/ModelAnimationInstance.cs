using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Frtbox.Backend.Animation.Graph2;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Animation;

// "model" space is relative to the model: what native calls local space in GetLocalSpaceRenderBoneTransform and physics bones
internal sealed unsafe class ModelAnimationInstance : NativeObject, IModelAnimationInstance
{
	const float DefaultBlendTime = 0.2f;

	readonly AnimationPose* pose = (AnimationPose*)NativeMemory.AllocZeroed( (nuint)sizeof( AnimationPose ) );

	// Freed a grace period later (DeferredFree's): the renderer may still be reading them
	readonly List<(IntPtr Pointer, long Due)> retired = [];

	IIModel model;
	AnimatedModelData data;
	Transform modelToWorld = Transform.Zero;

	Transform[] sampled = [];
	Transform[] local = [];
	Transform[] animationModel = [];
	Transform[] renderModel = [];
	Transform[] world = [];
	Transform[] scratch = [];

	Transform[] worldOverride = [];
	bool[] hasWorldOverride = [];
	Transform[] physicsModel = [];
	bool[] hasPhysics = [];
	int physicsCount;

	bool previousPending;
	bool posed;

	readonly Player current = new();
	readonly Player fading = new();
	float fadeElapsed, fadeDuration;
	bool looping = true;
	bool blending;
	float playbackRate = 1;
	float deltaTime;
	bool useAnimGraph = true;

	LegacyGraph graph;
	GraphState graphState;
	IntPtr graphChanged;

	readonly FrameOutput output = new();
	readonly List<FiredEvent> pendingEvents = [];
	Vector3 rootMotion;

	float[] flexTarget = [], flexFrom = [], flexFade = [], flexElapsed = [];
	bool[] flexOverridden = [];
	// The value each override last set, which clearing keeps (it fades the weight back, as native's blend alpha): what Get reads
	float[] flexOverrideValue = [];

	GraphResource graph2;
	GraphController controller;
	IntPtr controllerCreated;
	float graph2Milliseconds;

	sealed class Player
	{
		public AnimationSequence Sequence;
		public float Cycle;

		public void Advance( float seconds, bool loop )
		{
			if ( Sequence is null ) return;

			var duration = Sequence.Duration;
			if ( duration <= 0 )
			{
				Cycle = loop ? 0 : 1;
				return;
			}

			var cycle = Cycle + seconds / duration;
			Cycle = loop ? cycle - MathF.Floor( cycle ) : Math.Clamp( cycle, 0, 1 );
		}

		public float Time => Sequence is null ? 0 : Cycle * Sequence.Duration;
	}

	public ModelAnimationInstance()
	{
		pose->Version = 1;
	}

	public AnimatedModelData Data => data;

	public ReadOnlySpan<Transform> WorldBones => world;

	public AnimationPose* Pose => pose;

	protected override bool DeferOnFree => true;

	protected override void OnFree()
	{
		controller?.Free();
		controller = null;
		NativeMemory.Free( pose->Bones );
		NativeMemory.Free( pose->PreviousBones );
		NativeMemory.Free( pose->FlexWeights );
		FreeRetired( all: true );
		NativeMemory.Free( pose );
		base.OnFree();
	}

	internal int RetiredArrays => retired.Count;

	void Retire( void* pointer )
	{
		if ( pointer is null ) return;
		var due = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(DeferredFree.GracePeriod.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
		retired.Add( ((IntPtr)pointer, due) );
	}

	// Runs on every update: a loop, not a capturing lambda, whose closure C# allocates on entry before any early return
	void FreeRetired( bool all )
	{
		if ( retired.Count == 0 ) return;
		var now = System.Diagnostics.Stopwatch.GetTimestamp();
		for ( int i = retired.Count - 1; i >= 0; i-- )
		{
			if ( !all && retired[i].Due > now ) continue;
			NativeMemory.Free( (void*)retired[i].Pointer );
			retired.RemoveAt( i );
		}
	}

	void IModelAnimationInstance.Destroy() { }

	void IModelAnimationInstance.SetModel( IIModel newModel, Transform modelToWorld )
	{
		this.modelToWorld = modelToWorld;
		if ( ReferenceEquals( newModel, model ) ) return;

		model = newModel;
		data = (newModel as IAnimatedModel)?.AnimationData;
		var count = data?.BoneCount ?? 0;

		sampled = new Transform[count];
		local = new Transform[count];
		animationModel = new Transform[count];
		renderModel = new Transform[count];
		world = new Transform[count];
		scratch = new Transform[count];
		worldOverride = new Transform[count];
		hasWorldOverride = new bool[count];
		physicsModel = new Transform[count];
		hasPhysics = new bool[count];
		physicsCount = 0;

		current.Sequence = null;
		current.Cycle = 0;
		fading.Sequence = null;
		graph = null;
		graphState = null;
		SetGraph( LegacyGraph.Find( data?.AnimGraph ) );
		// The old controller runs on the old model's bones: freed even when the new model names the same graph
		controller?.Free();
		controller = null;
		graph2 = null;
		SetGraph2( GraphLibrary.Load( data?.AnimGraph2 ) );

		if ( data is not null )
		{
			SequenceSampler.BindPose( data, sampled );
			sampled.AsSpan().CopyTo( local );
		}

		FreeRetired( all: false );
		Retire( pose->Bones );
		Retire( pose->PreviousBones );
		pose->Bones = count == 0 ? null : (Matrix3x4*)NativeMemory.Alloc( (nuint)(count * sizeof( Matrix3x4 )) );
		pose->PreviousBones = count == 0 ? null : (Matrix3x4*)NativeMemory.Alloc( (nuint)(count * sizeof( Matrix3x4 )) );
		pose->BoneCount = count;
		pose->Version++;

		var flex = data?.FlexControllers.Count ?? 0;
		Retire( pose->FlexWeights );
		pose->FlexWeights = flex == 0 ? null : (float*)NativeMemory.AllocZeroed( (nuint)(flex * sizeof( float )) );
		pose->FlexWeightCount = flex;
		flexTarget = new float[flex];
		flexFrom = new float[flex];
		flexFade = new float[flex];
		flexElapsed = new float[flex];
		flexOverridden = new bool[flex];
		flexOverrideValue = new float[flex];
		pendingEvents.Clear();
		posed = false;

		PoseBones();
	}

	void IModelAnimationInstance.SetTransform( Transform modelToWorld )
	{
		this.modelToWorld = modelToWorld;
		for ( var i = 0; i < world.Length; i++ )
		{
			world[i] = modelToWorld.ToWorld( renderModel[i] );
			pose->Bones[i] = Matrix3x4.From( world[i] );
		}
	}

	IntPtr IModelAnimationInstance.GetPose() => (IntPtr)pose;

	void IModelAnimationInstance.InitAnimation()
	{
		current.Cycle = 0;
		fading.Sequence = null;
	}

	void IModelAnimationInstance.Update( float dt )
	{
		deltaTime = dt * playbackRate;
		previousPending = true;
		FreeRetired( all: false );
		rootMotion = Vector3.Zero;
		if ( data is null ) return;
		UpdateFlex( dt );

		if ( !Graph2Plays && !GraphPlays && current.Sequence is { } playing )
		{
			output.Clear();
			var finished = !looping && current.Cycle >= 1;
			output.Crossed( playing, current.Time, deltaTime, looping );
			if ( !finished ) rootMotion = playing.Movement * deltaTime;
			pendingEvents.AddRange( output.Events );
		}

		current.Advance( deltaTime, looping );

		if ( fading.Sequence is not null )
		{
			fading.Advance( deltaTime, fading.Sequence.Looping && looping );
			fadeElapsed += Math.Abs( deltaTime );
			if ( fadeElapsed >= fadeDuration ) fading.Sequence = null;
		}

		if ( Graph2Plays )
		{
			var clock = System.Diagnostics.Stopwatch.GetTimestamp();
			controller.Instance.Update( deltaTime, sampled );
			graph2Milliseconds = (float)System.Diagnostics.Stopwatch.GetElapsedTime( clock ).TotalMilliseconds;
			pendingEvents.AddRange( controller.Instance.Output.Events );
			rootMotion = controller.Instance.Output.RootMotion;
			sampled.AsSpan().CopyTo( local );
			return;
		}

		if ( GraphPlays )
		{
			graphState.Evaluate( deltaTime, sampled );
			graphState.ResetTriggers();
			sampled.AsSpan().CopyTo( local );
			return;
		}

		Evaluate();
	}

	void Evaluate()
	{
		if ( GraphPlays || Graph2Plays ) return;

		if ( current.Sequence is null ) SequenceSampler.BindPose( data, sampled );
		else SequenceSampler.Sample( data, current.Sequence, current.Time, sampled );

		if ( fading.Sequence is not null && fadeDuration > 0 )
		{
			SequenceSampler.Sample( data, fading.Sequence, fading.Time, scratch );
			var weight = Math.Clamp( fadeElapsed / fadeDuration, 0, 1 );
			SequenceSampler.Blend( scratch, sampled, weight );
			scratch.AsSpan().CopyTo( sampled );
		}

		sampled.AsSpan().CopyTo( local );
	}

	bool GraphPlays => graphState is not null && useAnimGraph;

	bool Graph2Plays => controller is not null && useAnimGraph;

	void IModelAnimationInstance.SetBindPose()
	{
		previousPending = true;
		if ( data is null ) return;
		SequenceSampler.BindPose( data, sampled );
		sampled.AsSpan().CopyTo( local );
	}

	void IModelAnimationInstance.CalculateWorldSpaceBones() => PoseBones();

	void IModelAnimationInstance.FinishUpdate() { }

	void PoseBones()
	{
		if ( data is null ) return;
		TakePrevious();

		var bones = data.Bones;
		for ( var i = 0; i < bones.Count; i++ )
		{
			var parent = bones[i].Parent;

			if ( hasWorldOverride[i] )
			{
				var onModel = modelToWorld.ToLocal( worldOverride[i] );
				local[i] = parent < 0 ? onModel : renderModel[parent].ToLocal( onModel );
				hasWorldOverride[i] = false;
			}

			animationModel[i] = parent < 0 ? local[i] : animationModel[parent].ToWorld( local[i] );

			if ( hasPhysics[i] ) renderModel[i] = physicsModel[i];
			else renderModel[i] = parent < 0 ? local[i] : renderModel[parent].ToWorld( local[i] );
		}

		Publish();
	}

	void Publish()
	{
		for ( var i = 0; i < world.Length; i++ )
		{
			world[i] = modelToWorld.ToWorld( renderModel[i] );
			pose->Bones[i] = Matrix3x4.From( world[i] );
		}

		if ( !posed )
		{
			posed = true;
			if ( world.Length > 0 ) System.Buffer.MemoryCopy( pose->Bones, pose->PreviousBones, world.Length * sizeof( Matrix3x4 ), world.Length * sizeof( Matrix3x4 ) );
		}
	}

	void TakePrevious()
	{
		if ( !previousPending || !posed ) return;
		previousPending = false;
		if ( world.Length > 0 ) System.Buffer.MemoryCopy( pose->Bones, pose->PreviousBones, world.Length * sizeof( Matrix3x4 ), world.Length * sizeof( Matrix3x4 ) );
	}

	void IModelAnimationInstance.MergeFrom( IModelAnimationInstance parentInstance )
	{
		if ( data is null || parentInstance is not ModelAnimationInstance parent || parent.data is null ) return;
		TakePrevious();

		var map = BoneMerge.Map( data, parent.data );
		var bones = data.Bones;
		for ( var i = 0; i < bones.Count; i++ )
		{
			var p = bones[i].Parent;
			if ( map[i] >= 0 )
			{
				renderModel[i] = modelToWorld.ToLocal( parent.world[map[i]] );
				animationModel[i] = modelToWorld.ToLocal( parent.modelToWorld.ToWorld( parent.animationModel[map[i]] ) );
				local[i] = p < 0 ? renderModel[i] : renderModel[p].ToLocal( renderModel[i] );
			}
			else
			{
				renderModel[i] = p < 0 ? local[i] : renderModel[p].ToWorld( local[i] );
				animationModel[i] = p < 0 ? local[i] : animationModel[p].ToWorld( local[i] );
			}
		}

		Publish();
	}

	bool Valid( int bone ) => (uint)bone < (uint)world.Length;

	int Bone( string name ) => data?.FindBone( name ) ?? -1;

	void IModelAnimationInstance.SetWorldSpaceRenderBoneTransform( int bone, Transform tx )
	{
		if ( !Valid( bone ) ) return;

		// Folded into the local pose by the next CalculateWorldSpaceBones, relative to the parent as it is then; drawn now
		worldOverride[bone] = tx;
		hasWorldOverride[bone] = true;
		world[bone] = tx;
		renderModel[bone] = modelToWorld.ToLocal( tx );
		pose->Bones[bone] = Matrix3x4.From( tx );
	}

	Transform IModelAnimationInstance.GetWorldSpaceRenderBoneTransform( int bone ) => Valid( bone ) ? world[bone] : Transform.Zero;
	Transform IModelAnimationInstance.GetWorldSpaceRenderBoneTransform( string bone ) => Valid( Bone( bone ) ) ? world[Bone( bone )] : Transform.Zero;

	Transform IModelAnimationInstance.GetWorldSpaceRenderBonePreviousTransform( int bone ) => Valid( bone ) ? Previous( bone ) : Transform.Zero;
	Transform IModelAnimationInstance.GetWorldSpaceRenderBonePreviousTransform( string bone ) => Valid( Bone( bone ) ) ? Previous( Bone( bone ) ) : Transform.Zero;

	Transform Previous( int bone ) => FromMatrix( pose->PreviousBones[bone] );

	Transform IModelAnimationInstance.GetLocalSpaceRenderBoneTransform( int bone ) => Valid( bone ) ? renderModel[bone] : Transform.Zero;
	Transform IModelAnimationInstance.GetLocalSpaceRenderBoneTransform( string bone ) => Valid( Bone( bone ) ) ? renderModel[Bone( bone )] : Transform.Zero;

	Transform IModelAnimationInstance.GetWorldSpaceAnimationTransform( int bone ) => Valid( bone ) ? modelToWorld.ToWorld( animationModel[bone] ) : Transform.Zero;

	int Bone( StringToken name ) => data?.FindBone( name ) ?? -1;

	bool IModelAnimationInstance.TryGetWorldSpaceRenderBoneTransform( StringToken name, out Transform tx ) => Found( Bone( name ), world, out tx );
	bool IModelAnimationInstance.TryGetLocalSpaceRenderBoneTransform( StringToken name, out Transform tx ) => Found( Bone( name ), renderModel, out tx );

	bool IModelAnimationInstance.TryGetWorldSpaceAnimationTransform( StringToken name, out Transform tx )
	{
		var bone = Bone( name );
		tx = Valid( bone ) ? modelToWorld.ToWorld( animationModel[bone] ) : Transform.Zero;
		return Valid( bone );
	}

	bool Found( int bone, Transform[] pose, out Transform tx )
	{
		tx = Valid( bone ) ? pose[bone] : Transform.Zero;
		return Valid( bone );
	}

	void IModelAnimationInstance.GetWorldSpaceRenderBoneTransforms( int count, IntPtr dest ) => Fill( world, count, dest );

	void IModelAnimationInstance.GetWorldSpaceRenderBonePreviousTransforms( int count, IntPtr dest )
	{
		if ( dest == IntPtr.Zero ) return;
		var output = new Span<Transform>( (void*)dest, count );
		for ( var i = 0; i < count; i++ ) output[i] = i < world.Length ? Previous( i ) : Transform.Zero;
	}

	static void Fill( ReadOnlySpan<Transform> source, int count, IntPtr dest )
	{
		if ( dest == IntPtr.Zero || count <= 0 ) return;
		var output = new Span<Transform>( (void*)dest, count );
		var n = Math.Min( count, source.Length );
		source[..n].CopyTo( output );
		output[n..].Fill( Transform.Zero );
	}

	int IModelAnimationInstance.GetClosestBoneIndex( Vector3 point )
	{
		var best = -1;
		var bestDistance = float.MaxValue;
		for ( var i = 0; i < world.Length; i++ )
		{
			var d = world[i].Position.DistanceSquared( point );
			if ( d < bestDistance )
			{
				bestDistance = d;
				best = i;
			}
		}

		return best;
	}

	Transform IModelAnimationInstance.GetParentSpaceBone( int bone ) => Valid( bone ) ? ParentSpace( bone ) : Transform.Zero;

	Transform ParentSpace( int bone )
	{
		var parent = data.Bones[bone].Parent;
		return parent < 0 ? renderModel[bone] : renderModel[parent].ToLocal( renderModel[bone] );
	}

	void IModelAnimationInstance.GetParentSpaceBones( int count, IntPtr dest )
	{
		if ( dest == IntPtr.Zero || count <= 0 ) return;
		var output = new Span<Transform>( (void*)dest, count );
		for ( var i = 0; i < count; i++ ) output[i] = i < world.Length ? ParentSpace( i ) : Transform.Zero;
	}

	void IModelAnimationInstance.SetParentSpaceBone( int bone, Transform tx )
	{
		if ( !Valid( bone ) ) return;
		local[bone] = tx;
		hasWorldOverride[bone] = false;
	}

	void IModelAnimationInstance.ClearPhysicsBones()
	{
		Array.Clear( hasPhysics );
		physicsCount = 0;
	}

	void IModelAnimationInstance.SetPhysicsBone( ushort bone, Transform transform )
	{
		if ( !Valid( bone ) ) return;
		if ( !hasPhysics[bone] ) physicsCount++;
		hasPhysics[bone] = true;
		physicsModel[bone] = transform;
	}

	bool IModelAnimationInstance.HasPhysicsBones() => physicsCount > 0;

	bool IModelAnimationInstance.SBox_GetAttachment( StringToken name, bool worldspace, out Transform tx )
	{
		tx = Transform.Zero;
		var attachment = data?.FindAttachment( StringToken.GetValue( name.Value ) );
		if ( attachment is null ) return false;

		var onModel = Valid( attachment.Bone ) ? renderModel[attachment.Bone].ToWorld( attachment.Local ) : attachment.Local;
		if ( attachment.IgnoreRotation ) onModel = onModel.WithRotation( attachment.Local.Rotation );

		tx = worldspace ? modelToWorld.ToWorld( onModel ) : onModel;
		return true;
	}

	void SetGraph( LegacyGraph newGraph )
	{
		if ( ReferenceEquals( newGraph, graph ) ) return;
		graph = newGraph;
		graphState = newGraph is not null && data is not null ? newGraph.CreateState( data ) : null;
		NotifyGraphChanged();
	}

	void NotifyGraphChanged()
	{
		if ( graphChanged != IntPtr.Zero ) ((delegate* unmanaged[Stdcall]< IntPtr, void >)graphChanged)( IntPtr.Zero );
	}

	public GraphState Graph => graphState;

	void IModelAnimationInstance.SetAnimGraph( string name ) => SetGraph( LegacyGraph.Find( name ) );
	void IModelAnimationInstance.SetAnimGraph( IHAnimationGraph handle ) => SetGraph( handle as LegacyGraph );
	IHAnimationGraph IModelAnimationInstance.GetAnimGraph() => graph;

	void IModelAnimationInstance.SetAnimGraphChangedCallback( IntPtr callback )
	{
		graphChanged = callback;

		// Managed registers after SetModel, and reads the model's default graph only when told
		if ( graph is not null ) NotifyGraphChanged();
	}

	IIAnimParameterInstance IModelAnimationInstance.GetAnimParameter( string name ) => graphState?.Parameter( name );
	IIAnimParameterInstance IModelAnimationInstance.GetAnimParameter( int index ) => graphState?.Parameter( index );
	void IModelAnimationInstance.ResetGraphParameters() => graphState?.ResetParameters();

	void IModelAnimationInstance.SetShouldUseAnimGraph( bool enabled ) => useAnimGraph = enabled;
	bool IModelAnimationInstance.GetShouldUseAnimGraph() => useAnimGraph;

	// No name (null, as native's) when no sequence plays: one set by a name the model hasn't is none
	string IModelAnimationInstance.GetSequence() => current.Sequence?.Name;

	void IModelAnimationInstance.SetSequence( string name )
	{
		var sequence = data?.FindSequence( name );
		if ( ReferenceEquals( sequence, current.Sequence ) ) return;

		if ( blending && current.Sequence is not null && sequence is not null )
		{
			fading.Sequence = current.Sequence;
			fading.Cycle = current.Cycle;
			fadeElapsed = 0;
			fadeDuration = sequence.FadeInTime > 0 ? sequence.FadeInTime : DefaultBlendTime;
		}
		else
		{
			fading.Sequence = null;
		}

		current.Sequence = sequence;
		current.Cycle = 0;
		if ( data is not null ) Evaluate();
	}

	float IModelAnimationInstance.GetSequenceDuration() => current.Sequence?.Duration ?? 0;
	float IModelAnimationInstance.GetSequenceCycle() => current.Cycle;

	void IModelAnimationInstance.SetSequenceCycle( float cycle )
	{
		if ( !float.IsFinite( cycle ) ) return;
		current.Cycle = looping ? cycle - MathF.Floor( cycle ) : Math.Clamp( cycle, 0, 1 );
		if ( data is not null ) Evaluate();
	}

	void IModelAnimationInstance.SetSequenceLooping( bool value ) => looping = value;
	bool IModelAnimationInstance.IsSequenceFinished() => current.Sequence is not null && !looping && current.Cycle >= 1;
	void IModelAnimationInstance.SetSequenceBlending( bool value ) => blending = value;

	float IModelAnimationInstance.GetPlaybackRate() => playbackRate;
	void IModelAnimationInstance.SetPlaybackRate( float rate ) => playbackRate = float.IsFinite( rate ) ? rate : 1;

	float IModelAnimationInstance.GetDeltaTime() => deltaTime;

	Transform IModelAnimationInstance.GetRootMotion() => new( rootMotion );

	int IModelAnimationInstance.PendingAnimationEvents() => pendingEvents.Count;

	// callback: void( const char* type, float cycle, float time, KeyValues3* data ), the data alive for the call
	void IModelAnimationInstance.RunAnimationEvents( IntPtr callback )
	{
		if ( callback == IntPtr.Zero || pendingEvents.Count == 0 ) return;
		var call = (delegate* unmanaged[Stdcall]< IntPtr, float, float, IntPtr, void >)callback;
		var events = pendingEvents.ToArray();
		pendingEvents.Clear();

		foreach ( var fired in events )
		{
			var kv = EventData( fired.Event );
			try { call( Utf8( fired.Event.Name ), fired.Cycle, fired.Time, kv.Handle ); }
			finally { kv.Free(); }
		}
	}

	static Frtbox.Backend.Resources.KeyValues3Node EventData( ClipEvent e )
	{
		var table = new Frtbox.Backend.Resources.KeyValues3Node();
		table.SetTable();
		foreach ( var (name, value) in e.Data ?? new Dictionary<string, object>() )
		{
			var member = table.Member( name, true );
			switch ( value )
			{
				case bool b: member.SetBool( b ); break;
				case int i: member.SetInt( i ); break;
				case long l: member.SetInt( l ); break;
				case float f: member.SetDouble( f ); break;
				case double d: member.SetDouble( d ); break;
				case Vector3 v:
					member.SetArray();
					member.Add().SetDouble( v.x );
					member.Add().SetDouble( v.y );
					member.Add().SetDouble( v.z );
					break;
				default: member.SetString( value?.ToString() ?? "" ); break;
			}
		}

		return table;
	}

	static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IntPtr> utf8 = new( StringComparer.Ordinal );

	// Lives as long as the process: managed caches the strings it reads by pointer
	static IntPtr Utf8( string text ) => utf8.GetOrAdd( text ?? "", static t => Marshal.StringToCoTaskMemUTF8( t ) );

	int Flex( StringToken name )
	{
		var n = StringToken.GetValue( name.Value );
		if ( data is null || n is null ) return -1;
		for ( var i = 0; i < data.FlexControllers.Count; i++ )
			if ( string.Equals( data.FlexControllers[i], n, StringComparison.OrdinalIgnoreCase ) ) return i;
		return -1;
	}

	void SetFlex( int i, float weight, float fade, bool overridden )
	{
		if ( (uint)i >= (uint)flexTarget.Length ) return;
		flexFrom[i] = pose->FlexWeights[i];
		flexTarget[i] = weight;
		flexFade[i] = MathF.Max( 0, fade );
		flexElapsed[i] = 0;
		flexOverridden[i] = overridden;
		if ( flexFade[i] <= 0 ) pose->FlexWeights[i] = weight;
	}

	void UpdateFlex( float dt )
	{
		for ( var i = 0; i < flexTarget.Length; i++ )
		{
			if ( flexFade[i] <= 0 ) { pose->FlexWeights[i] = flexTarget[i]; continue; }
			flexElapsed[i] += dt;
			var t = Math.Clamp( flexElapsed[i] / flexFade[i], 0, 1 );
			pose->FlexWeights[i] = flexFrom[i] + (flexTarget[i] - flexFrom[i]) * t;
		}
	}

	void SetFlexOverride( int i, float weight, float fade )
	{
		if ( (uint)i >= (uint)flexOverrideValue.Length ) return;
		flexOverrideValue[i] = weight;
		SetFlex( i, weight, fade, true );
	}

	void IModelAnimationInstance.SBox_SetFlexOverride( StringToken name, float weight, float fade ) => SetFlexOverride( Flex( name ), weight, fade );
	void IModelAnimationInstance.SBox_SetFlexOverride( int id, float weight, float fade ) => SetFlexOverride( id, weight, fade );
	float IModelAnimationInstance.SBox_GetFlexOverride( int id ) => (uint)id < (uint)flexOverrideValue.Length ? flexOverrideValue[id] : 0;
	float IModelAnimationInstance.SBox_GetFlexOverride( StringToken name ) => Flex( name ) is var i and >= 0 ? flexOverrideValue[i] : 0;

	void IModelAnimationInstance.SBox_ClearFlexOverride( float fade )
	{
		for ( var i = 0; i < flexTarget.Length; i++ ) if ( flexOverridden[i] ) SetFlex( i, 0, fade, false );
	}

	void IModelAnimationInstance.SBox_ClearFlexOverride( StringToken name, float fade ) => SetFlex( Flex( name ), 0, fade, false );
	void IModelAnimationInstance.SBox_ClearFlexOverride( int id, float fade ) => SetFlex( id, 0, fade, false );

	void SetGraph2( GraphResource graph )
	{
		if ( ReferenceEquals( graph, graph2 ) ) return;
		graph2 = graph;
		controller?.Free();
		controller = graph is not null && data is not null ? new GraphController( new GraphInstance( graph.Definition, data ) ) : null;
		NotifyController();
	}

	void NotifyController()
	{
		if ( controller is not null && controllerCreated != IntPtr.Zero ) ((delegate* unmanaged[Stdcall]< void >)controllerCreated)();
	}

	public GraphController Controller => controller;

	void IModelAnimationInstance.SetAnimGraph2( IHAnimGraph2 graph ) => SetGraph2( graph as GraphResource ?? (graph is null ? GraphLibrary.Load( data?.AnimGraph2 ) : null) );

	void IModelAnimationInstance.SetAnimGraph2ControllerCreatedCallback( IntPtr callback )
	{
		controllerCreated = callback;
		NotifyController();
	}

	IAnimationGraph2Controller IModelAnimationInstance.GetAnimGraph2Controller() => controller;
	float IModelAnimationInstance.GetAnimGraph2UpdateTimeMs() => graph2Milliseconds;

	void IModelAnimationInstance.DispatchTagEvents( IntPtr callback ) => controller?.DispatchTags( callback );

	static Transform FromMatrix( in Matrix3x4 m )
	{
		var x = new Vector3( m.Row0.x, m.Row1.x, m.Row2.x );
		var y = new Vector3( m.Row0.y, m.Row1.y, m.Row2.y );
		var z = new Vector3( m.Row0.z, m.Row1.z, m.Row2.z );
		var scale = new Vector3( x.Length, y.Length, z.Length );
		var basis = new System.Numerics.Matrix4x4(
			x.x / scale.x, x.y / scale.x, x.z / scale.x, 0,
			y.x / scale.y, y.y / scale.y, y.z / scale.y, 0,
			z.x / scale.z, z.y / scale.z, z.z / scale.z, 0,
			0, 0, 0, 1 );
		var rotation = System.Numerics.Quaternion.Normalize( System.Numerics.Quaternion.CreateFromRotationMatrix( basis ) );
		return new Transform( new Vector3( m.Row0.w, m.Row1.w, m.Row2.w ), rotation, scale );
	}

	sealed class Factory : IModelAnimationInstanceStatic
	{
		IModelAnimationInstance IModelAnimationInstanceStatic.Create() => new ModelAnimationInstance();

		int IModelAnimationInstanceStatic.GetRenderBoneBoxes( IIModel model, IntPtr dest, int max ) => RenderBoneBoxes.Write( model, dest, max );
	}
}

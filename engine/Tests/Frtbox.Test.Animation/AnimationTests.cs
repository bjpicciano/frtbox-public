using System;
using System.IO;
using System.Linq;
using Frtbox.Assets.Paths;
using Frtbox.Assets.Redirects;
using Frtbox.Backend.Animation;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Resources.Content;
using Frtbox.Import;
using AnimVariant = NativeEngine.AnimVariant;
using Sandbox;
using static Frtbox.Test.Animation.Chain;

namespace Frtbox.Test.Animation;

[TestClass]
public sealed class AnimationTests
{
	static IModelAnimationInstance Create( AnimatedModelData data, Transform transform )
	{
		IModelAnimationInstance instance = new ModelAnimationInstance();
		instance.SetModel( new TestModel( data ), transform );
		instance.InitAnimation();
		return instance;
	}

	static void Frame( IModelAnimationInstance instance, float dt )
	{
		instance.Update( dt );
		instance.CalculateWorldSpaceBones();
		instance.FinishUpdate();
	}

	[TestMethod]
	public void ASequencePlaysBetweenItsFramesWhereTheModelIs()
	{
		var placed = new Transform( new Vector3( 100, 0, 0 ), AboutZ( 90 ), 2 );
		var instance = Create( Data(), placed );
		instance.SetSequence( "wave" );
		Frame( instance, 0.05f ); // frame 0.5

		Assert.AreEqual( "wave", instance.GetSequence() );
		Assert.AreEqual( 0.25f, instance.GetSequenceCycle(), 1e-5f );
		var model = new Transform( HeadPosition( new Vector3( 5, 0, 0 ), 45 ), AboutZ( 45 ) );
		Check.Near( model, instance.GetLocalSpaceRenderBoneTransform( Head ), "head in model space" );
		Check.Near( placed.ToWorld( model ), instance.GetWorldSpaceRenderBoneTransform( Head ), "head in the world" );
	}

	[TestMethod]
	public void TheStandInCitizenWalksThroughItsGraph()
	{
		var citizen = PlaceholderCitizen.Data;
		var instance = Create( citizen, Transform.Zero );
		foreach ( var name in new[] { "move_groundspeed", "move_x" } )
			instance.GetAnimParameter( name ).SetValue( (AnimVariant)PlaceholderCitizen.WalkSpeed );

		for ( var i = 0; i < 12; i++ )
		{
			instance.Update( 1 / 60f );
			instance.CalculateWorldSpaceBones();
		}

		var local = new Transform[citizen.BoneCount];
		SequenceSampler.Sample( citizen, citizen.FindSequence( "walk_N" ), 0.2f, local );
		foreach ( var bone in new[] { "leg_upper_L", "leg_lower_R", "arm_upper_R" } )
		{
			var i = citizen.FindBone( bone );
			var expected = local[i];
			for ( var p = citizen.Bones[i].Parent; p >= 0; p = citizen.Bones[p].Parent ) expected = local[p].ToWorld( expected );
			Check.Near( expected.Rotation, instance.GetLocalSpaceRenderBoneTransform( bone ).Rotation, bone );
		}
	}

	[TestMethod]
	public void CoreServesTheStandInCitizenAtTheCitizensPath()
	{
		string game = null;
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null && game is null; dir = dir.Parent )
			if ( Directory.Exists( Path.Combine( dir.FullName, "game", "core" ) ) && Directory.Exists( Path.Combine( dir.FullName, "engine" ) ) )
				game = Path.Combine( dir.FullName, "game" );
		if ( game is null ) Assert.Inconclusive( "no game/ folder above the test binaries" );

		var roots = AssetRoots.FromMountOrder( AssetRoots.EngineMountOrder( game ) );
		var redirects = AssetRedirectTable.Load( Path.Combine( game, "core", AssetRedirectTable.CoreFile ) );
		using var importer = new AssetImporter( roots, new AssetImporterOptions { Redirects = redirects } );
		AnimationModule.RegisterPlaceholder();

		var model = new ImportedContent( () => importer, message => Assert.Fail( message ) ).LoadModel( "models/citizen/citizen.vmdl" );
		Assert.IsNotNull( model );
		Assert.IsTrue( model.IsSkinned && model.HasAnimation );
		CollectionAssert.AreEqual( PlaceholderCitizen.Data.Bones.Select( x => x.Name ).ToArray(), model.Skeleton.Names.ToArray() );
		Assert.AreEqual( 72, model.Maxs.Z, 4 );
	}
}

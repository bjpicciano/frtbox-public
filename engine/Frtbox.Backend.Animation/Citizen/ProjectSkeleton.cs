using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Frtbox.Import;
using Frtbox.Import.Cache;
using Sandbox;
using N = System.Numerics;

namespace Frtbox.Backend.Animation;

// s&box bone-merges clothing by bone name with the citizen's bind pose, so it sits right only on the citizen's own skeleton.
// Facepunch's model isn't ours to ship or read, but a project skinned to it carries that skeleton in its own FBX source.
internal static class ProjectSkeleton
{
	public sealed record Skeleton( IReadOnlyList<(string Name, int Parent, Transform Model)> Bones, IReadOnlyList<string> From );

	static readonly ConditionalWeakTable<AssetImporter, Task<Skeleton>> learned = new();

	const int MaxModels = 8;

	// A character part or a clip set is far smaller
	const long MaxFileBytes = 96L << 20;

	// RotationAgreement: about two degrees
	const float Tolerance = 0.25f, RotationAgreement = 0.99985f;

	static readonly byte[][] markers = [.. new[] { "clavicle_L", "spine_2", "leg_upper_R", "arm_lower_L", "ankle_R" }.Select( Encoding.ASCII.GetBytes )];

	public static Task<Skeleton> For( AssetImporter importer ) => learned.GetValue( importer, i => Task.Run( () => Find( i ) ) );

	static async Task<Skeleton> Find( AssetImporter importer )
	{
		try
		{
			var files = new List<(string Resource, string Full)>();
			foreach ( var root in importer.Roots.SearchOrder )
			{
				foreach ( var resource in importer.Roots.Files( root ) )
					if ( resource.EndsWith( ".fbx", StringComparison.OrdinalIgnoreCase ) || resource.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) )
						files.Add( (resource, Path.Combine( root.FullPath, resource )) );
			}

			// By content, not time: an export ships its mesh files as stand-ins naming their sources' hashes, which key the same
			var meshes = new List<(string Resource, string Full, long Length, bool NamesTheBones)>();
			var stamp = new StringBuilder();
			foreach ( var (resource, full) in files.Where( x => x.Resource.EndsWith( ".fbx", StringComparison.OrdinalIgnoreCase ) ).OrderBy( x => x.Full, StringComparer.OrdinalIgnoreCase ) )
			{
				var length = new FileInfo( full ).Length;
				if ( length > MaxFileBytes )
				{
					stamp.Append( resource ).Append( '|' ).Append( length ).Append( '\n' );
					continue;
				}

				var bytes = File.ReadAllBytes( full );
				stamp.Append( resource ).Append( '|' ).Append( ImportedSource.HashOf( bytes ) ).Append( '\n' );
				meshes.Add( (resource, full, length, markers.All( m => bytes.AsSpan().IndexOf( m ) >= 0 )) );
			}

			var folders = meshes.Select( m => Path.GetDirectoryName( m.Full ) ).ToHashSet( StringComparer.OrdinalIgnoreCase );
			foreach ( var (resource, full) in files.Where( x => x.Resource.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) && folders.Contains( Path.GetDirectoryName( x.Full ) ) ).OrderBy( x => x.Full, StringComparer.OrdinalIgnoreCase ) )
				stamp.Append( resource ).Append( '|' ).Append( ImportCache.HashContent( File.ReadAllBytes( full ) ) ).Append( '\n' );

			var key = ImportCache.Key( "citizen-skeleton", "1", ImportCache.CodeOf( typeof( ProjectSkeleton ).Assembly ), ImportCache.HashContent( Encoding.UTF8.GetBytes( stamp.ToString() ) ) );
			if ( importer.Cache is { } cache && cache.TryRead( key, Read, out var cached ) ) return cached;

			var found = await Search( importer, files, meshes ).ConfigureAwait( false );
			importer.Cache?.Write( key, w => Write( w, found ) );
			if ( found is not null ) Runtime.Diagnostic( $"animation: the placeholder human takes the citizen skeleton the project's models carry ({found.Bones.Count} bones, from {string.Join( ", ", found.From.Take( 3 ) )}{(found.From.Count > 3 ? ", ..." : "")})" );
			return found;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or InvalidOperationException )
		{
			Runtime.Log( $"animation: couldn't look for the citizen skeleton in the project's models ({e.Message}); the placeholder human keeps its own" );
			return null;
		}
	}

	static async Task<Skeleton> Search( AssetImporter importer, List<(string Resource, string Full)> files, List<(string Resource, string Full, long Length, bool NamesTheBones)> all )
	{
		// Smallest first: a part loads faster than a clip set
		var meshes = all.Where( x => x.NamesTheBones ).OrderBy( x => x.Length ).ThenBy( x => x.Resource, StringComparer.OrdinalIgnoreCase ).ToList();
		var byFolder = files.Where( x => x.Resource.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) ).ToLookup( x => Path.GetDirectoryName( x.Full ), StringComparer.OrdinalIgnoreCase );
		var models = new List<string>();
		var texts = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var mesh in meshes )
		{
			var name = Path.GetFileName( mesh.Full );
			foreach ( var model in byFolder[Path.GetDirectoryName( mesh.Full )] )
			{
				if ( !texts.TryGetValue( model.Full, out var text ) ) texts[model.Full] = text = File.ReadAllText( model.Full );
				if ( text.Contains( name, StringComparison.OrdinalIgnoreCase ) && !models.Contains( model.Resource, StringComparer.OrdinalIgnoreCase ) ) models.Add( model.Resource );
			}
			if ( models.Count >= MaxModels ) break;
		}

		var skeletons = new List<Skeleton>();
		foreach ( var path in models.Take( MaxModels ) )
		{
			var data = await importer.ModelAsync( path, Frtbox.Import.Models.ModelParts.Render ).ConfigureAwait( false );
			if ( data.IsError || data.Bones.Count == 0 ) continue;
			var bones = data.Bones.Select( b => (b.Name, b.Parent, ToTransform( b.BindPose )) ).ToList();
			if ( Plausible( bones ) ) skeletons.Add( new Skeleton( bones, [path] ) );
		}
		if ( skeletons.Count == 0 ) return null;

		var best = skeletons.Select( s => skeletons.Where( o => Agree( s, o ) ).ToList() ).OrderByDescending( g => g.Count ).First();
		if ( best.Count < skeletons.Count )
			Runtime.Log( $"animation: the project's models don't all carry the same citizen skeleton; the placeholder takes the one {best.Count} of {skeletons.Count} share" );
		var chosen = best.OrderByDescending( s => s.Bones.Count ).First();
		return chosen with { From = [.. best.SelectMany( s => s.From )] };
	}

	static bool Plausible( List<(string Name, int Parent, Transform Model)> bones )
	{
		Transform? Find( string name ) => bones.FindIndex( b => string.Equals( b.Name, name, StringComparison.OrdinalIgnoreCase ) ) is var i and >= 0 ? bones[i].Model : null;
		if ( PlaceholderCitizen.CoreBones.Any( b => Find( b ) is null ) ) return false;
		var head = Find( "head" ).Value.Position.z;
		var pelvis = Find( "pelvis" ).Value.Position.z;
		var ankle = MathF.Min( Find( "ankle_L" ).Value.Position.z, Find( "ankle_R" ).Value.Position.z );
		return head > pelvis && pelvis > ankle && head - ankle is > 10 and < 1000;
	}

	static bool Agree( Skeleton a, Skeleton b )
	{
		foreach ( var name in PlaceholderCitizen.CoreBones )
		{
			var x = a.Bones.First( t => string.Equals( t.Name, name, StringComparison.OrdinalIgnoreCase ) ).Model;
			var y = b.Bones.First( t => string.Equals( t.Name, name, StringComparison.OrdinalIgnoreCase ) ).Model;
			var dot = MathF.Abs( x.Rotation.x * y.Rotation.x + x.Rotation.y * y.Rotation.y + x.Rotation.z * y.Rotation.z + x.Rotation.w * y.Rotation.w );
			if ( x.Position.Distance( y.Position ) > Tolerance || dot < RotationAgreement ) return false;
		}
		return true;
	}

	static Transform ToTransform( N.Matrix4x4 m )
	{
		if ( !N.Matrix4x4.Decompose( m, out var scale, out var rotation, out var translation ) ) return new Transform( new Vector3( m.M41, m.M42, m.M43 ) );
		return new Transform( new Vector3( translation.X, translation.Y, translation.Z ), new Rotation( rotation.X, rotation.Y, rotation.Z, rotation.W ), (scale.X + scale.Y + scale.Z) / 3 );
	}

	static void Write( BinaryWriter w, Skeleton skeleton )
	{
		w.Write( skeleton is not null );
		if ( skeleton is null ) return;
		w.Write( skeleton.From.Count );
		foreach ( var from in skeleton.From ) w.Write( from );
		w.Write( skeleton.Bones.Count );
		foreach ( var (name, parent, model) in skeleton.Bones )
		{
			w.Write( name );
			w.Write( parent );
			foreach ( var f in new[] { model.Position.x, model.Position.y, model.Position.z, model.Rotation.x, model.Rotation.y, model.Rotation.z, model.Rotation.w, model.Scale.x, model.Scale.y, model.Scale.z } ) w.Write( f );
		}
	}

	static Skeleton Read( BinaryReader r )
	{
		if ( !r.ReadBoolean() ) return null;
		var from = new string[r.ReadInt32()];
		for ( var i = 0; i < from.Length; i++ ) from[i] = r.ReadString();
		var bones = new (string, int, Transform)[r.ReadInt32()];
		for ( var i = 0; i < bones.Length; i++ )
		{
			var name = r.ReadString();
			var parent = r.ReadInt32();
			if ( parent >= i ) throw new InvalidDataException( "a bone before its parent" );
			var f = new float[10];
			for ( var k = 0; k < f.Length; k++ ) f[k] = r.ReadSingle();
			bones[i] = (name, parent, new Transform( new Vector3( f[0], f[1], f[2] ), new Rotation( f[3], f[4], f[5], f[6] ), new Vector3( f[7], f[8], f[9] ) ));
		}
		return new Skeleton( bones, from );
	}
}

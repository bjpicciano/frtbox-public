using System.Numerics;
using Frtbox.Assets.Models;
using Frtbox.Import.Meshes;

namespace Frtbox.Import.Models;

// A dedicated server wants collision only.
[Flags]
public enum ModelParts
{
	Render = 1,
	Collision = 2,
	All = Render | Collision,
}

public static class ModelBuilder
{
	public const string DefaultMaterial = "materials/default.vmat";

	public static ModelData Build( ModelSource model, IReadOnlyList<MeshImportRequest> requests, Func<MeshImportRequest, MeshScene?> mesh, Func<IReadOnlyList<string>, string?> resolveMaterial, ModelParts parts = ModelParts.All, Func<int, List<(MeshSurface Surface, string Material)>>? primitive = null )
	{
		var data = new ModelData { Path = model.SourcePath };
		foreach ( var d in model.Diagnostics.Where( d => d.Severity != Frtbox.Assets.AssetDiagnosticSeverity.Info ) ) data.Warnings.Add( d.ToString() );

		// MeshImports lists render meshes first, then file-based physics shapes, each in file order.
		var renderRequests = requests.Where( r => r.Purpose == MeshImportPurpose.Render ).ToList();
		var physicsRequests = requests.Where( r => r.Purpose == MeshImportPurpose.Physics ).ToList();

		data.Skins.AddRange( model.MaterialGroups.Where( g => !g.IsDefault ).Select( g => g.Name ) );
		bool needRender = parts.HasFlag( ModelParts.Render ) || model.PhysicsShapes.Any( s => s.Kind is PhysicsShapeKind.HullFromRender or PhysicsShapeKind.MeshFromRender );
		var nameToMesh = new Dictionary<string, List<int>>( StringComparer.OrdinalIgnoreCase );

		if ( needRender )
		{
			var scenes = new List<MeshScene?>();
			for ( int i = 0; i < model.RenderMeshes.Count && i < renderRequests.Count; i++ ) scenes.Add( mesh( renderRequests[i] ) );
			Skeleton( model, data, scenes );
			var boneIndex = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
			for ( int b = 0; b < data.Bones.Count; b++ ) boneIndex.TryAdd( data.Bones[b].Name, b );
			var unmatched = new SortedSet<string>( StringComparer.Ordinal );

			for ( int i = 0; i < scenes.Count; i++ )
			{
				var source = model.RenderMeshes[i];
				var scene = scenes[i];
				var m = new ModelMesh { Name = source.Name, ParentBone = source.ParentBone };
				if ( scene is null ) data.Warnings.Add( $"{source.Node.Location}: {source.FileName} could not be loaded" );
				else
				{
					foreach ( var w in scene.Warnings ) data.Warnings.Add( $"{source.FileName}: {w}" );
					if ( !scene.Surfaces.Any() && scene.Warnings.Count == 0 ) data.Warnings.Add( $"{source.FileName}: has no geometry the import filter keeps" );
					var remap = scene.Bones.Select( b => boneIndex.TryGetValue( b.Name, out var x ) ? x : -1 ).ToArray();
					foreach ( var b in scene.Bones.Where( b => !boneIndex.ContainsKey( b.Name ) ) ) unmatched.Add( b.Name );
					foreach ( var surface in scene.Surfaces )
						m.Surfaces.Add( Surface( model, data, Remap( surface, remap ), surface.Material, n => model.MaterialCandidates( surface.Material, source, n ), resolveMaterial ) );
				}
				Add( data, nameToMesh, m );
			}
			if ( unmatched.Count > 0 ) data.Warnings.Add( $"bones the model's skeleton doesn't have (their weights go to its first bone): {string.Join( ", ", unmatched )}" );
			for ( int pi = 0; pi < model.RenderPrimitives.Count; pi++ )
			{
				var p = model.RenderPrimitives[pi];
				var m = new ModelMesh { Name = p.Name, ParentBone = p.ParentBone };
				var surfaces = primitive?.Invoke( pi ) ?? BuildPrimitive( p, model.Transform );
				foreach ( var (surface, material) in surfaces )
					m.Surfaces.Add( Surface( model, data, surface, material, n => model.MaterialCandidates( material, null, n ), resolveMaterial ) );
				if ( m.Surfaces.Count == 0 ) data.Warnings.Add( $"{p.Node.Location}: {p.Node.Class} produced no geometry" );
				Add( data, nameToMesh, m );
			}
		}
		else Skeleton( model, data, [] );

		foreach ( var lod in model.Lods )
			data.Lods.Add( new ModelLod( lod.SwitchThreshold, Indices( nameToMesh, lod.Meshes, data, lod.Node.Location ) ) );
		data.Lods.Sort( ( a, b ) => a.Threshold.CompareTo( b.Threshold ) );
		foreach ( var group in model.BodyGroups )
			data.BodyGroups.Add( new ModelBodyGroup( group.Name, group.HiddenInTools, [.. group.Choices.Select( c => new ModelBodyGroupChoice( c.Name, Indices( nameToMesh, c.Meshes, data, c.Node.Location ) ) )] ) );

		foreach ( var a in model.Attachments )
			data.Attachments.Add( new ModelAttachment( a.Name, a.ParentBone, Coordinates.FromOriginAngles( a.Origin, a.Angles ), a.IgnoreRotation ) );
		data.GameData.AddRange( model.GameData );
		data.BreakPieces.AddRange( model.BreakPieces );
		data.Hitboxes.AddRange( model.Hitboxes );

		Bounds( data );
		if ( parts.HasFlag( ModelParts.Render ) ) Animations( model, data, requests.Where( r => r.Purpose == MeshImportPurpose.Animation ).ToList(), mesh );
		if ( parts.HasFlag( ModelParts.Collision ) ) Collision( model, data, physicsRequests, mesh );
		if ( !parts.HasFlag( ModelParts.Render ) ) data.Meshes.Clear();
		UnscaleSkeleton( data );
		return data;
	}

	// s&box skeletons carry no scale: what the file's units and armature add up to (39.37 for metres) moves from the bind poses into the tracks' translations, so every pose stays the same.
	static void UnscaleSkeleton( ModelData data )
	{
		var root = data.Bones.FindIndex( b => b.Parent < 0 );
		if ( root < 0 || !Matrix4x4.Decompose( data.Bones[root].BindPose, out var rootScale, out _, out _ ) ) return;
		var unit = (rootScale.X + rootScale.Y + rootScale.Z) / 3;
		if ( unit <= 0 || !float.IsFinite( unit ) || MathF.Abs( unit - 1 ) < 1e-4f ) return;

		for ( int b = 0; b < data.Bones.Count; b++ )
		{
			var bone = data.Bones[b];
			if ( !Matrix4x4.Decompose( bone.BindPose, out var scale, out var rotation, out var translation ) ) continue;
			data.Bones[b] = bone with { BindPose = Matrix4x4.CreateScale( scale / unit ) * Matrix4x4.CreateFromQuaternion( rotation ) * Matrix4x4.CreateTranslation( translation ) };
		}

		var isRoot = data.Bones.GroupBy( b => b.Name, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.First().Parent < 0, StringComparer.OrdinalIgnoreCase );
		foreach ( var track in data.Animations.SelectMany( a => a.Tracks ) )
		{
			if ( !isRoot.TryGetValue( track.Bone, out var isRootBone ) ) continue;
			if ( isRootBone ) track.Scales = [.. track.Scales.Select( x => x / unit )];
			else track.Positions = [.. track.Positions.Select( x => x * unit )];
		}
	}

	// Several files bound to one rig agree on bone names, not on order.
	static void Skeleton( ModelSource model, ModelData data, List<MeshScene?> scenes )
	{
		if ( model.Bones.Count > 0 )
		{
			var world = new Dictionary<string, Matrix4x4>( StringComparer.OrdinalIgnoreCase );
			foreach ( var b in model.Bones )
			{
				var local = Coordinates.FromOriginAngles( b.Origin, b.Angles );
				var w = b.Parent.Length > 0 && world.TryGetValue( b.Parent, out var p ) ? local * p : local;
				world[b.Name] = w;
				data.Bones.Add( new MeshBone( b.Name, model.Bones.FindIndex( x => x.Name.Equals( b.Parent, StringComparison.OrdinalIgnoreCase ) ), w ) );
			}
			return;
		}
		var index = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		foreach ( var scene in scenes )
		{
			if ( scene is null ) continue;
			foreach ( var b in scene.Bones )
			{
				if ( index.ContainsKey( b.Name ) ) continue;
				var parentName = b.Parent >= 0 && b.Parent < scene.Bones.Count ? scene.Bones[b.Parent].Name : null;
				index[b.Name] = data.Bones.Count;
				data.Bones.Add( b with { Parent = parentName is not null && index.TryGetValue( parentName, out var p ) ? p : -1 } );
			}
		}
	}

	// A copy: mesh files' surfaces are shared between models.
	static MeshSurface Remap( MeshSurface surface, int[] remap )
	{
		if ( surface.BonesPerVertex == 0 || surface.BoneIndices.Length == 0 ) return surface;
		bool identity = true;
		for ( int i = 0; i < remap.Length && identity; i++ ) identity = remap[i] == i;
		if ( identity ) return surface;
		var copy = surface.ShallowCopy();
		copy.BoneIndices = [.. surface.BoneIndices.Select( b => b >= 0 && b < remap.Length && remap[b] >= 0 ? remap[b] : 0 )];
		return copy;
	}

	public static List<(MeshSurface Surface, string Material)> BuildPrimitive( RenderPrimitiveSource p, ModelTransform transform )
	{
		var list = p.Kind == RenderPrimitiveKind.Mesh
			? p.Mesh is null ? [] : InlineMeshes.Build( p.Mesh, transform )
			: Primitives.Build( p ) is { } s ? [(s, p.Material)] : [];
		foreach ( var (surface, _) in list )
		{
			MeshLimits.Clean( surface );
			TangentGenerator.Generate( surface );
		}
		return list.Where( x => x.Surface.Indices.Length > 0 ).ToList();
	}

	static void Animations( ModelSource model, ModelData data, List<MeshImportRequest> requests, Func<MeshImportRequest, MeshScene?> mesh )
	{
		int fileClip = 0;
		foreach ( var clip in model.Animations )
		{
			if ( clip.SourceFile.Length == 0 )
			{
				data.Warnings.Add( $"{clip.Node.Location}: {clip.Kind} clips (built from other clips) are kept as data only" );
				continue;
			}
			var request = fileClip < requests.Count ? requests[fileClip] : null;
			fileClip++;
			var scene = request is null ? null : mesh( request );
			if ( scene is null )
			{
				data.Warnings.Add( $"{clip.Node.Location}: {clip.SourceFile} could not be loaded" );
				continue;
			}
			if ( clip.Take < 0 || clip.Take >= scene.Takes.Count )
			{
				data.Warnings.Add( $"{clip.Node.Location}: take {clip.Take} is not in {clip.SourceFile} ({scene.Takes.Count} takes)" );
				continue;
			}
			var take = scene.Takes[clip.Take];
			int first = clip.StartFrame < 0 ? 0 : Math.Min( clip.StartFrame, take.FrameCount - 1 );
			int last = clip.EndFrame < 0 ? take.FrameCount - 1 : Math.Clamp( clip.EndFrame, first, take.FrameCount - 1 );
			int count = Math.Max( 0, last - first + 1 );
			T[] Cut<T>( T[] values )
			{
				if ( values.Length == 0 ) return values;
				var r = values.Skip( first ).Take( count ).ToArray();
				if ( clip.Reverse ) Array.Reverse( r );
				return r;
			}
			data.Animations.Add( new ModelAnimation
			{
				Name = clip.Name,
				FrameRate = clip.FrameRate > 0 ? clip.FrameRate : take.FrameRate,
				FrameCount = count,
				Looping = clip.Looping,
				Delta = clip.Delta,
				WorldSpace = clip.WorldSpace,
				Hidden = clip.Hidden,
				FadeInTime = clip.FadeInTime,
				FadeOutTime = clip.FadeOutTime,
				ActivityName = clip.ActivityName,
				ActivityWeight = clip.ActivityWeight,
				WeightList = clip.WeightList,
				Tracks = [.. take.Tracks.Select( t => new BoneTrack { Bone = t.Bone, Positions = Cut( t.Positions ), Rotations = Cut( t.Rotations ), Scales = Cut( t.Scales ) } )],
			} );
			if ( clip.Modifiers.Count > 0 ) data.Warnings.Add( $"{clip.Node.Location}: clip modifiers ({string.Join( ", ", clip.Modifiers.Select( x => x.Class ).Distinct() )}) are kept as data only" );
		}
	}

	static void Add( ModelData data, Dictionary<string, List<int>> names, ModelMesh m )
	{
		data.Meshes.Add( m );
		if ( !names.TryGetValue( m.Name, out var list ) ) names[m.Name] = list = [];
		list.Add( data.Meshes.Count - 1 );
	}

	static List<int> Indices( Dictionary<string, List<int>> names, List<string> wanted, ModelData data, string where )
	{
		var r = new List<int>();
		foreach ( var n in wanted )
		{
			if ( names.TryGetValue( n, out var i ) ) r.AddRange( i );
			else data.Warnings.Add( $"{where}: no render mesh named {n}" );
		}
		return r;
	}

	static ModelSurface Surface( ModelSource model, ModelData data, MeshSurface geometry, string sourceMaterial, Func<string?, List<string>> candidates, Func<IReadOnlyList<string>, string?> resolve )
	{
		var defaultCandidates = candidates( null );
		var material = resolve( defaultCandidates );
		// A surface the mesh file gives no material gets the engine's default one.
		if ( material is null && sourceMaterial.Length == 0 ) material = resolve( [DefaultMaterial] );
		if ( material is null ) data.Warnings.Add( $"material {(sourceMaterial.Length > 0 ? sourceMaterial : "(unnamed)")}: none of {string.Join( ", ", defaultCandidates )} exists; using the error material" );
		var s = new ModelSurface { Geometry = geometry, SourceMaterial = sourceMaterial, Material = material ?? "" };
		foreach ( var skin in data.Skins )
		{
			var c = candidates( skin );
			if ( c.SequenceEqual( defaultCandidates, StringComparer.OrdinalIgnoreCase ) ) continue;
			if ( resolve( c ) is { } m && !m.Equals( s.Material, StringComparison.OrdinalIgnoreCase ) ) s.SkinMaterials[skin] = m;
		}
		return s;
	}

	static void Bounds( ModelData data )
	{
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var i in data.VisibleMeshes() )
			foreach ( var s in data.Meshes[i].Surfaces )
				foreach ( var p in s.Geometry.Positions )
				{
					min = Vector3.Min( min, p );
					max = Vector3.Max( max, p );
				}
		if ( min.X > max.X ) min = max = Vector3.Zero;
		data.BoundsMin = min;
		data.BoundsMax = max;
	}

	static void Collision( ModelSource model, ModelData data, List<MeshImportRequest> physicsRequests, Func<MeshImportRequest, MeshScene?> mesh )
	{
		int fileShape = 0;
		foreach ( var shape in model.PhysicsShapes )
		{
			var common = (shape.Name, shape.SurfaceProperty, Tags: shape.CollisionTags.Length > 0 ? shape.CollisionTags : "solid", shape.ParentBone);
			switch ( shape.Kind )
			{
				case PhysicsShapeKind.Box:
					data.Collision.Add( new CollisionShape { Kind = CollisionShapeKind.Box, Name = common.Name, SurfaceProperty = common.SurfaceProperty, CollisionTags = common.Tags, ParentBone = common.ParentBone, Transform = Coordinates.FromOriginAngles( shape.Origin, shape.Angles ), Size = shape.Dimensions } );
					break;
				case PhysicsShapeKind.Sphere:
					data.Collision.Add( new CollisionShape { Kind = CollisionShapeKind.Sphere, Name = common.Name, SurfaceProperty = common.SurfaceProperty, CollisionTags = common.Tags, ParentBone = common.ParentBone, Point0 = shape.Point0, Radius = shape.Radius } );
					break;
				case PhysicsShapeKind.Capsule or PhysicsShapeKind.Cylinder:
					data.Collision.Add( new CollisionShape { Kind = shape.Kind == PhysicsShapeKind.Capsule ? CollisionShapeKind.Capsule : CollisionShapeKind.Cylinder, Name = common.Name, SurfaceProperty = common.SurfaceProperty, CollisionTags = common.Tags, ParentBone = common.ParentBone, Point0 = shape.Point0, Point1 = shape.Point1, Radius = shape.Radius } );
					break;
				case PhysicsShapeKind.Hull:
					data.Collision.Add( new CollisionShape { Kind = CollisionShapeKind.Hull, Name = common.Name, SurfaceProperty = common.SurfaceProperty, CollisionTags = common.Tags, ParentBone = common.ParentBone, Points = [.. shape.HullVertices], MaxHullVertices = shape.MaxHullVertices } );
					break;
				case PhysicsShapeKind.HullFromFile or PhysicsShapeKind.MeshFromFile:
					{
						var request = fileShape < physicsRequests.Count ? physicsRequests[fileShape] : null;
						fileShape++;
						var scene = request is null ? null : mesh( request );
						if ( scene is null )
						{
							data.Warnings.Add( $"{shape.Node.Location}: {shape.FileName} could not be loaded" );
							break;
						}
						AddFromSurfaces( data, shape, common, scene.Parts.Select( p => p.Surfaces ).ToList() );
						break;
					}
				case PhysicsShapeKind.HullFromRender or PhysicsShapeKind.MeshFromRender:
					AddFromSurfaces( data, shape, common, [.. data.VisibleMeshes().Select( i => data.Meshes[i].Surfaces.Select( s => s.Geometry ).ToList() )] );
					break;
			}
		}
		for ( int i = 0; i < data.Collision.Count; i++ ) data.Collision[i] = Finite( data.Collision[i], data.Warnings );
	}

	public const float MaxCollisionExtent = 1e6f;

	static CollisionShape Finite( CollisionShape s, List<string> warnings )
	{
		bool changed = false;
		float F( float v )
		{
			float r = float.IsNaN( v ) ? 0 : Math.Clamp( v, -MaxCollisionExtent, MaxCollisionExtent );
			if ( r != v ) changed = true;
			return r;
		}
		Vector3 V( Vector3 v ) => new( F( v.X ), F( v.Y ), F( v.Z ) );
		static bool Ok( Vector3 v ) => float.IsFinite( v.X ) && float.IsFinite( v.Y ) && float.IsFinite( v.Z );
		var transform = s.Transform;
		bool transformOk = true;
		for ( int r = 0; r < 4; r++ )
			for ( int c = 0; c < 4; c++ )
				transformOk &= float.IsFinite( transform[r, c] );
		if ( !transformOk ) { transform = Matrix4x4.Identity; changed = true; }
		var points = s.Points;
		var indices = s.Indices;
		if ( !points.All( Ok ) )
		{
			changed = true;
			var keep = points.Select( Ok ).ToArray();
			var remap = new int[points.Length];
			var kept = new List<Vector3>();
			for ( int i = 0; i < points.Length; i++ )
			{
				remap[i] = keep[i] ? kept.Count : -1;
				if ( keep[i] ) kept.Add( points[i] );
			}
			var tris = new List<int>();
			for ( int i = 0; i + 2 < indices.Length; i += 3 )
				if ( (uint)indices[i] < (uint)points.Length && (uint)indices[i + 1] < (uint)points.Length && (uint)indices[i + 2] < (uint)points.Length && keep[indices[i]] && keep[indices[i + 1]] && keep[indices[i + 2]] )
					tris.AddRange( [remap[indices[i]], remap[indices[i + 1]], remap[indices[i + 2]]] );
			points = [.. kept];
			indices = [.. tris];
		}
		var result = new CollisionShape
		{
			Kind = s.Kind,
			Name = s.Name,
			SurfaceProperty = s.SurfaceProperty,
			CollisionTags = s.CollisionTags,
			ParentBone = s.ParentBone,
			Transform = transform,
			Size = V( s.Size ),
			Radius = F( s.Radius ),
			Point0 = V( s.Point0 ),
			Point1 = V( s.Point1 ),
			Points = points,
			Indices = indices,
			MaxHullVertices = s.MaxHullVertices,
		};
		if ( !changed ) return s;
		warnings.Add( $"collision shape {(s.Name.Length > 0 ? s.Name : s.Kind.ToString())} had sizes or positions that aren't finite or are beyond {MaxCollisionExtent:0} units; clamped" );
		return result;
	}

	static void AddFromSurfaces( ModelData data, PhysicsShapeSource shape, (string Name, string SurfaceProperty, string Tags, string ParentBone) common, List<List<MeshSurface>> parts )
	{
		CollisionShape Shape( CollisionShapeKind kind, Vector3[] points, int[] indices ) => new()
		{
			Kind = kind,
			Name = common.Name,
			SurfaceProperty = common.SurfaceProperty,
			CollisionTags = common.Tags,
			ParentBone = common.ParentBone,
			Points = points,
			Indices = indices,
			MaxHullVertices = shape.MaxHullVertices,
		};
		bool mesh = shape.Kind is PhysicsShapeKind.MeshFromFile or PhysicsShapeKind.MeshFromRender;
		if ( mesh )
		{
			var (points, indices) = Merge( parts.SelectMany( p => p ) );
			if ( indices.Length > 0 ) data.Collision.Add( Shape( CollisionShapeKind.Mesh, points, indices ) );
			return;
		}
		var mode = shape.HullMode;
		if ( mode.Equals( "HullPerMesh", StringComparison.OrdinalIgnoreCase ) )
		{
			foreach ( var p in parts )
				if ( Merge( p ).Points is { Length: > 0 } pts ) data.Collision.Add( Shape( CollisionShapeKind.Hull, pts, [] ) );
		}
		else if ( mode.Equals( "HullPerElement", StringComparison.OrdinalIgnoreCase ) )
		{
			var (points, indices) = Merge( parts.SelectMany( p => p ) );
			foreach ( var element in Elements( points, indices ) ) data.Collision.Add( Shape( CollisionShapeKind.Hull, element, [] ) );
		}
		else
		{
			if ( Merge( parts.SelectMany( p => p ) ).Points is { Length: > 0 } pts ) data.Collision.Add( Shape( CollisionShapeKind.Hull, pts, [] ) );
		}
	}

	public static (Vector3[] Points, int[] Indices) Merge( IEnumerable<MeshSurface> surfaces )
	{
		var points = new List<Vector3>();
		var lookup = new Dictionary<Vector3, int>();
		var indices = new List<int>();
		foreach ( var s in surfaces )
		{
			var map = new int[s.Positions.Length];
			for ( int i = 0; i < s.Positions.Length; i++ )
			{
				if ( !lookup.TryGetValue( s.Positions[i], out int j ) )
				{
					j = points.Count;
					points.Add( s.Positions[i] );
					lookup[s.Positions[i]] = j;
				}
				map[i] = j;
			}
			for ( int t = 0; t + 2 < s.Indices.Length; t += 3 )
			{
				int a = map[s.Indices[t]], b = map[s.Indices[t + 1]], c = map[s.Indices[t + 2]];
				// Degenerate triangles (two corners welded together, or no area) are no use to collision.
				if ( a == b || b == c || a == c || Vector3.Cross( points[b] - points[a], points[c] - points[a] ).LengthSquared() <= 1e-12f ) continue;
				indices.AddRange( [a, b, c] );
			}
		}
		var used = new int[points.Count];
		Array.Fill( used, -1 );
		var kept = new List<Vector3>();
		for ( int i = 0; i < indices.Count; i++ )
		{
			int p = indices[i];
			if ( used[p] < 0 ) { used[p] = kept.Count; kept.Add( points[p] ); }
			indices[i] = used[p];
		}
		return ([.. kept], [.. indices]);
	}

	static IEnumerable<Vector3[]> Elements( Vector3[] points, int[] indices )
	{
		var parent = Enumerable.Range( 0, points.Length ).ToArray();
		int Find( int x )
		{
			while ( parent[x] != x ) x = parent[x] = parent[parent[x]];
			return x;
		}
		for ( int t = 0; t + 2 < indices.Length; t += 3 )
		{
			parent[Find( indices[t + 1] )] = Find( indices[t] );
			parent[Find( indices[t + 2] )] = Find( indices[t] );
		}
		var used = indices.ToHashSet();
		return used.GroupBy( Find ).Select( g => g.Select( i => points[i] ).ToArray() );
	}
}

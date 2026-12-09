using System.Collections.Concurrent;
using System.Numerics;
using Frtbox.Assets.KeyValues;
using Frtbox.Assets.Paths;

namespace Frtbox.Assets.Models;

// Safe to use from several threads.
public sealed class ModelDocReader( AssetRoots? roots = null )
{
	readonly ConcurrentDictionary<string, (Kv3Document? Document, string? Error)> prefabs = new( StringComparer.OrdinalIgnoreCase );

	(Kv3Document? Document, string? Error) LoadPrefab( string fullPath )
	{
		if ( prefabs.TryGetValue( fullPath, out var cached ) && cached.Document?.Stamp is { } stamp && stamp.Matches( fullPath ) )
			return cached;

		(Kv3Document? Document, string? Error) loaded;
		try { loaded = (Kv3Reader.ReadFile( fullPath ), null); }
		catch ( KVParseException e ) { loaded = (null, e.Message); }
		catch ( IOException e ) { loaded = (null, e.Message); }

		prefabs[fullPath] = loaded;
		return loaded;
	}

	public AssetRoots? Roots { get; } = roots;

	// A changed prefab is reread anyway; this drops memory, or files changed within the stamp's time resolution.
	public void Invalidate() => prefabs.Clear();

	public void Invalidate( string fullPath ) => prefabs.TryRemove( Path.GetFullPath( fullPath ), out _ );

	public static IReadOnlySet<string> InterpretedClasses { get; } = new HashSet<string>( StringComparer.Ordinal )
	{
		"RootNode", "Folder", "Prefab", "PrefabList",
		"RenderMeshList", "RenderMeshFile", "RenderMeshMarkup", "RenderPrimitiveBox", "RenderPrimitivePlane", "RenderPrimitiveSphere", "RenderPrimitiveCylinder", "RenderPrimitiveMesh",
		"MaterialGroupList", "DefaultMaterialGroup", "MaterialGroup",
		"LODGroupList", "LODGroup",
		"BodyGroupList", "BodyGroup", "BodyGroupChoice",
		"PhysicsShapeList", "PhysicsShapeBox", "PhysicsShapeSphere", "PhysicsShapeCapsule", "PhysicsShapeCylinder", "PhysicsShapeHull",
		"PhysicsHullFile", "PhysicsMeshFile", "PhysicsHullFromRender", "PhysicsMeshFromRender",
		"PhysicsBodyMarkupList", "PhysicsBodyMarkup", "PhysicsJointList",
		"AttachmentList", "Attachment", "AttachmentInfluence",
		"Skeleton", "Bone", "SkeletonFile", "BoneMarkupList", "BoneMarkup", "RenameBone",
		"AnimationList", "AnimFile",
		"ModelModifierList", "ModelModifier_ScaleAndMirror",
		"GameDataList", "GenericGameData",
		"BreakPieceList", "BreakPieceExternal", "BreakPieceEmbedded",
		"HitboxSetList", "HitboxSet", "HitboxCapsule", "HitboxBox", "HitboxSphere",
	};

	public static IReadOnlySet<string> PreservedClasses { get; } = new HashSet<string>( StringComparer.Ordinal )
	{
		"EmptyAnim", "AnimBindPose", "1DBlend", "2DBlend", "AnimFrame", "MorphFrame", "AnimSequence",
		"AnimEvent", "AnimAlign", "ExtractMotion", "AnimSubtract", "AnimSubtractModelSpace", "AnimOffset", "AnimSmoothLoop", "AnimStartLoop",
		"AnimLinearDelta", "AnimHold", "AnimFixLoop", "AnimReverse", "AnimScale", "AnimMovement",
		"AnimConstraintList", "AnimConstraintSlave", "AnimConstraintBoneInput", "AnimConstraintTiltTwist", "AnimConstraintOrient", "AnimConstraintParent",
		"AnimConstraintAttachmentInput", "AnimConstraintAim", "AnimConstraintPoint", "AnimConstraintMorph", "AnimConstraintTwist",
		"JiggleBoneList", "JiggleBone", "ClothNode", "ClothShapeList", "ClothShapeCapsule", "ClothShapeBox", "ClothShapeSphere", "ClothShapePlane",
		"CVClothProxyMeshList", "Softbody",
		"IKData", "IKChain", "IKChainJoint", "IKChainOld", "IKRigBiped", "IKJointConstraint_Hinge", "IKRuleGround", "LookAtChain", "Foot", "Feet",
		"MovementSettings", "SlopeTrace",
		"PoseParamList", "PoseParam", "WeightListList", "WeightList", "RemoveBoneAndChildren", "RenameStream", "MorphControlList", "MorphRuleList",
		"MorphControl", "MorphRule",
		"RawGameKeys",
	};

	public static ModelNodeStatus Classify( string nodeClass ) =>
		InterpretedClasses.Contains( nodeClass ) || nodeClass.StartsWith( "PhysicsJoint", StringComparison.Ordinal ) ? ModelNodeStatus.Interpreted
		: PreservedClasses.Contains( nodeClass ) ? ModelNodeStatus.Preserved
		: ModelNodeStatus.Unknown;

	public ModelSource ReadFile( string fullPath, string? sourcePath = null )
	{
		var (text, stamp) = FileStamp.Read( fullPath );
		var model = Parse( text, sourcePath ?? fullPath );
		if ( model.Document is { } document ) document.Stamp = stamp;
		return model;
	}

	public ModelSource Parse( string text, string sourcePath )
	{
		Kv3Document document;
		try
		{
			document = Kv3Reader.Parse( text );
		}
		catch ( KVParseException e )
		{
			var failed = new ModelSource { SourcePath = sourcePath };
			failed.Report( AssetDiagnosticSeverity.Error, "parse-error", e.Message );
			return failed;
		}

		return Read( document, sourcePath );
	}

	public ModelSource Read( Kv3Document document, string sourcePath )
	{
		var model = new ModelSource { SourcePath = sourcePath, Document = document, Format = document.Header?.Format ?? "" };
		if ( document.RootObject?.GetObject( "rootNode" ) is not { } rootObject )
		{
			if ( document.RootObject?.GetObject( "m_meshList" ) is not null ) ReadLegacy( model, document.RootObject );
			else model.Report( AssetDiagnosticSeverity.Error, "no-root-node", "The file has no rootNode object" );
			return model;
		}

		var stack = new Stack<string>();
		stack.Push( AssetPath.Key( sourcePath ) );
		model.Root = Build( model, rootObject, null, null, stack );
		model.Transform = ModifierTransform( model, model.Root );
		new Interpreter( model ).Visit( model.Root );
		return model;
	}

	// Found first so every position can be given in final units wherever the modifier sits in the tree.
	static ModelTransform ModifierTransform( ModelSource model, ModelDocNode root )
	{
		float scale = 1;
		bool x = false, y = false, z = false;
		Walk( root );
		return new ModelTransform( scale, x, y, z );

		void Walk( ModelDocNode node )
		{
			if ( node.Disabled ) return;
			if ( node.Class == "ModelModifier_ScaleAndMirror" )
			{
				var p = node.Properties;
				scale *= (float)p.GetDouble( "scale", 1 );
				x ^= p.GetBool( "mirror_x" );
				y ^= p.GetBool( "mirror_y" );
				z ^= p.GetBool( "mirror_z" );

				// These change bones, which nothing here rebuilds yet; say so rather than import a different skeleton silently.
				foreach ( var flag in new[] { "flip_bone_forward", "swap_left_and_right_bones" } )
					if ( p.GetBool( flag ) ) model.Report( AssetDiagnosticSeverity.Warning, "modifier-not-applied", $"{flag} is set but not applied", node.Location );
			}
			foreach ( var child in node.Children ) Walk( child );
		}
	}

	// The layout from before ModelDoc, still used by a few core editor models.
	static void ReadLegacy( ModelSource model, KVObject root )
	{
		model.Report( AssetDiagnosticSeverity.Info, "legacy-format", "Pre-ModelDoc model layout; only meshes and physics meshes are read" );
		var surface = root.GetObject( "m_pModelInfo" )?.GetString( "m_surfaceProperties", "" ) ?? "";

		foreach ( var mesh in root.GetObject( "m_meshList" )?.GetArray( "m_meshList" )?.OfType<KVObject>() ?? [] )
		{
			var node = new ModelDocNode { Class = "m_meshList", Properties = mesh, Status = ModelNodeStatus.Interpreted };
			var file = mesh.GetString( "m_meshFile", "" );
			model.RenderMeshes.Add( new RenderMeshSource { Node = node, Name = mesh.GetString( "m_meshName", "" ), FileName = file, MaterialSearchPath = mesh.GetString( "m_materialSearchPath", "" ) } );
			model.Reference( file, AssetReferenceKind.Mesh, "m_meshList m_meshFile" );
		}

		foreach ( var mesh in root.GetObject( "m_physicsMeshList" )?.GetArray( "m_meshList" )?.OfType<KVObject>() ?? [] )
		{
			var node = new ModelDocNode { Class = "m_physicsMeshList", Properties = mesh, Status = ModelNodeStatus.Interpreted };
			var file = mesh.GetString( "m_meshFile", "" );
			bool hull = mesh.GetBool( "m_bOneConvexPiece" );
			model.PhysicsShapes.Add( new PhysicsShapeSource { Node = node, Kind = hull ? PhysicsShapeKind.HullFromFile : PhysicsShapeKind.MeshFromFile, Name = mesh.GetString( "m_meshName", "" ), FileName = file, HullMode = hull ? "SingleHull" : "", SurfaceProperty = surface, CollisionTags = "solid" } );
			model.Reference( file, AssetReferenceKind.Mesh, "m_physicsMeshList m_meshFile" );
		}
	}

	ModelDocNode Build( ModelSource model, KVObject obj, ModelDocNode? parent, string? fromPrefab, Stack<string> stack )
	{
		var nodeClass = obj.GetString( "_class" ) ?? "";
		var node = new ModelDocNode { Class = nodeClass, Properties = obj, Parent = parent, FromPrefab = fromPrefab };

		if ( obj.GetArray( "children" ) is { } children )
		{
			foreach ( var child in children )
			{
				if ( child is KVObject childObject ) node.Children.Add( Build( model, childObject, node, fromPrefab, stack ) );
				else model.Report( AssetDiagnosticSeverity.Warning, "bad-child", $"A child of {nodeClass} isn't an object", node.Location );
			}
		}

		if ( nodeClass == "Prefab" && !node.Disabled ) Expand( model, node, stack );
		return node;
	}

	void Expand( ModelSource model, ModelDocNode prefab, Stack<string> stack )
	{
		var target = prefab.Properties.GetString( "target_file" ) ?? "";
		if ( target.Length == 0 ) return;

		model.Prefabs.Add( target );
		if ( Roots is null )
		{
			model.Report( AssetDiagnosticSeverity.Info, "prefab-not-expanded", $"No asset roots to find {target}", prefab.Location );
			return;
		}

		var resolution = Roots.Resolve( target );
		if ( !resolution.Found )
		{
			model.Report( AssetDiagnosticSeverity.Warning, "prefab-missing", $"Prefab {target} not found ({resolution.Status})", prefab.Location );
			return;
		}

		var key = AssetPath.Key( resolution.Path );
		if ( stack.Contains( key ) )
		{
			model.Report( AssetDiagnosticSeverity.Error, "prefab-cycle", $"Prefab {target} includes itself", prefab.Location );
			return;
		}

		// The model's own copy of the prefab file: nodes from it edit that copy, which saves to the prefab's file.
		if ( !model.PrefabDocuments.TryGetValue( key, out var copy ) )
		{
			var (cached, error) = LoadPrefab( Path.GetFullPath( resolution.FullPath! ) );

			if ( cached is null )
			{
				model.Report( AssetDiagnosticSeverity.Error, "prefab-unreadable", $"Prefab {target}: {error}", prefab.Location );
				return;
			}

			copy = new ModelPrefabDocument( resolution.Path, resolution.FullPath!, cached.Clone() );
			model.PrefabDocuments[key] = copy;
		}

		if ( copy.Document.RootObject?.GetObject( "rootNode" )?.GetArray( "children" ) is not { } children )
		{
			model.Report( AssetDiagnosticSeverity.Error, "prefab-unreadable", $"Prefab {target}: no rootNode children", prefab.Location );
			return;
		}

		stack.Push( key );
		foreach ( var child in children.OfType<KVObject>() )
			prefab.Children.Add( Build( model, child, prefab, copy.Path, stack ) );
		stack.Pop();
	}

	sealed class Interpreter( ModelSource model )
	{
		public void Visit( ModelDocNode node )
		{
			if ( node.Disabled )
			{
				MarkDisabled( node );
				return;
			}

			node.Status = Classify( node.Class );
			if ( node.Status == ModelNodeStatus.Unknown )
			{
				model.Report( AssetDiagnosticSeverity.Warning, "unknown-node", node.Class.Length == 0 ? "A node has no _class" : $"Unknown node class {node.Class}; kept but not imported", node.Location );
			}

			Interpret( node );

			if ( node.Status != ModelNodeStatus.Interpreted || node.Class == "GenericGameData" )
				ScanForResources( node );

			foreach ( var child in node.Children )
				Visit( child );
		}

		static void MarkDisabled( ModelDocNode node )
		{
			node.Status = ModelNodeStatus.Disabled;
			foreach ( var child in node.Children ) MarkDisabled( child );
		}

		void Interpret( ModelDocNode node )
		{
			var p = node.Properties;
			var where = node.Location;
			switch ( node.Class )
			{
				case "RootNode" when node.Parent is null:
					model.ModelArchetype = p.GetString( "model_archetype", "" );
					model.PrimaryAssociatedEntity = p.GetString( "primary_associated_entity", "" );
					model.AnimationGraph = p.GetString( "anim_graph_name" ) is { Length: > 0 } graph ? graph : p.GetString( "animation_graph_name", "" );
					model.BaseModel = p.GetString( "base_model_name", "" );
					model.Reference( model.AnimationGraph, AssetReferenceKind.AnimationGraph, $"{where} anim_graph_name" );
					model.Reference( model.BaseModel, AssetReferenceKind.Model, $"{where} base_model_name" );
					break;

				case "Prefab":
					model.Reference( p.GetString( "target_file" ), AssetReferenceKind.ModelPrefab, $"{where} target_file" );
					break;

				case "RenderMeshFile":
					{
						var markup = Members( node ).FirstOrDefault( x => x.Class == "RenderMeshMarkup" );
						var mesh = new RenderMeshSource
						{
							Node = node,
							Name = node.Name ?? "",
							FileName = p.GetString( "filename", "" ),
							ImportScale = (float)p.GetDouble( "import_scale", 1 ),
							ImportTranslation = Vec3( p, "import_translation" ),
							ImportRotation = Vec3( p, "import_rotation" ),
							Filter = Filter( p ),
							ParentBone = p.GetString( "parent_bone", "" ),
							AlignX = Align( p, "align_origin_x_type" ),
							AlignY = Align( p, "align_origin_y_type" ),
							AlignZ = Align( p, "align_origin_z_type" ),
							MaterialSearchPath = markup?.Properties.GetString( "material_search_path", "" ) ?? "",
						};
						model.RenderMeshes.Add( mesh );
						model.Reference( mesh.FileName, AssetReferenceKind.Mesh, $"{where} filename" );
						break;
					}

				case "RenderPrimitiveMesh":
					{
						var inline = InlineMesh( p, model, where );
						var primitive = new RenderPrimitiveSource { Node = node, Kind = RenderPrimitiveKind.Mesh, Name = node.Name ?? "", ParentBone = p.GetString( "parent_bone", "" ), Mesh = inline };
						model.RenderPrimitives.Add( primitive );
						foreach ( var group in inline.FaceGroups ) model.Reference( group, AssetReferenceKind.Material, $"{where} face_groups" );
						break;
					}

				case "RenderPrimitiveBox" or "RenderPrimitivePlane" or "RenderPrimitiveSphere" or "RenderPrimitiveCylinder":
					{
						var primitive = new RenderPrimitiveSource
						{
							Node = node,
							Kind = node.Class switch { "RenderPrimitiveBox" => RenderPrimitiveKind.Box, "RenderPrimitivePlane" => RenderPrimitiveKind.Plane, "RenderPrimitiveSphere" => RenderPrimitiveKind.Sphere, "RenderPrimitiveCylinder" => RenderPrimitiveKind.Cylinder, _ => RenderPrimitiveKind.Other },
							Name = node.Name ?? "",
							Material = p.GetString( "material_name", "" ),
							ParentBone = p.GetString( "parent_bone", "" ),
							Origin = Pos( p, "origin" ),
							Angles = Rot( p, "angles" ),
							Dimensions = Size( p, "dimensions" ),
							Width = Len( p, "width" ),
							Height = Len( p, "height" ),
							Radius = Len( p, "radius" ),
							SegmentsX = (int)p.GetLong( p.ContainsKey( "segments_u" ) ? "segments_u" : "segments_x", 1 ),
							SegmentsY = (int)p.GetLong( p.ContainsKey( "segments_v" ) ? "segments_v" : "segments_y", 1 ),
							SegmentsZ = (int)p.GetLong( "segments_z", 1 ),
							MaxU = (float)p.GetDouble( "max_u", 1 ),
							MaxV = (float)p.GetDouble( "max_v", 1 ),
							Invert = p.GetBool( "invert" ),
						};
						model.RenderPrimitives.Add( primitive );
						model.Reference( primitive.Material, AssetReferenceKind.Material, $"{where} material_name" );
						break;
					}

				case "LODGroup":
					model.Lods.Add( new LodGroupSource { Node = node, SwitchThreshold = (float)p.GetDouble( "switch_threshold" ), Meshes = Strings( p, "meshes" ) } );
					break;

				case "DefaultMaterialGroup" or "MaterialGroup":
					{
						var group = new MaterialGroupSource
						{
							Node = node,
							IsDefault = node.Class == "DefaultMaterialGroup",
							Name = node.Name ?? (node.Class == "DefaultMaterialGroup" ? "default" : ""),
							UseGlobalDefault = p.GetBool( "use_global_default" ),
							GlobalDefaultMaterial = p.GetString( "global_default_material", "" ),
						};

						foreach ( var remap in p.GetArray( "remaps" )?.OfType<KVObject>() ?? [] )
						{
							var to = remap.GetString( "to", "" );
							group.Remaps.Add( new MaterialRemap( remap.GetString( "from", "" ), to ) );
							model.Reference( to, AssetReferenceKind.Material, $"{where} remap {remap.GetString( "from" )}" );
						}

						if ( group.UseGlobalDefault ) model.Reference( group.GlobalDefaultMaterial, AssetReferenceKind.Material, $"{where} global_default_material" );
						model.MaterialGroups.Add( group );
						break;
					}

				case "BodyGroup":
					model.BodyGroups.Add( new BodyGroupSource
					{
						Node = node,
						Name = node.Name ?? "",
						HiddenInTools = p.GetBool( "hidden_in_tools" ),
						Choices = [.. Members( node ).Where( x => x.Class == "BodyGroupChoice" ).Select( x => new BodyGroupChoiceSource { Node = x, Name = x.Name ?? "", Meshes = Strings( x.Properties, "meshes" ) } )],
					} );
					break;

				case "PhysicsShapeBox" or "PhysicsShapeSphere" or "PhysicsShapeCapsule" or "PhysicsShapeCylinder" or "PhysicsShapeHull"
					or "PhysicsHullFile" or "PhysicsMeshFile" or "PhysicsHullFromRender" or "PhysicsMeshFromRender":
					AddShape( node );
					break;

				case "PhysicsBodyMarkup":
					model.PhysicsBodies.Add( new PhysicsBodySource
					{
						Node = node,
						TargetBody = p.GetString( "target_body", "" ),
						MassOverride = (float)p.GetDouble( "mass_override" ),
						MassCenterOverride = p.GetBool( "use_mass_center_override" ) ? Pos( p, "mass_center_override" ) : null,
						InertiaScale = (float)p.GetDouble( "inertia_scale", 1 ),
						LinearDamping = (float)p.GetDouble( "linear_damping" ),
						AngularDamping = (float)p.GetDouble( "angular_damping" ),
						GravityScale = (float)p.GetDouble( "gravity_scale", 1 ),
					} );
					break;

				case var joint when joint.StartsWith( "PhysicsJoint", StringComparison.Ordinal ) && joint != "PhysicsJointList":
					model.PhysicsJoints.Add( new PhysicsJointSource
					{
						Node = node,
						Kind = joint["PhysicsJoint".Length..],
						Name = node.Name ?? "",
						ParentBody = p.GetString( "parent_body", "" ),
						ChildBody = p.GetString( "child_body", "" ),
						AnchorOrigin = Pos( p, "anchor_origin" ),
						AnchorAngles = Rot( p, "anchor_angles" ),
						CollisionEnabled = p.GetBool( "collision_enabled" ),
					} );
					break;

				case "Attachment":
					model.Attachments.Add( new AttachmentSource
					{
						Node = node,
						Name = node.Name ?? "",
						ParentBone = p.GetString( "parent_bone", "" ),
						Origin = Pos( p, "relative_origin" ),
						Angles = Rot( p, "relative_angles" ),
						Weight = (float)p.GetDouble( "weight", 1 ),
						IgnoreRotation = p.GetBool( "ignore_rotation" ),
						Influences = [.. Members( node ).Where( x => x.Class == "AttachmentInfluence" ).Select( x => new AttachmentInfluenceSource(
							x.Properties.GetString( "parent_bone", "" ), Pos( x.Properties, "relative_origin" ), Rot( x.Properties, "relative_angles" ), (float)x.Properties.GetDouble( "weight", 1 ) ) )],
					} );
					break;

				case "Bone":
					model.Bones.Add( new BoneSource
					{
						Node = node,
						Name = node.Name ?? "",
						Parent = Ancestor( node, "Bone" )?.Name ?? "",
						Origin = Pos( p, "origin" ),
						Angles = Rot( p, "angles" ),
						DoNotDiscard = p.GetBool( "do_not_discard" ),
					} );
					break;

				case "SkeletonFile":
					{
						var file = p.GetString( "filename", "" );
						model.SkeletonFiles.Add( new SkeletonFileSource( node, file, (float)p.GetDouble( "import_scale", 1 ) ) );
						model.Reference( file, AssetReferenceKind.Skeleton, $"{where} filename" );
						break;
					}

				case "RenameBone":
					model.BoneRenames.Add( new BoneRename( node, p.GetString( "original_bone_name", "" ), p.GetString( "new_bone_name", "" ) ) );
					break;

				case "BoneMarkup":
					model.BoneMarkups.Add( new BoneMarkupSource( node, p.GetString( "target_bone", "" ), p.GetBool( "do_not_discard" ), p.GetBool( "ignore_Translation" ), p.GetBool( "ignore_rotation" ) ) );
					break;

				case "AnimationList":
					model.DefaultRootBone = p.GetString( "default_root_bone_name", "" );
					break;

				case "AnimFile" or "EmptyAnim" or "AnimBindPose" or "1DBlend" or "2DBlend" or "AnimFrame" or "MorphFrame":
					{
						var clip = new AnimationClipSource
						{
							Node = node,
							Kind = node.Class,
							Name = node.Name ?? "",
							SourceFile = node.Class == "AnimFile" ? p.GetString( "source_filename", "" ) : "",
							Take = (int)p.GetLong( "take" ),
							StartFrame = (int)p.GetLong( "start_frame", -1 ),
							EndFrame = (int)p.GetLong( "end_frame", -1 ),
							FrameRate = (float)p.GetDouble( p.ContainsKey( "framerate" ) ? "framerate" : "frame_rate", -1 ),
							Looping = p.GetBool( "looping" ),
							Delta = p.GetBool( "delta" ),
							WorldSpace = p.GetBool( "worldSpace" ),
							Reverse = p.GetBool( "reverse" ),
							Hidden = p.GetBool( "hidden" ),
							FadeInTime = (float)p.GetDouble( "fade_in_time" ),
							FadeOutTime = (float)p.GetDouble( "fade_out_time" ),
							ActivityName = p.GetString( "activity_name", "" ),
							ActivityWeight = (int)p.GetLong( "activity_weight", 1 ),
							WeightList = p.GetString( "weight_list_name", "" ),
							DisableCompression = p.GetBool( "disable_compression" ),
							Modifiers = [.. Members( node )],
						};
						model.Animations.Add( clip );
						model.Reference( clip.SourceFile, AssetReferenceKind.Animation, $"{where} source_filename" );
						break;
					}

				case "ModelModifier_ScaleAndMirror":
					model.ScaleAndMirror.Add( new ScaleAndMirrorModifier( node, (float)p.GetDouble( "scale", 1 ), p.GetBool( "mirror_x" ), p.GetBool( "mirror_y" ), p.GetBool( "mirror_z" ), p.GetBool( "swap_left_and_right_bones" ), p.GetBool( "flip_bone_forward" ) ) );
					break;

				case "GenericGameData":
					model.GameData.Add( new GameDataSource( node, p.GetString( "game_class", "" ), p.GetObject( "game_keys" ) ?? new KVObject() ) );
					break;

				case "BreakPieceExternal" or "BreakPieceEmbedded":
					{
						var piece = new BreakPieceSource
						{
							Node = node,
							Kind = node.Class["BreakPiece".Length..],
							Name = node.Name ?? "",
							Model = p.GetString( "model", "" ),
							CollisionTags = p.GetString( "collision_tags", "" ),
							IsEssentialPiece = p.GetBool( "is_essential_piece" ),
							Offset = p.ContainsKey( "offset" ) ? Pos( p, "offset" ) : null,
							FadeTime = FirstKey( p, "fade_time", "fadetime" ) is { } fade ? (float)p.GetDouble( fade ) : null,
							RandomSpawnChance = p.ContainsKey( "random_spawn_chance" ) ? (float)p.GetDouble( "random_spawn_chance" ) : null,
							PlacementBone = FirstKey( p, "placement_bone", "placementbone" ) is { } bone ? p.GetString( bone, "" ) : null,
							PlacementAttachment = FirstKey( p, "placement_attachment", "placementattachment" ) is { } at ? p.GetString( at, "" ) : null,
							ClientOnly = FirstKey( p, "clientonly", "client_only" ) is { } client ? p.GetBool( client ) : null,
						};
						model.BreakPieces.Add( piece );
						model.Reference( piece.Model, AssetReferenceKind.Model, $"{where} model" );
						break;
					}

				case "HitboxCapsule" or "HitboxBox" or "HitboxSphere":
					model.Hitboxes.Add( new HitboxSource
					{
						Node = node,
						Kind = node.Class["Hitbox".Length..],
						Set = Ancestor( node, "HitboxSet" )?.Name ?? "",
						Name = node.Name ?? "",
						ParentBone = p.GetString( "parent_bone", "" ),
						Point0 = Pos( p, "point0" ),
						Point1 = Pos( p, "point1" ),
						Radius = Len( p, "radius" ),
						Tags = p.GetString( "tags", "" ),
						SurfaceProperty = p.GetString( "surface_property", "" ),
					} );
					break;
			}
		}

		void AddShape( ModelDocNode node )
		{
			var p = node.Properties;
			var kind = node.Class switch
			{
				"PhysicsShapeBox" => PhysicsShapeKind.Box,
				"PhysicsShapeSphere" => PhysicsShapeKind.Sphere,
				"PhysicsShapeCapsule" => PhysicsShapeKind.Capsule,
				"PhysicsShapeCylinder" => PhysicsShapeKind.Cylinder,
				"PhysicsShapeHull" => PhysicsShapeKind.Hull,
				"PhysicsHullFile" => PhysicsShapeKind.HullFromFile,
				"PhysicsMeshFile" => PhysicsShapeKind.MeshFromFile,
				"PhysicsHullFromRender" => PhysicsShapeKind.HullFromRender,
				_ => PhysicsShapeKind.MeshFromRender,
			};

			var vertices = new List<Vector3>();
			if ( p.GetArray( "hull_vertices" ) is { } hull )
			{
				Span<double> v = stackalloc double[3];
				foreach ( var item in hull )
					if ( KVVector.TryRead( item, v ) ) vertices.Add( model.Transform.Point( new Vector3( (float)v[0], (float)v[1], (float)v[2] ) ) );
			}

			var shape = new PhysicsShapeSource
			{
				Node = node,
				Kind = kind,
				Name = node.Name ?? "",
				ParentBone = p.GetString( "parent_bone", "" ),
				SurfaceProperty = p.GetString( "surface_prop", "" ),
				CollisionTags = p.GetString( "collision_tags", "solid" ),
				Origin = Pos( p, "origin" ),
				Angles = Rot( p, "angles" ),
				Dimensions = Size( p, "dimensions" ),
				Radius = Len( p, "radius" ),
				Point0 = Pos( p, kind == PhysicsShapeKind.Sphere ? "center" : "point0" ),
				Point1 = Pos( p, "point1" ),
				HullVertices = vertices,
				FileName = p.GetString( "filename", "" ),
				ImportScale = (float)p.GetDouble( "import_scale", 1 ),
				Filter = Filter( p ),
				HullMode = p.GetString( "import_mode" ) ?? p.GetString( "hull_mode", "" ),
				MaxHullVertices = (int)p.GetLong( "maxHullVertices" ),
				FaceMergeAngle = (float)p.GetDouble( "faceMergeAngle" ),
				OptimizationAlgorithm = p.GetString( "optimization_algorithm", "" ),
				OffsetOrigin = Vec3( p, "offset_origin" ),
				OffsetAngles = Vec3( p, "offset_angles" ),
			};

			model.PhysicsShapes.Add( shape );
			model.Reference( shape.FileName, AssetReferenceKind.Mesh, $"{node.Location} filename" );
		}

		// Nodes nothing reads may still name files; record those so missing files get reported.
		void ScanForResources( ModelDocNode node )
		{
			Scan( node.Properties, node.Location );

			void Scan( KVValue value, string where )
			{
				switch ( value )
				{
					case KVObject obj:
						foreach ( var p in obj.Properties )
							if ( p.Key != "children" ) Scan( p.Value, $"{where} {p.Key}" );
						break;
					case KVArray array:
						foreach ( var item in array ) Scan( item, where );
						break;
					case KVString s when s.Value.Length > 0 && (s.Flags?.Contains( "resource", StringComparison.Ordinal ) == true || AssetPath.LooksLikeResourcePath( s.Value )):
						model.Reference( s.Value, AssetReferenceKind.Resource, where );
						break;
				}
			}
		}

		static ModelDocNode? Ancestor( ModelDocNode node, string nodeClass )
		{
			for ( var n = node.Parent; n is not null; n = n.Parent )
			{
				if ( n.Class == nodeClass ) return n;
				if ( n.Class is not ("Folder" or "Prefab") ) return null;
			}
			return null;
		}

		static InlineMeshSource InlineMesh( KVObject p, ModelSource model, string where )
		{
			var mesh = p.GetObject( "mesh" );
			if ( mesh is null )
			{
				model.Report( AssetDiagnosticSeverity.Warning, "inline-mesh-empty", "RenderPrimitiveMesh has no mesh block", where );
				return new InlineMeshSource { PhysicsHint = p.GetString( "physics_hint", "" ) };
			}
			var source = new InlineMeshSource
			{
				VertexStreams = Streams( mesh.GetObject( "vertices_stream_data" ) ),
				FaceVertexStreams = Streams( mesh.GetObject( "face_vertices_stream_data" ) ),
				FaceGroups = Strings( mesh, "face_groups" ),
				PhysicsHint = p.GetString( "physics_hint", "" ),
			};
			int vertices = source.VertexStream( "position" )?.Count ?? 0;
			foreach ( var face in mesh.GetArray( "faces" )?.OfType<KVObject>() ?? [] )
			{
				var indices = face.GetArray( "vertices" ) is { } list ? list.Select( x => x.TryGetLong( out var l ) ? (int)l : -1 ).ToArray() : [];
				if ( indices.Any( i => i < 0 || i >= vertices ) )
				{
					model.Report( AssetDiagnosticSeverity.Warning, "inline-mesh-index", $"a face refers to vertex outside 0..{vertices - 1}; skipped", where );
					continue;
				}
				source.Faces.Add( new InlineMeshFace( (int)face.GetLong( "group_index" ), indices ) );
			}
			return source;
		}

		static List<InlineMeshStream> Streams( KVObject? data )
		{
			var list = new List<InlineMeshStream>();
			var v = new double[4];
			foreach ( var stream in data?.GetArray( "streams" )?.OfType<KVObject>() ?? [] )
			{
				var values = stream.GetArray( "values" );
				int components = 0;
				var floats = new List<float>( values?.Count * 3 ?? 0 );
				foreach ( var item in values ?? [] )
				{
					if ( item is KVArray a )
					{
						components = Math.Min( a.Count, 4 );
						if ( !a.TryGetNumbers( v.AsSpan( 0, components ) ) ) Array.Clear( v );
						for ( int i = 0; i < components; i++ ) floats.Add( (float)v[i] );
					}
					else if ( item.TryGetDouble( out var d ) )
					{
						components = 1;
						floats.Add( (float)d );
					}
				}
				list.Add( new InlineMeshStream( stream.GetString( "name", "" ), stream.GetString( "type", "" ), components, [.. floats] ) );
			}
			return list;
		}

		Vector3 Pos( KVObject obj, string key ) => model.Transform.Point( Vec3( obj, key ) );
		Vector3 Rot( KVObject obj, string key ) => model.Transform.Angles( Vec3( obj, key ) );
		Vector3 Size( KVObject obj, string key ) => model.Transform.Size( Vec3( obj, key ) );
		float Len( KVObject obj, string key ) => model.Transform.Length( (float)obj.GetDouble( key ) );

		static Vector3 Vec3( KVObject obj, string key )
		{
			Span<double> v = stackalloc double[3];
			return obj.TryGetVector( key, v ) ? new Vector3( (float)v[0], (float)v[1], (float)v[2] ) : default;
		}

		static List<string> Strings( KVObject obj, string key ) => obj.GetArray( key )?.Strings().ToList() ?? [];

		static string? FirstKey( KVObject obj, params string[] names )
		{
			foreach ( var property in obj.Properties )
				foreach ( var name in names )
					if ( string.Equals( property.Key, name, StringComparison.OrdinalIgnoreCase ) ) return property.Key;
			return null;
		}

		// Looks through Folder and Prefab nodes as ModelDoc does.
		static IEnumerable<ModelDocNode> Members( ModelDocNode node )
		{
			foreach ( var child in node.Children )
			{
				if ( child.Disabled ) continue;
				if ( child.Class is "Folder" or "Prefab" )
				{
					foreach ( var member in Members( child ) ) yield return member;
				}
				else yield return child;
			}
		}

		static MeshImportFilter Filter( KVObject obj )
		{
			if ( obj.GetObject( "import_filter" ) is not { } filter ) return MeshImportFilter.All;
			var exceptions = Strings( filter, "exception_list" );
			bool excludeByDefault = filter.GetBool( "exclude_by_default" );
			return !excludeByDefault && exceptions.Count == 0 ? MeshImportFilter.All : new MeshImportFilter( excludeByDefault, exceptions );
		}

		static MeshOriginAlignment Align( KVObject obj, string key ) => obj.GetString( key ) switch
		{
			"BoundsCenter" => MeshOriginAlignment.BoundsCenter,
			"BoundsMin" => MeshOriginAlignment.BoundsMin,
			"BoundsMax" => MeshOriginAlignment.BoundsMax,
			_ => MeshOriginAlignment.None,
		};
	}
}

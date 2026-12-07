using System;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Tools.MeshFiles;

// CSourcePolygonMesh and CMeshExportDocument are classes of tools.def, which the Qt glue serves whole and answers with stubs. Their slots in Sandbox.Tools' tables are filled here instead, in the ABI the native exchange gives them.
internal static unsafe class MeshFileBindings
{
	static readonly Sandbox.Diagnostics.Logger log = new( "MeshFiles" );

	// After the exchange with the glue, which fills every slot.
	public static void Install()
	{
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_Create = &Polygons_Create;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_DeleteThis = &DeleteThis;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_LoadMeshFile = &Polygons_LoadMeshFile;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_GetNumVertices = &Polygons_GetNumVertices;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_GetNumFaces = &Polygons_GetNumFaces;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_GetNumFaceVertices = &Polygons_GetNumFaceVertices;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_GetNumFaceGroups = &Polygons_GetNumFaceGroups;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_GetFaceGroupMaterial = &Polygons_GetFaceGroupMaterial;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_HasTexCoords = &Polygons_HasTexCoords;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_HasNormals = &Polygons_HasNormals;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_HasColors = &Polygons_HasColors;
		global::CSourcePolygonMesh.__N.CSrcPlygnMsh_CopyPolygons = &Polygons_CopyPolygons;

		global::CMeshExportDocument.__N.CMshxprtDcmnt_Create = &Export_Create;
		global::CMeshExportDocument.__N.CMshxprtDcmnt_DeleteThis = &DeleteThis;
		global::CMeshExportDocument.__N.CMshxprtDcmnt_AddMesh = &Export_AddMesh;
		global::CMeshExportDocument.__N.CMshxprtDcmnt_AddFaceSet = &Export_AddFaceSet;
		global::CMeshExportDocument.__N.CMshxprtDcmnt_Save = &Export_Save;
	}

	// An exception can't cross to the wrapper, which a native function never gave one.
	static T Guard<T>( Func<T> call )
	{
		try
		{
			return call();
		}
		catch ( Exception e )
		{
			log.Error( e, e.Message );
			return default;
		}
	}

	static int Bool( bool value ) => value ? 1 : 0;

	static SourcePolygonMesh Polygons( IntPtr self ) => Handles.Get<SourcePolygonMesh>( self );
	static MeshExportDocument Export( IntPtr self ) => Handles.Get<MeshExportDocument>( self );

	[UnmanagedCallersOnly] static void DeleteThis( IntPtr self ) => Handles.Free( self );

	[UnmanagedCallersOnly] static IntPtr Polygons_Create() => new SourcePolygonMesh().Handle;
	[UnmanagedCallersOnly] static int Polygons_LoadMeshFile( IntPtr self, IntPtr path ) => Guard( () => Bool( Polygons( self )?.LoadMeshFile( Sandbox.Interop.GetString( path ) ) ?? false ) );
	[UnmanagedCallersOnly] static int Polygons_GetNumVertices( IntPtr self ) => Polygons( self )?.NumVertices ?? 0;
	[UnmanagedCallersOnly] static int Polygons_GetNumFaces( IntPtr self ) => Polygons( self )?.NumFaces ?? 0;
	[UnmanagedCallersOnly] static int Polygons_GetNumFaceVertices( IntPtr self ) => Polygons( self )?.NumFaceVertices ?? 0;
	[UnmanagedCallersOnly] static int Polygons_GetNumFaceGroups( IntPtr self ) => Polygons( self )?.NumFaceGroups ?? 0;
	[UnmanagedCallersOnly] static Sandbox.InteropData Polygons_GetFaceGroupMaterial( IntPtr self, int group ) => Guard( () => Sandbox.InteropData.FromCallbackString( Polygons( self )?.FaceGroupMaterial( group ) ?? "" ) );
	[UnmanagedCallersOnly] static int Polygons_HasTexCoords( IntPtr self ) => Bool( Polygons( self )?.HasTexCoords ?? false );
	[UnmanagedCallersOnly] static int Polygons_HasNormals( IntPtr self ) => Bool( Polygons( self )?.HasNormals ?? false );
	[UnmanagedCallersOnly] static int Polygons_HasColors( IntPtr self ) => Bool( Polygons( self )?.HasColors ?? false );

	[UnmanagedCallersOnly]
	static int Polygons_CopyPolygons( IntPtr self, IntPtr positions, IntPtr faceSizes, IntPtr groups, IntPtr indices, IntPtr texcoords, IntPtr normals, IntPtr colors )
		=> Guard( () => Bool( Polygons( self )?.CopyPolygons( positions, faceSizes, groups, indices, texcoords, normals, colors ) ?? false ) );

	[UnmanagedCallersOnly] static IntPtr Export_Create() => new MeshExportDocument().Handle;

	[UnmanagedCallersOnly]
	static void Export_AddMesh( IntPtr self, IntPtr name, int vertexCount, IntPtr positions, int cornerCount, IntPtr vertices, IntPtr normals, IntPtr uvs, IntPtr colors )
		=> Guard( () => { Export( self )?.AddMesh( Sandbox.Interop.GetString( name ), vertexCount, positions, cornerCount, vertices, normals, uvs, colors ); return 0; } );

	[UnmanagedCallersOnly]
	static void Export_AddFaceSet( IntPtr self, IntPtr name, int count, IntPtr indices )
		=> Guard( () => { Export( self )?.AddFaceSet( Sandbox.Interop.GetString( name ), count, indices ); return 0; } );

	[UnmanagedCallersOnly] static int Export_Save( IntPtr self, IntPtr path ) => Guard( () => Bool( Export( self )?.Save( Sandbox.Interop.GetString( path ) ) ?? false ) );
}

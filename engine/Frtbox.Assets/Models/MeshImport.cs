using System.Numerics;

namespace Frtbox.Assets.Models;

public enum MeshImportPurpose
{
	Render,
	Physics,
	Animation,
	Skeleton,
}

public enum MeshOriginAlignment
{
	None,
	BoundsCenter,
	BoundsMin,
	BoundsMax,
}

public sealed record MeshImportFilter( bool ExcludeByDefault, IReadOnlyList<string> Exceptions )
{
	public static MeshImportFilter All { get; } = new( false, [] );

	public bool Includes( string meshName )
	{
		bool listed = Exceptions.Any( x => string.Equals( x, meshName, StringComparison.OrdinalIgnoreCase ) );
		return ExcludeByDefault ? listed : !listed;
	}

	public bool Equals( MeshImportFilter? other ) => other is not null && other.ExcludeByDefault == ExcludeByDefault && other.Exceptions.SequenceEqual( Exceptions, StringComparer.OrdinalIgnoreCase );

	public override int GetHashCode() => HashCode.Combine( ExcludeByDefault, Exceptions.Count );
}

// The file's unit setting is not applied: .vmdl files set import_scale to the unit conversion themselves (39.37 for metres).
public sealed record MeshImportOptions
{
	public float Scale { get; init; } = 1;

	public Vector3 Translation { get; init; }

	// Source angles in degrees: pitch (Y), yaw (Z), roll (X).
	public Vector3 Rotation { get; init; }

	public MeshImportFilter Filter { get; init; } = MeshImportFilter.All;

	public bool ImportSkinning { get; init; } = true;

	public string ParentBone { get; init; } = "";

	public MeshOriginAlignment AlignX { get; init; }
	public MeshOriginAlignment AlignY { get; init; }
	public MeshOriginAlignment AlignZ { get; init; }

	public bool MirrorX { get; init; }
	public bool MirrorY { get; init; }
	public bool MirrorZ { get; init; }

	public int Take { get; init; }

	// -1 means the file's own start or end.
	public int StartFrame { get; init; } = -1;
	public int EndFrame { get; init; } = -1;
}

public sealed record MeshImportRequest( string ResourcePath, string? FullPath, MeshImportPurpose Purpose, MeshImportOptions Options, string Context )
{
	public static IEqualityComparer<MeshImportRequest> LoadComparer { get; } = new SameLoad();

	sealed class SameLoad : IEqualityComparer<MeshImportRequest>
	{
		static string File( MeshImportRequest r ) => r.FullPath ?? Paths.AssetPath.Key( r.ResourcePath );

		public bool Equals( MeshImportRequest? a, MeshImportRequest? b )
		{
			if ( ReferenceEquals( a, b ) ) return true;
			if ( a is null || b is null ) return false;
			return string.Equals( File( a ), File( b ), StringComparison.OrdinalIgnoreCase ) && a.Purpose == b.Purpose && a.Options == b.Options;
		}

		public int GetHashCode( MeshImportRequest r ) => HashCode.Combine( StringComparer.OrdinalIgnoreCase.GetHashCode( File( r ) ), r.Purpose, r.Options );
	}
}

public interface IMeshSourceLoader<TScene>
{
	bool CanLoad( string extension );

	TScene Load( MeshImportRequest request, CancellationToken cancellationToken = default );
}

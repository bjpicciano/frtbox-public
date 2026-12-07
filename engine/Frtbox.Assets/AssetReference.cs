using Frtbox.Assets.Paths;

namespace Frtbox.Assets;

public enum AssetReferenceKind
{
	Mesh,
	Animation,
	Skeleton,
	Material,
	Texture,
	Shader,
	Model,
	ModelPrefab,
	AnimationGraph,
	Sound,
	Particle,
	Surface,
	Resource,
}

// RelativeTo is set for .vtex inputs, which name images relative to the .vtex.
public sealed record AssetReference( string Path, AssetReferenceKind Kind, string Context, string? RelativeTo = null )
{
	public string NormalizedPath => AssetPath.Normalize( Path );

	public AssetResolution Resolve( AssetRoots roots ) => roots.Resolve( Path, RelativeTo );
}

public enum AssetDiagnosticSeverity
{
	Info,
	Warning,
	Error,
}

// Readers never throw for bad content; they record a diagnostic and keep what they can.
public sealed record AssetDiagnostic( AssetDiagnosticSeverity Severity, string Code, string Message, string? Location = null )
{
	public override string ToString() => Location is null ? $"{Severity} {Code}: {Message}" : $"{Severity} {Code} at {Location}: {Message}";
}

public abstract class SourceAsset
{
	public string SourcePath { get; init; } = "";

	public List<AssetReference> References { get; } = [];
	public List<AssetDiagnostic> Diagnostics { get; } = [];

	public bool HasErrors => Diagnostics.Any( x => x.Severity == AssetDiagnosticSeverity.Error );

	internal void Reference( string? path, AssetReferenceKind kind, string context, bool relativeToSource = false )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return;
		References.Add( new AssetReference( path, kind, context, relativeToSource ? AssetPath.Directory( AssetPath.Normalize( SourcePath ) ) : null ) );
	}

	internal void Report( AssetDiagnosticSeverity severity, string code, string message, string? location = null )
		=> Diagnostics.Add( new AssetDiagnostic( severity, code, message, location ) );

	public List<(AssetReference Reference, AssetResolution Resolution)> ResolveReferences( AssetRoots roots )
		=> [.. References.Select( x => (x, x.Resolve( roots )) )];
}

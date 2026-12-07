namespace Sandbox;

// After a start from cached assemblies no compiler has an earlier compile to work from, so the first edit compiles everything and can't fast hotload. Priming counts as building, so no build runs meanwhile; an edit waits for the compiler being primed, and no more are
public partial class CompileGroup
{
	public async Task PrimeAsync( IReadOnlyList<(Compiler Compiler, byte[] Archive)> cached )
	{
		if ( IsBuilding || NeedsBuild ) return;

		IsBuilding = true;
		try
		{
			foreach ( var (compiler, archive) in cached.Where( x => _compilers.Contains( x.Compiler ) ).OrderBy( x => x.Compiler.DependencyIndex() ) )
			{
				if ( NeedsBuild ) break;
				await compiler.PrimeAsync( archive );
			}
		}
		catch ( Exception e )
		{
			log.Warning( e, $"Priming from cached assemblies failed: {e.Message}" );
		}
		finally
		{
			IsBuilding = false;
		}
	}
}

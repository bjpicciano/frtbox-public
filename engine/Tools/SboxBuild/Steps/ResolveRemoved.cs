using System;
using System.IO;
using System.Linq;
using static Facepunch.Constants;

namespace Facepunch.Steps;

internal class ResolveRemoved
{
	internal ExitCode Run()
	{
		try
		{
			var result = RemovedUpstreamPaths.Resolve( Directory.GetCurrentDirectory(), RemovedUpstreamPaths.Paths, ReplacedUpstreamPaths.Paths, RemovedUpstreamPaths.Kept );

			Log.Info( $"{result.Operation} in progress: resolved {result.Deleted.Count} modify/delete conflict(s) on removed paths by deleting them." );

			if ( result.Kept.Count > 0 )
			{
				Log.Warning( $"{result.Kept.Count} conflict(s) on paths we replace were resolved to ours; upstream changed them, and git wrote upstream's side there before this ran. Upstream comes in only by merging the commit SboxBuild strip-upstream prints, which never has them: don't take it by rebasing onto it." );
				foreach ( var path in result.Kept ) Log.Warning( $"  {path}" );
			}

			if ( result.ReplacedNewDeleted.Count > 0 )
			{
				Log.Info( $"{result.ReplacedNewDeleted.Count} file(s) upstream added under paths we replace, with no replacement of ours yet, were deleted:" );
				foreach ( var path in result.ReplacedNewDeleted ) Log.Info( $"  {path}" );
			}

			if ( result.Paired.Count > 0 )
			{
				Log.Info( $"{result.Paired.Count} file(s) of ours that git took for a removed file renamed (they read alike) were kept as they are:" );
				foreach ( var path in result.Paired ) Log.Info( $"  {path}" );
			}

			if ( result.LeftConflicted.Count > 0 )
			{
				Log.Warning( $"{result.LeftConflicted.Count} conflict(s) under removed paths were changed on both sides and are left as they are:" );
				foreach ( var path in result.LeftConflicted ) Log.Warning( $"  {path}" );
			}

			if ( result.Renamed.Count > 0 )
			{
				Log.Info( $"{result.Renamed.Count} file(s) were renamed upstream within removed paths. Replaying our deletion conflicts on them, and resolve-removed deletes them then:" );
				foreach ( var (from, to) in result.Renamed.Take( 20 ) ) Log.Info( $"  {from} -> {to}" );
				if ( result.Renamed.Count > 20 ) Log.Info( $"  ... and {result.Renamed.Count - 20} more" );
			}

			if ( result.New.Count > 0 )
			{
				Log.Warning( $"{result.New.Count} file(s) under removed paths are new upstream files, which nothing of ours deletes. Remove them with git rm -r:" );
				foreach ( var path in result.New.Take( 20 ) ) Log.Warning( $"  {path}" );
				if ( result.New.Count > 20 ) Log.Warning( $"  ... and {result.New.Count - 20} more" );
			}

			return ExitCode.Success;
		}
		catch ( Exception ex )
		{
			Log.Error( $"Resolving removed paths failed: {ex.Message}" );
			return ExitCode.Failure;
		}
	}
}

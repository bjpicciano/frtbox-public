using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;

namespace Frtbox.Backend.Animation.Graph2;

internal sealed class ClipLibrary
{
	public static ClipLibrary Default { get; } = new();

	readonly List<Func<string, AnimatedModelData, AnimationSequence>> sources = [];

	public void Register( Func<string, AnimatedModelData, AnimationSequence> source )
	{
		lock ( sources ) sources.Add( source );
	}

	public AnimationSequence Resolve( string path, AnimatedModelData model )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;

		Func<string, AnimatedModelData, AnimationSequence>[] registered;
		lock ( sources ) registered = sources.ToArray();
		foreach ( var source in registered )
			if ( source( path, model ) is { } found ) return found;

		var name = Path.GetFileNameWithoutExtension( path.Replace( '\\', '/' ) );
		if ( (model.FindSequence( path ) ?? model.FindSequence( name )) is { } own ) return own;

		if ( model.FindBone( "pelvis" ) >= 0 && model.FindBone( "spine_0" ) >= 0 )
			return CitizenRig.For( model ).Clip( PlaceholderCitizen.ClipFor( name ) );

		AnimationLog.Once( $"animation: no clip for {path}" );
		return null;
	}
}

internal static class AnimationLog
{
	static readonly ConcurrentDictionary<string, bool> seen = new();

	public static void Once( string message )
	{
		if ( seen.TryAdd( message, true ) ) Runtime.Log( message );
	}
}

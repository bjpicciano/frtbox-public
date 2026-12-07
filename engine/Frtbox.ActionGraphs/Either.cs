using System.Diagnostics.CodeAnalysis;

namespace Facepunch.ActionGraphs;

public static class Either
{
	public static bool IsEitherType( Type? type )
	{
		if ( type is not { IsConstructedGenericType: true } ) return false;

		var def = type.GetGenericTypeDefinition();
		return def == typeof( Either<,> ) || def == typeof( Either<,,> ) || def == typeof( Either<,,,> );
	}

	public static IReadOnlyList<Type> Unwrap( Type type )
	{
		if ( !IsEitherType( type ) ) return new[] { type };

		return type.GetGenericArguments().SelectMany( Unwrap ).Distinct().ToArray();
	}

	public static bool TryUnwrap( Type type, [NotNullWhen( true )] out IReadOnlyList<Type>? types )
	{
		if ( !IsEitherType( type ) )
		{
			types = null;
			return false;
		}

		types = Unwrap( type );
		return true;
	}
}

public readonly record struct Either<T1, T2>( object? Value );

public readonly record struct Either<T1, T2, T3>( object? Value );

public readonly record struct Either<T1, T2, T3, T4>( object? Value );

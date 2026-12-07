using System.Reflection;

namespace Facepunch.ActionGraphs;

// Not inert: the editor's type picker uses these.
public static class GenericParameterAttributesExtensions
{
	public static bool AreSatisfiedBy( this GenericParameterAttributes attributes, Type type )
	{
		var constraints = attributes & GenericParameterAttributes.SpecialConstraintMask;

		if ( (constraints & GenericParameterAttributes.ReferenceTypeConstraint) != 0 && type.IsValueType )
		{
			return false;
		}

		if ( (constraints & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0
			&& (!type.IsValueType || Nullable.GetUnderlyingType( type ) is not null) )
		{
			return false;
		}

		if ( (constraints & GenericParameterAttributes.DefaultConstructorConstraint) != 0
			&& !type.IsValueType && (type.IsAbstract || type.GetConstructor( Type.EmptyTypes ) is null) )
		{
			return false;
		}

		return true;
	}
}

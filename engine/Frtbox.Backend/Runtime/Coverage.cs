using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Frtbox.Backend;

internal static class Coverage
{
	public static List<(Type Type, int Priority)>[] Implementers( BindingSet set )
	{
		var implementers = new List<(Type, int)>[set.Bindings.Length];
		var interfaces = set.Bindings.Select( b => b.Interface ).ToHashSet();

		foreach ( var type in Runtime.SearchedAssemblies( set ).SelectMany( Runtime.LoadableTypes ).OrderBy( t => t.FullName, StringComparer.Ordinal ) )
		{
			if ( !type.IsClass || type.IsAbstract || type.ContainsGenericParameters ) continue;
			int priority = type.GetCustomAttribute<ProviderAttribute>()?.Priority ?? 0;

			foreach ( var iface in type.GetInterfaces().Where( interfaces.Contains ) )
			{
				foreach ( var id in Runtime.ImplementedBindings( type, iface ) )
				{
					(implementers[id] ??= []).Add( (type, priority) );
				}
			}
		}

		return implementers;
	}

	public static bool[] Implemented( BindingSet set ) => Implementers( set ).Select( x => x is { Count: > 0 } ).ToArray();

	public static string Summary( IEnumerable<BindingSet> sets )
	{
		return string.Join( Environment.NewLine, sets.Select( s =>
		{
			var implemented = Implemented( s );
			int n = implemented.Count( x => x );
			return $"backend coverage {s.Ident}: {n} / {implemented.Length} ({(implemented.Length == 0 ? 0 : 100.0 * n / implemented.Length):0.0}%)";
		} ) );
	}
}

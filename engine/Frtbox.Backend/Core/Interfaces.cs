using System;
using System.Collections.Generic;

namespace Frtbox.Backend.Core;

internal static class Interfaces
{
	private static readonly Dictionary<string, Func<NativeObject>> factories = new( StringComparer.Ordinal );
	private static readonly Dictionary<string, NativeObject> created = new( StringComparer.Ordinal );

	public static void Register( string interfaceName, Func<NativeObject> factory )
	{
		lock ( factories ) factories[interfaceName] = factory;
	}

	internal static void Install()
	{
		NativeEngine.CreateInterface.ManagedProvider = Load;
	}

	private static IntPtr Load( string module, string interfaceName )
	{
		lock ( factories )
		{
			if ( !created.TryGetValue( interfaceName, out var o ) )
			{
				if ( !factories.TryGetValue( interfaceName, out var factory ) )
				{
					Runtime.Log( $"CreateInterface: nothing serves {interfaceName} (from {module})" );
					return IntPtr.Zero;
				}

				created[interfaceName] = o = factory();
			}

			return Handles.ToHandle( o );
		}
	}
}

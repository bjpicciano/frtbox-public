using System.Reflection;
using System.Runtime.CompilerServices;

namespace Sandbox;

public partial class Hotload
{
	// GetName builds a new AssemblyName each call (IsAssemblyIgnored)
	private static readonly ConditionalWeakTable<Assembly, string> AssemblyNames = new();

	private static string NameOf( Assembly asm ) => AssemblyNames.GetValue( asm, x => x.GetName().Name );
}

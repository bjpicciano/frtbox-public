namespace Sandbox.Engine;

internal static partial class Bootstrap
{
	/// <summary>Wait for <see cref="PrepareTypeLibraries"/> without taking its results, before the main thread uses Json. <see cref="ConsumePreparedTypeLibrary"/> reports a failure.</summary>
	internal static void WaitForPreparedTypeLibraries()
	{
		try { preparedTypeLibraries?.GetAwaiter().GetResult(); }
		catch ( Exception ) { }
	}
}

using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

// This engine sends no error reports anywhere, so tags and fingerprints are kept nowhere.
internal sealed class ErrorReports : INativeErrorReporterStatic
{
	void INativeErrorReporterStatic.Init() { }
	void INativeErrorReporterStatic.SetTag( string key, string value ) { }
	void INativeErrorReporterStatic.SetFingerprint( string part1, string part2, string part3 ) { }
}

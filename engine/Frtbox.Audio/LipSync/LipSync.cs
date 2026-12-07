namespace Frtbox.Audio.LipSync;

public readonly record struct LipSyncFrameInfo( int FrameNumber, int FrameDelayMs, float LaughterScore );

// The proprietary Oculus LipSync library filled this seam (globalOVRLipSync); it is not shipped.
public interface ILipSyncAnalyzer
{
	string Name { get; }
	ILipSyncContext CreateContext( int sampleRate );

	public static ILipSyncAnalyzer Current { get; set; } = NullLipSync.Instance;
}

// ProcessFrameEx arrives on the mixing thread for playing voices (F32) and from the editor's lip-sync generator for whole files (S16).
public interface ILipSyncContext : IDisposable
{
	bool Process( ReadOnlySpan<float> samples, Span<float> visemes, out LipSyncFrameInfo info );

	bool Process( ReadOnlySpan<short> samples, Span<float> visemes, out LipSyncFrameInfo info );

	void Reset();
}

// Succeeding with no visemes keeps callers from logging a failure per buffer.
public sealed class NullLipSync : ILipSyncAnalyzer
{
	public static NullLipSync Instance { get; } = new();

	public string Name => "None";

	public ILipSyncContext CreateContext( int sampleRate ) => new Context();

	sealed class Context : ILipSyncContext
	{
		int _frame;

		public bool Process( ReadOnlySpan<float> samples, Span<float> visemes, out LipSyncFrameInfo info ) => Silence( visemes, out info );
		public bool Process( ReadOnlySpan<short> samples, Span<float> visemes, out LipSyncFrameInfo info ) => Silence( visemes, out info );

		bool Silence( Span<float> visemes, out LipSyncFrameInfo info )
		{
			visemes.Clear();
			info = new LipSyncFrameInfo( ++_frame, 0, 0 );
			return true;
		}

		public void Reset() => _frame = 0;
		public void Dispose() { }
	}
}
